using System;
using System.Collections;
using System.Collections.Generic;
using Haven.Framework.Bootstrap;
using Haven.Framework.Core;
using Haven.Framework.HotUpdate;
using Haven.Framework.Services;
using UnityEngine;

namespace Haven.Framework.Demo
{
    /// <summary>AOT-only IMGUI view. Room behavior lives in the Hotfix LobbyPresenter.</summary>
    // 汇总启动进度、房间操作、玩法快照及场景标记。
    public sealed class HavenDemoHud : MonoBehaviour
    {
        [SerializeField] private string host = "127.0.0.1"; // 服务器地址
        [SerializeField] private ushort port = 7770; // 连接端口
        [SerializeField] private string displayName = "幸存者"; // 显示昵称
        [SerializeField] private string roomCode = string.Empty; // 房间码

        private NetworkState _networkState = NetworkState.Disconnected; // 连接阶段
        private RoomSnapshot _room = RoomSnapshot.Empty; // 当前房间
        private string _status = "正在启动 Framework…"; // 状态提示
        private string _loadMessage = string.Empty; // 加载提示
        private float _loadProgress; // 加载进度
        private bool _busy; // 是否正在处理请求
        private GUIStyle _boxStyle; // 界面框样式
        private GameBootstrap _observedBootstrap; // 当前监听的启动实例
        private readonly HotUpdateUiModel _updateUi = new HotUpdateUiModel(); // 更新界面模型
        private Sprite _hotUpdateBadge; // 补丁图标
        private string _hotUpdateAnnouncement = string.Empty; // 更新公告
        private string _hotUpdateContentVersion = string.Empty; // 热更内容版本
        private ICoopGameplayService _gameplayService; // 协作玩法服务
        private IDisposable _gameplaySubscription; // 玩法订阅凭据
        private GameplaySnapshot _gameplay = GameplaySnapshot.Empty; // 玩法状态
        private string _gameplayStatus = "正在等待服务端状态…"; // 玩法反馈
        private bool _gameplayBusy; // 是否正在请求玩法操作
        private bool _gameplayRefreshRequested; // 是否已请求刷新
        private long _visualRevision = -1; // 已呈现的修订号
        private readonly Dictionary<string, GameObject> _gameplayVisuals = new Dictionary<string, GameObject>(); // 游戏世界标记

        public event Action ConnectRequested; // 连接请求事件
        public event Action DisconnectRequested; // 断开请求事件
        public event Action CreateRequested; // 建房请求事件
        public event Action JoinRequested; // 入房请求事件
        public event Action<bool> ReadyRequested; // 准备请求事件
        public event Action StartRequested; // 开始请求事件
        public event Action LeaveRequested; // 离房请求事件

        public string Host => string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim(); // 服务器地址
        public ushort Port => port == 0 ? (ushort)7770 : port; // 连接端口
        public string DisplayName => displayName; // 显示昵称
        public string RoomCode => roomCode; // 房间码

        // 填入初始连接地址供玩家确认。
        // defaultHost（默认主机）、defaultPort（默认端口）。
        public void SetDefaultEndpoint(string defaultHost, ushort defaultPort)
        {
            if (!string.IsNullOrWhiteSpace(defaultHost))
                host = defaultHost.Trim();
            if (defaultPort > 0)
                port = defaultPort;
        }

        // 由常驻界面组件启动操作协程。
        // routine 为协程过程。
        public Coroutine Run(IEnumerator routine)
        {
            return routine == null ? null : StartCoroutine(routine);
        }

        // 呈现连接状态及端点信息。
        // state 为当前状态。
        public void SetNetworkState(NetworkState state)
        {
            _networkState = state;
        }

        // 刷新成员列表和准备状态。
        // snapshot 为房间成员与阶段。
        public void SetRoom(RoomSnapshot snapshot)
        {
            _room = snapshot;
            if (snapshot.HasRoom)
                roomCode = snapshot.RoomCode;
            // 离开对局时移除上一局的世界表现。
            if (snapshot.Phase != RoomPhase.InGame)
            {
                _gameplay = GameplaySnapshot.Empty;
                _gameplayRefreshRequested = false;
                ClearGameplayVisuals();
            }
        }

        // 请求在途期间限制重复操作。
        // value 表示是否暂时禁用操作。
        public void SetBusy(bool value)
        {
            _busy = value;
        }

        // 更新玩家可见的状态说明。
        // value 为界面提示。
        public void SetStatus(string value)
        {
            _status = value ?? string.Empty;
        }

        // 保存房间进入场景的进度。
        // progress 为当前进度。
        public void SetLoadProgress(RoomGameLoadProgressChanged progress)
        {
            _loadProgress = progress.Progress;
            _loadMessage = progress.Message;
        }

        // 记录当前演示版本与公告。
        // badge（补丁标记）、announcement（公告内容）、contentVersion（内容版本）。
        public void SetHotUpdateDemo(Sprite badge, string announcement, string contentVersion)
        {
            _hotUpdateBadge = badge;
            _hotUpdateAnnouncement = announcement ?? string.Empty;
            _hotUpdateContentVersion = contentVersion ?? string.Empty;
        }

        // 离开演示时移除旧版本提示。
        public void ClearHotUpdateDemo()
        {
            _hotUpdateBadge = null;
            _hotUpdateAnnouncement = string.Empty;
            _hotUpdateContentVersion = string.Empty;
        }

        // 检查框架和玩法服务是否可用。
        private void Update()
        {
            ObserveBootstrap(GameBootstrap.Instance);
            if (_room.Phase == RoomPhase.InGame)
            {
                ClearGameplayVisuals();
                return;
            }
            EnsureGameplayBinding();
            if (_room.Phase == RoomPhase.InGame && _gameplayService != null &&
                !_gameplay.HasState && !_gameplayBusy && !_gameplayRefreshRequested)
            {
                _gameplayRefreshRequested = true;
                RunGameplayRequest(callback => _gameplayService.Refresh(callback), "世界状态已同步。");
            }
            SyncGameplayVisuals();
        }

        // 界面停用时解绑监听并清理场景标记。
        private void OnDisable()
        {
            ObserveBootstrap(null);
            UnbindGameplay();
            ClearGameplayVisuals();
        }

        // 按启动和联机阶段绘制相应界面。
        private void OnGUI()
        {
#if (UNITY_SERVER || HAVEN_SERVER_BUILD) && !UNITY_EDITOR
            return;
#endif
            ObserveBootstrap(GameBootstrap.Instance);
            // 启动遮罩优先于大厅，避免资源未就绪时收到联机操作。
            if (ShouldDrawHotUpdateOverlay())
            {
                DrawHotUpdateOverlay();
                return;
            }

            if (_room.Phase == RoomPhase.InGame)
            {
                return;
            }

            _boxStyle ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 16 };
            GUILayout.BeginArea(new Rect(16f, 16f, 480f, 590f), "Haven 多人房间", _boxStyle);
            GUILayout.Space(8f);
            GUILayout.Label($"Framework: {(GameBootstrap.Instance ? GameBootstrap.Instance.State.ToString() : "未启动")}");
            GUILayout.Label($"网络: {_networkState}");
            DrawHotUpdateDemo();

            // 先区分连接阶段，再按是否已经加入房间选择对应界面。
            if (_networkState != NetworkState.Connected)
                DrawConnectionPage();
            else if (!_room.HasRoom)
                DrawLobbyPage();
            else
                DrawRoomPage();

            GUILayout.Space(10f);
            GUILayout.TextArea(_status, GUILayout.MinHeight(60f));
            if (_room.Phase == RoomPhase.Loading)
            {
                GUILayout.Space(6f);
                GUILayout.Label(string.IsNullOrEmpty(_loadMessage) ? "正在加载 WorldGenMap…" : _loadMessage);
                GUILayout.HorizontalSlider(_loadProgress, 0f, 1f);
            }
            GUILayout.EndArea();
        }

        // 跟踪框架入口变化，避免继续监听旧实例。
        // bootstrap 为框架入口。
        private void ObserveBootstrap(GameBootstrap bootstrap)
        {
            if (_observedBootstrap == bootstrap)
                return;
            if (_observedBootstrap)
                _observedBootstrap.ProgressChanged -= OnHotUpdateProgress;
            _observedBootstrap = bootstrap;
            if (!_observedBootstrap)
                return;
            _observedBootstrap.ProgressChanged += OnHotUpdateProgress;
            OnHotUpdateProgress(_observedBootstrap.LastProgress);
        }

        // 服务就绪后绑定快照变化。
        private void EnsureGameplayBinding()
        {
            var context = GameBootstrap.Instance?.Context;
            // 切换场景后重新解析实际服务，旧订阅不能留在失效的上下文中。
            if (context == null || !context.Services.TryResolve<ICoopGameplayService>(out var service))
            {
                if (_gameplayService != null)
                    UnbindGameplay();
                return;
            }
            if (ReferenceEquals(_gameplayService, service))
                return;
            UnbindGameplay();
            _gameplayService = service;
            _gameplay = service.Current;
            _gameplaySubscription = context.Events.Subscribe<GameplaySnapshotChanged>(OnGameplaySnapshotChanged);
        }

        // 从旧玩法服务移除监听。
        private void UnbindGameplay()
        {
            _gameplaySubscription?.Dispose();
            _gameplaySubscription = null;
            _gameplayService = null;
            _gameplayBusy = false;
            _gameplayRefreshRequested = false;
            _gameplay = GameplaySnapshot.Empty;
        }

        // 收到新快照后刷新场景表现。
        // changed 为玩法状态变化事件。
        private void OnGameplaySnapshotChanged(GameplaySnapshotChanged changed)
        {
            _gameplay = changed.Snapshot;
        }

        // 将框架进度交给界面模型。
        // progress 为当前进度。
        private void OnHotUpdateProgress(HotUpdateProgress progress)
        {
            _updateUi.Observe(progress, Time.realtimeSinceStartup);
        }

        // 判断当前是否应优先展示更新遮罩。
        private bool ShouldDrawHotUpdateOverlay()
        {
            if (!_observedBootstrap || _observedBootstrap.State != BootstrapState.Running)
                return true;
            return _updateUi.ShouldDraw(_observedBootstrap.State, Time.realtimeSinceStartup);
        }

        // 显示当前更新步骤及失败重试入口。
        private void DrawHotUpdateOverlay()
        {
            _boxStyle ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 16 };
            GUILayout.BeginArea(new Rect(16f, 16f, 520f, 330f), "Haven 更新", _boxStyle);
            GUILayout.Space(10f);

            if (!_observedBootstrap)
            {
                GUILayout.Label("正在创建启动器…");
                GUILayout.EndArea();
                return;
            }

            var state = _observedBootstrap.State;
            if (state == BootstrapState.Running)
            {
                GUILayout.Label("更新完成，正在进入大厅…");
                DrawDownloadSummary();
                GUILayout.EndArea();
                return;
            }

            // 失败时根据错误类型提供重试或诊断提示。
            if (state == BootstrapState.Failed)
            {
                var error = _observedBootstrap.LastError;
                GUILayout.Label("更新失败");
                GUILayout.TextArea(ToChineseHotUpdateError(error), GUILayout.MinHeight(80f));
                if (error != null)
                    GUILayout.Label($"错误码：{error.Code}");
                DrawDownloadSummary();
                // 只有框架允许重试时才开放按钮，避免重复启动未完成的流程。
                GUI.enabled = _observedBootstrap.CanRetry;
                if (GUILayout.Button(_observedBootstrap.CanRetry ? "重试下载" : "需要重新安装客户端", GUILayout.Height(38f)))
                {
                    _updateUi.ResetForRetry();
                    _observedBootstrap.Retry();
                }
                GUI.enabled = true;
                GUILayout.EndArea();
                return;
            }

            GUILayout.Label(ToChineseStage(_updateUi.Progress.Stage));
            GUILayout.HorizontalSlider(_updateUi.Progress.NormalizedProgress, 0f, 1f);
            GUILayout.Label($"进度：{Mathf.RoundToInt(_updateUi.Progress.NormalizedProgress * 100f)}%");
            DrawDownloadSummary();
            GUILayout.EndArea();
        }

        // 展示资源数量、已下载字节和总量。
        private void DrawDownloadSummary()
        {
            if (!_updateUi.DownloadObserved)
            {
                if (_updateUi.Progress.Stage == HotUpdateStage.DownloadFiles && _updateUi.Progress.NormalizedProgress >= 1f)
                    GUILayout.Label("资源已是最新，无需下载。");
                return;
            }

            GUILayout.Label($"文件：{_updateUi.DownloadedFiles}/{_updateUi.TotalFiles}");
            GUILayout.Label($"数据：{FormatBytes(_updateUi.DownloadedBytes)}/{FormatBytes(_updateUi.TotalBytes)}");
        }

        // 显示用于辨认补丁版本的界面内容。
        private void DrawHotUpdateDemo()
        {
            if (!_hotUpdateBadge && string.IsNullOrEmpty(_hotUpdateAnnouncement))
                return;
            GUILayout.Space(8f);
            GUILayout.BeginHorizontal(GUI.skin.box);
            if (_hotUpdateBadge)
                GUILayout.Label(_hotUpdateBadge.texture, GUILayout.Width(72f), GUILayout.Height(72f));
            GUILayout.BeginVertical();
            GUILayout.Label(string.IsNullOrEmpty(_hotUpdateAnnouncement) ? "热更新演示资源已加载" : _hotUpdateAnnouncement);
            if (!string.IsNullOrEmpty(_hotUpdateContentVersion))
                GUILayout.Label($"内容版本：{_hotUpdateContentVersion}");
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
        }

        // 把框架内部启动阶段转换为玩家提示。
        // stage 为热更新阶段。
        internal static string ToChineseStage(HotUpdateStage stage)
        {
            return stage switch
            {
                HotUpdateStage.InitializeFramework => "正在初始化框架…",
                HotUpdateStage.InitializePackage => "正在初始化资源包…",
                HotUpdateStage.RequestVersion => "正在检查远端版本…",
                HotUpdateStage.LoadManifest => "正在读取资源清单…",
                HotUpdateStage.CreateDownloader => "发现更新，正在计算下载内容…",
                HotUpdateStage.DownloadFiles => "正在下载更新…",
                HotUpdateStage.LoadAotMetadata => "正在加载兼容元数据…",
                HotUpdateStage.LoadHotfixAssemblies => "正在加载热更新代码…",
                HotUpdateStage.StartHotfix => "正在启动热更新逻辑…",
                _ => "正在启动…"
            };
        }

        // 根据更新故障给出中文原因和可执行的处理方式。
        // error 为失败原因。
        internal static string ToChineseHotUpdateError(FrameworkError error)
        {
            if (error == null)
                return "启动失败，请查看日志。";
            return error.Code switch
            {
                "HU_VERSION_FAILED" => "无法取得补丁版本。请确认补丁服务器已启动，然后重试。",
                "HU_MANIFEST_FAILED" => "补丁清单下载失败。请检查网络和服务器文件后重试。",
                "HU_DOWNLOAD_FAILED" => "补丁文件下载失败。恢复服务器或网络后可以继续重试。",
                "HU_INIT_FAILED" => "资源系统初始化失败。请检查客户端文件是否完整。",
                "BOOT_UPDATE_EXCEPTION" => "更新流程出现异常。请检查日志后重试。",
                _ => error.Retryable ? $"{error.Message}\n恢复网络或服务器后可以重试。" : $"{error.Message}\n此错误需要重新安装兼容客户端。"
            };
        }

        // 根据字节数量选择可读单位。
        // bytes 为待显示的字节数。
        internal static string FormatBytes(long bytes)
        {
            if (bytes < 1024)
                return $"{Math.Max(0, bytes)} B";
            if (bytes < 1024 * 1024)
                return $"{bytes / 1024f:0.0} KiB";
            return $"{bytes / (1024f * 1024f):0.0} MiB";
        }

        // 绘制连接目标和操作按钮。
        private void DrawConnectionPage()
        {
            GUILayout.Space(10f);
            GUILayout.Label("服务器地址");
            GUILayout.BeginHorizontal();
            host = GUILayout.TextField(host, GUILayout.Width(300f));
            var portText = GUILayout.TextField(port.ToString(), GUILayout.Width(100f)); // 端口文本
            if (ushort.TryParse(portText, out var parsedPort) && parsedPort > 0)
                port = parsedPort;
            GUILayout.EndHorizontal();
            GUI.enabled = !_busy && _networkState != NetworkState.Connecting;
            if (GUILayout.Button("连接局域网服务器", GUILayout.Height(34f)))
                ConnectRequested?.Invoke();
            GUILayout.Space(8f);
            GUILayout.Label("也可以直接创建或加入（会先自动连接）");
            displayName = GUILayout.TextField(displayName, 16);
            if (GUILayout.Button("连接并创建房间"))
                CreateRequested?.Invoke();
            roomCode = GUILayout.TextField(roomCode, 6).Trim();
            if (GUILayout.Button("连接并加入房间"))
                JoinRequested?.Invoke();
            GUI.enabled = true;
        }

        // 提供建房和加入房间的操作。
        private void DrawLobbyPage()
        {
            GUILayout.Space(10f);
            GUILayout.Label("玩家昵称（1–16 字符）");
            displayName = GUILayout.TextField(displayName, 16);
            GUI.enabled = !_busy;
            if (GUILayout.Button("创建房间", GUILayout.Height(34f)))
                CreateRequested?.Invoke();

            GUILayout.Space(8f);
            GUILayout.Label("6 位房间码");
            roomCode = GUILayout.TextField(roomCode, 6).Trim();
            if (GUILayout.Button("加入房间", GUILayout.Height(34f)))
                JoinRequested?.Invoke();
            if (GUILayout.Button("断开连接"))
                DisconnectRequested?.Invoke();
            GUI.enabled = true;
        }

        // 列出房间成员并按身份开放准备或开局按钮。
        private void DrawRoomPage()
        {
            GUILayout.Space(10f);
            GUILayout.Label($"房间码：{_room.RoomCode}");
            GUILayout.Label($"成员：{_room.MemberCount}/{_room.MaximumPlayers}　阶段：{_room.Phase}");
            GUILayout.Space(6f);

            var localIsHost = false; // 本机是否为房主
            var localIsReady = false; // 本机是否已准备
            // 逐行显示房主、本人和各成员的准备状态。
            foreach (var member in _room.Members ?? Array.Empty<RoomMemberSnapshot>())
            {
                var suffix = member.IsHost ? " [房主]" : member.IsReady ? " [已准备]" : " [未准备]"; // 后缀
                GUILayout.Label($"• {member.DisplayName}{suffix}");
                if (member.MemberId == _room.LocalMemberId)
                {
                    localIsHost = member.IsHost;
                    localIsReady = member.IsReady;
                }
            }

            GUILayout.Space(8f);
            GUI.enabled = !_busy && _room.Phase == RoomPhase.Lobby;
            if (!localIsHost && GUILayout.Button(localIsReady ? "取消准备" : "准备", GUILayout.Height(34f)))
                ReadyRequested?.Invoke(!localIsReady);
            if (localIsHost && GUILayout.Button("开始游戏", GUILayout.Height(34f)))
                StartRequested?.Invoke();
            if (GUILayout.Button("退出房间"))
                LeaveRequested?.Invoke();
            GUI.enabled = true;
        }

        // 展示对局中的网络和角色状态。
        private void DrawInGamePanel()
        {
            GUILayout.BeginArea(new Rect(16f, 16f, 310f, 115f), "多人游戏", GUI.skin.box);
            GUILayout.Label($"房间 {_room.RoomCode}　{_room.MemberCount}/{_room.MaximumPlayers}");
            GUI.enabled = !_busy;
            if (GUILayout.Button("返回大厅"))
                LeaveRequested?.Invoke();
            GUI.enabled = true;
            GUILayout.EndArea();
        }

        // 根据快照展示可用玩法操作。
        private void DrawGameplayPanel()
        {
            var width = 410f; // 宽度
            GUILayout.BeginArea(new Rect(Mathf.Max(340f, Screen.width - width - 16f), 16f, width, 650f),
                "WP4 服务端权威玩法", GUI.skin.box);

            // 本机状态还未同步时不能根据他人的角色位置计算操作距离。
            if (!_gameplay.TryGetLocalPlayer(out var player))
            {
                GUILayout.Label("正在等待服务端发送完整世界快照…");
                GUILayout.TextArea(_gameplayStatus, GUILayout.MinHeight(45f));
                GUILayout.EndArea();
                return;
            }

            GUILayout.Label($"同步版本：{_gameplay.Revision}　玩家：{player.PlayerId}");
            GUILayout.Label($"背包　木材 {Quantity(player, GameplayItemIds.Wood)}　石材 {Quantity(player, GameplayItemIds.Stone)}　斧头 {Quantity(player, GameplayItemIds.Axe)}　金币 {Quantity(player, GameplayItemIds.Coin)}");
            var quest = player.Quest;
            GUILayout.Space(4f);
            GUILayout.Label("个人探索记录");
            GUILayout.Label($"采集木材 {quest.CollectedWood}　建造火堆 {quest.BuiltCampfires}　击败敌人 {quest.DefeatedEnemies}");
            var shared = _gameplay.SharedQuest; // 共享状态
            GUILayout.Label($"共享委托：木材 {shared.WoodContributed}/{shared.WoodRequired}　石材 {shared.StoneContributed}/{shared.StoneRequired}　贡献者 {shared.ContributorCount}/{shared.RequiredContributors}");
            GUILayout.Label(shared.Dialogue ?? string.Empty);
            GUI.enabled = !_gameplayBusy && shared.IsComplete && !shared.LocalRewardClaimed;
            if (GUILayout.Button(shared.LocalRewardClaimed ? "奖励已领取" : "领取共享奖励（每人 10 金币）"))
                RunGameplayRequest(callback => _gameplayService.ClaimQuestReward(callback), "任务奖励领取成功。");
            GUI.enabled = true;
            GUILayout.BeginHorizontal();
            GUI.enabled = !_gameplayBusy && Quantity(player, GameplayItemIds.Wood) > 0;
            if (GUILayout.Button("贡献 1 木"))
                RunGameplayRequest(callback => _gameplayService.Contribute(GameplayItemIds.Wood, 1, callback), "已贡献木材。");
            GUI.enabled = !_gameplayBusy && Quantity(player, GameplayItemIds.Stone) > 0;
            if (GUILayout.Button("贡献 1 石"))
                RunGameplayRequest(callback => _gameplayService.Contribute(GameplayItemIds.Stone, 1, callback), "已贡献石材。");
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            GUILayout.Label("资源（靠近至 3.25 米后采集）");
            // 根据剩余量和距离呈现可采集目标。
            foreach (var node in _gameplay.ResourceNodes ?? Array.Empty<GameplayResourceNodeSnapshot>())
            {
                GUILayout.BeginHorizontal();
                var distance = HorizontalDistance(player.Position, node.Position); // 交互距离
                var state = node.Remaining > 0 ? $"{node.Remaining}/{node.Capacity}" : $"刷新 {node.RespawnRemainingSeconds:0.0}s";
                GUILayout.Label($"{node.ItemId}　{state}　{distance:0.0}m", GUILayout.Width(280f));
                GUI.enabled = !_gameplayBusy && node.Remaining > 0 && distance <= 3.25f;
                if (GUILayout.Button("采集", GUILayout.Width(80f)))
                {
                    var nodeId = node.NodeId; // 采集点编号
                    RunGameplayRequest(callback => _gameplayService.Collect(nodeId, callback), $"已采集 {node.ItemId}。");
                }
                GUI.enabled = true;
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(6f);
            GUILayout.Label("建造（服务端扣除材料并校验位置）");
            GUI.enabled = !_gameplayBusy;
            if (GUILayout.Button("制作斧头（2 木 + 1 石）"))
                RunGameplayRequest(callback => _gameplayService.CraftAxe(callback), "斧头制作成功。");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("篝火（2 木 + 1 石）"))
            {
                var position = player.Position + new Vector3(2f, 0f, 0f); // 三维世界坐标
                RunGameplayRequest(callback => _gameplayService.Build(GameplayBuildingTypes.Firepit, position, 0f, callback), "火堆建造成功。");
            }
            if (GUILayout.Button("木墙（3 木）"))
            {
                var position = player.Position + new Vector3(0f, 0f, 2f); // 三维世界坐标
                RunGameplayRequest(callback => _gameplayService.Build(GameplayBuildingTypes.WallWood, position, 0f, callback), "木墙建造成功。");
            }
            GUILayout.EndHorizontal();
            GUI.enabled = true;
            GUILayout.Label($"当前建筑：{(_gameplay.Buildings?.Length ?? 0)}");

            GUILayout.Space(6f);
            GUILayout.Label("敌人（靠近至 3.5 米后攻击）");
            // 按敌人状态决定可用的攻击入口。
            foreach (var enemy in _gameplay.Enemies ?? Array.Empty<GameplayEnemySnapshot>())
            {
                GUILayout.BeginHorizontal();
                var distance = HorizontalDistance(player.Position, enemy.Position); // 交互距离
                var state = enemy.IsAlive ? $"生命 {enemy.Health}/{enemy.MaximumHealth}" : $"复活 {enemy.RespawnRemainingSeconds:0.0}s";
                GUILayout.Label($"{enemy.EnemyId}　{state}　{distance:0.0}m", GUILayout.Width(280f));
                GUI.enabled = !_gameplayBusy && enemy.IsAlive && distance <= 3.5f;
                if (GUILayout.Button("攻击", GUILayout.Width(80f)))
                {
                    var enemyId = enemy.EnemyId; // 敌人编号
                    RunGameplayRequest(callback => _gameplayService.Attack(enemyId, callback), "攻击已由服务端结算。");
                }
                GUI.enabled = true;
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(8f);
            GUI.enabled = !_gameplayBusy;
            if (GUILayout.Button("刷新完整状态"))
                RunGameplayRequest(callback => _gameplayService.Refresh(callback), "世界状态已刷新。");
            GUI.enabled = true;
            GUILayout.TextArea(_gameplayStatus, GUILayout.MinHeight(48f));
            GUILayout.EndArea();
        }

        // 等待服务返回并把结果反馈到界面。
        // requestFactory（请求构造函数）、successMessage（成功提示）。
        private void RunGameplayRequest(
            Func<Action<FrameworkResult<GameplaySnapshot>>, IEnumerator> requestFactory,
            string successMessage)
        {
            if (_gameplayBusy || _gameplayService == null)
                return;
            _gameplayBusy = true;
            StartCoroutine(requestFactory(result =>
            {
                _gameplayBusy = false;
                if (result.Succeeded)
                {
                    _gameplay = result.Value;
                    _gameplayStatus = successMessage;
                }
                else
                {
                    _gameplayStatus = $"{result.Error.Message}\n错误码：{result.Error.Code}";
                }
            }));
        }

        // 根据最新快照更新、创建或移除世界标记。
        private void SyncGameplayVisuals()
        {
            // 快照为空或已经离开对局时回收临时标记。
            if (_room.Phase != RoomPhase.InGame || !_gameplay.HasState)
            {
                ClearGameplayVisuals();
                return;
            }
            if (_visualRevision == _gameplay.Revision)
                return;
            _visualRevision = _gameplay.Revision;
            var activeKeys = new HashSet<string>(); // 活动标识集合

            // 同步采集点标记并登记仍在场的标识。
            foreach (var node in _gameplay.ResourceNodes ?? Array.Empty<GameplayResourceNodeSnapshot>())
            {
                var key = "resource:" + node.NodeId; // 查找键
                activeKeys.Add(key);
                var marker = GetOrCreateMarker(key, PrimitiveType.Sphere,
                    node.ItemId == GameplayItemIds.Wood ? new Color(0.48f, 0.28f, 0.1f) : Color.gray);
                marker.transform.position = node.Position;
                marker.transform.localScale = Vector3.one * 1.1f;
                marker.SetActive(node.Remaining > 0);
            }
            // 根据建筑标识恢复位置和朝向。
            foreach (var building in _gameplay.Buildings ?? Array.Empty<GameplayBuildingSnapshot>())
            {
                var key = "building:" + building.BuildingId; // 查找键
                activeKeys.Add(key);
                var marker = GetOrCreateMarker(key,
                    building.BuildingType == GameplayBuildingTypes.Firepit ? PrimitiveType.Cylinder : PrimitiveType.Cube,
                    building.BuildingType == GameplayBuildingTypes.Firepit ? new Color(1f, 0.35f, 0.05f) : new Color(0.35f, 0.18f, 0.06f));
                marker.transform.SetPositionAndRotation(building.Position, Quaternion.Euler(0f, building.Yaw, 0f));
                marker.transform.localScale = building.BuildingType == GameplayBuildingTypes.Firepit
                    ? new Vector3(1.1f, 0.25f, 1.1f)
                    : new Vector3(2.5f, 1.5f, 0.3f);
                marker.SetActive(true);
            }
            // 按敌人状态更新目标位置与可见性。
            foreach (var enemy in _gameplay.Enemies ?? Array.Empty<GameplayEnemySnapshot>())
            {
                var key = "enemy:" + enemy.EnemyId; // 查找键
                activeKeys.Add(key);
                var marker = GetOrCreateMarker(key, PrimitiveType.Capsule, new Color(0.65f, 0.08f, 0.08f)); // 世界标记
                marker.transform.position = enemy.Position;
                marker.transform.localScale = new Vector3(0.8f, 1.2f, 0.8f);
                marker.SetActive(enemy.IsAlive);
            }

            var stale = new List<string>(); // 失效项
            // 先收集失效标记，遍历期间不直接修改字典。
            foreach (var pair in _gameplayVisuals)
            {
                if (!activeKeys.Contains(pair.Key))
                    stale.Add(pair.Key);
            }
            // 移除当前快照已经不包含的标记。
            foreach (var key in stale)
            {
                if (_gameplayVisuals[key])
                    Destroy(_gameplayVisuals[key]);
                _gameplayVisuals.Remove(key);
            }
        }

        // 以稳定标识复用场景对象，避免每次同步都重新创建。
        // key（查找键）、type（数据类型）、color（控件颜色）。
        private GameObject GetOrCreateMarker(string key, PrimitiveType type, Color color)
        {
            if (_gameplayVisuals.TryGetValue(key, out var existing) && existing)
                return existing;
            var marker = GameObject.CreatePrimitive(type); // 世界标记
            marker.name = "[WP4] " + key;
            var collider = marker.GetComponent<Collider>(); // 碰撞体
            if (collider)
                Destroy(collider);
            var renderer = marker.GetComponent<Renderer>(); // 渲染器
            if (renderer)
                renderer.material.color = color;
            _gameplayVisuals[key] = marker;
            return marker;
        }

        // 销毁当前对局的临时标记。
        private void ClearGameplayVisuals()
        {
            // 离开对局时回收全部临时表现对象。
            foreach (var marker in _gameplayVisuals.Values)
            {
                if (marker)
                    Destroy(marker);
            }
            _gameplayVisuals.Clear();
            _visualRevision = -1;
        }

        // 统计指定物品在快照中的数量。
        // player（玩家对象）、itemId（物品标识）。
        private static int Quantity(GameplayPlayerSnapshot player, string itemId)
        {
            // 只累计目标物品，不混入其他材料。
            foreach (var item in player.Inventory ?? Array.Empty<GameplayInventoryItemSnapshot>())
            {
                if (string.Equals(item.ItemId, itemId, StringComparison.Ordinal))
                    return item.Quantity;
            }
            return 0;
        }

        // 只比较地面平面的距离，忽略高度差。
        // left（起点坐标）、right（终点坐标）。
        private static float HorizontalDistance(Vector3 left, Vector3 right)
        {
            left.y = 0f;
            right.y = 0f;
            return Vector3.Distance(left, right);
        }
    }
}
