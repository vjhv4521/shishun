using System;
using System.Collections;
using Haven.Framework.Core;
using Haven.Framework.Demo;
using Haven.Framework.Resources;
using Haven.Framework.Services;
using Haven.Hotfix.Flow;
using UnityEngine;

namespace Haven.Hotfix.Lobby
{
    // 协调大厅界面、网络连接、房间操作和游戏流程。
    internal sealed class LobbyPresenter : IDisposable
    {
        private readonly HavenDemoHud _view; // 界面视图
        private readonly INetworkService _network; // 网络服务
        private readonly IRoomService _rooms; // 房间服务
        private readonly IGameFlowService _flow; // 流程控制
        private readonly IResourceService _resources; // 资源服务
        private readonly string _contentVersion; // 内容版本
        private readonly IDisposable _networkSubscription; // 网络事件订阅
        private readonly IDisposable _roomSubscription; // 房间事件订阅
        private readonly IDisposable _progressSubscription; // 进度事件订阅
        private ResourceLease<Sprite> _badgeLease; // 演示标记资源租约
        private bool _busy; // 是否正在处理请求
        private bool _disposed; // 是否已释放

        // 关联界面与服务并建立事件监听。
        // view（界面视图）、network（网络服务）、rooms（房间服务）、flow（流程控制）、events（事件总线）。
        // resources（资源服务）、contentVersion（内容版本）。
        public LobbyPresenter(HavenDemoHud view, INetworkService network, IRoomService rooms,
            IGameFlowService flow, IEventBus events, IResourceService resources, string contentVersion)
        {
            _view = view ?? throw new ArgumentNullException(nameof(view));
            _network = network ?? throw new ArgumentNullException(nameof(network));
            _rooms = rooms ?? throw new ArgumentNullException(nameof(rooms));
            _flow = flow ?? throw new ArgumentNullException(nameof(flow));
            _resources = resources ?? throw new ArgumentNullException(nameof(resources));
            _contentVersion = contentVersion ?? string.Empty;

            // 将界面操作转交给展示控制器，销毁时需对应退订。
            _view.ConnectRequested += OnConnectRequested;
            _view.DisconnectRequested += OnDisconnectRequested;
            _view.CreateRequested += OnCreateRequested;
            _view.JoinRequested += OnJoinRequested;
            _view.ReadyRequested += OnReadyRequested;
            _view.StartRequested += OnStartRequested;
            _view.LeaveRequested += OnLeaveRequested;

            // 分开接收连接、成员和加载事件，避免把连上服务器当成已进房。
            _networkSubscription = events.Subscribe<NetworkStateChanged>(OnNetworkChanged);
            _roomSubscription = events.Subscribe<RoomSnapshotChanged>(OnRoomChanged);
            _progressSubscription = events.Subscribe<RoomGameLoadProgressChanged>(OnLoadProgress);

            _view.SetNetworkState(_network.State);
            _view.SetRoom(_rooms.Current);
            _view.SetStatus(_network.IsConnected ? "已连接服务器，可以创建或加入房间。" : "请输入服务器地址并连接。");
            if (_network.IsConnected)
                MoveTo(GameFlowState.Lobby);
        }

        // 展示当前热更版本对应的演示内容。
        public IEnumerator InitializeHotUpdateDemo()
        {
            FrameworkResult<ResourceLease<Sprite>> result = default;
            yield return _resources.LoadAsset<Sprite>("HotUpdateDemoBadge", value => result = value);
            // 加载完成前视图可能已经退出，此时归还资源并停止更新。
            if (_disposed)
            {
                if (result.Succeeded)
                    result.Value.Dispose();
                yield break;
            }

            if (result.Succeeded)
            {
                _badgeLease = result.Value;
                _view.SetHotUpdateDemo(_badgeLease.Asset, HotUpdateDemoRevision.Announcement, _contentVersion);
            }
            else
            {
                _view.SetHotUpdateDemo(null, $"营地公告 {HotUpdateDemoRevision.Id}：热更新逻辑已生效，但徽章资源加载失败。", _contentVersion);
                GameLog.Warning("Lobby", result.Error?.Message ?? "Hot-update badge failed to load.", "HOTUPDATE_BADGE_LOAD_FAILED");
            }
        }

        // 解除界面、网络和房间订阅，避免重复响应。
        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _view.ConnectRequested -= OnConnectRequested;
            _view.DisconnectRequested -= OnDisconnectRequested;
            _view.CreateRequested -= OnCreateRequested;
            _view.JoinRequested -= OnJoinRequested;
            _view.ReadyRequested -= OnReadyRequested;
            _view.StartRequested -= OnStartRequested;
            _view.LeaveRequested -= OnLeaveRequested;
            _networkSubscription.Dispose();
            _roomSubscription.Dispose();
            _progressSubscription.Dispose();
            _badgeLease?.Dispose();
            _badgeLease = null;
            _view.ClearHotUpdateDemo();
        }

        // 处理仅建立连接的请求。
        private void OnConnectRequested()
        {
            Run(ConnectOnly());
        }

        // 请求断开当前会话。
        private void OnDisconnectRequested()
        {
            _network.Disconnect();
            _view.SetStatus("已断开服务器连接。");
        }

        // 按房主流程发起建房。
        private void OnCreateRequested()
        {
            Run(ConnectThenRoomOperation(() => _rooms.CreateRoom(_view.DisplayName, CompleteRoomOperation), "正在创建房间…"));
        }

        // 准备连接并提交加入信息。
        private void OnJoinRequested()
        {
            Run(ConnectThenRoomOperation(() => _rooms.JoinRoom(_view.RoomCode, _view.DisplayName, CompleteRoomOperation), "正在加入房间…"));
        }

        // 提交本机希望切换到的准备状态。
        // ready 为目标准备状态。
        private void OnReadyRequested(bool ready)
        {
            Run(RoomOperation(_rooms.SetReady(ready, CompleteRoomOperation), ready ? "正在准备…" : "正在取消准备…"));
        }

        // 向房间服务请求开始游戏。
        private void OnStartRequested()
        {
            Run(RoomOperation(_rooms.StartGame(CompleteRoomOperation), "正在启动游戏…"));
        }

        // 请求离开房间并恢复大厅交互。
        private void OnLeaveRequested()
        {
            if (_flow.Current == GameFlowState.InGame)
                MoveTo(GameFlowState.ReturningToLobby);
            Run(RoomOperation(_rooms.LeaveRoom(CompleteRoomOperation), "正在返回大厅…"));
        }

        // 仅执行网络连接，不改变房间成员。
        private IEnumerator ConnectOnly()
        {
            yield return EnsureConnected();
        }

        // 先等待网络可用，再执行指定房间操作。
        // operation（进行中的操作）、status（状态提示）。
        private IEnumerator ConnectThenRoomOperation(Func<IEnumerator> operation, string status)
        {
            yield return EnsureConnected();
            if (_network.IsConnected)
                yield return RoomOperation(operation(), status);
        }

        // 复用已有连接或等待目标端点连接完成。
        private IEnumerator EnsureConnected()
        {
            if (_network.IsConnected)
                yield break;

            SetBusy(true);
            _view.SetStatus($"正在连接 {_view.Host}:{_view.Port}…");
            FrameworkResult result = default;
            yield return _network.Connect(new NetworkEndpoint(_view.Host, _view.Port), value => result = value);
            SetBusy(false);
            // 调用成功后再推进流程，连接失败时保留可重试的界面。
            if (result.Succeeded)
            {
                _view.SetStatus("服务器连接成功。");
                MoveTo(GameFlowState.Lobby);
            }
            else
            {
                _view.SetStatus(ToChinese(result.Error));
            }
        }

        // 等待房间操作回执并集中处理结果。
        // operation（进行中的操作）、status（状态提示）。
        private IEnumerator RoomOperation(IEnumerator operation, string status)
        {
            SetBusy(true);
            _view.SetStatus(status);
            yield return operation;
            SetBusy(false);
        }

        // 根据成功快照或错误恢复按钮与提示。
        // result 为处理结果。
        private void CompleteRoomOperation(FrameworkResult<RoomSnapshot> result)
        {
            if (result.Succeeded)
            {
                _view.SetStatus(StatusFor(result.Value));
                OnRoomChanged(new RoomSnapshotChanged(result.Value));
            }
            else
            {
                _view.SetStatus(ToChinese(result.Error));
                if (_flow.Current == GameFlowState.ReturningToLobby)
                    MoveTo(GameFlowState.InGame);
            }
        }

        // 根据连接状态同步界面和游戏流程。
        // change 为变化通知。
        private void OnNetworkChanged(NetworkStateChanged change)
        {
            _view.SetNetworkState(change.Current);
            if (change.Current == NetworkState.Connected)
            {
                MoveTo(GameFlowState.Lobby);
                return;
            }
            // 断开或失败后清理房间显示，避免保留旧成员。
            if (change.Current == NetworkState.Disconnected || change.Current == NetworkState.Failed)
            {
                _view.SetRoom(RoomSnapshot.Empty);
                _view.SetStatus(change.Current == NetworkState.Failed ? "服务器连接失败。" : "服务器连接已断开。");
                MoveTo(GameFlowState.MainMenu);
                SetBusy(false);
            }
        }

        // 用最新成员和房间阶段更新大厅。
        // change 为变化通知。
        private void OnRoomChanged(RoomSnapshotChanged change)
        {
            _view.SetRoom(change.Snapshot);
            // 依据服务端返回的房间阶段决定大厅和游戏之间的跳转。
            switch (change.Snapshot.Phase)
            {
                case RoomPhase.Lobby:
                    // 从加载阶段回到大厅时同步修正游戏流程。
                    if (_flow.Current == GameFlowState.LoadingGame)
                    {
                        _view.SetStatus("本次开局已取消，房间准备状态已重置。");
                        MoveTo(GameFlowState.Room);
                    }
                    else if (_flow.Current == GameFlowState.Lobby)
                        MoveTo(GameFlowState.Room);
                    else if (_flow.Current == GameFlowState.ReturningToLobby)
                        MoveTo(GameFlowState.Lobby);
                    break;
                case RoomPhase.Loading:
                    if (_flow.Current == GameFlowState.Lobby)
                        MoveTo(GameFlowState.Room);
                    MoveTo(GameFlowState.LoadingGame);
                    break;
                // 收到对局快照时补齐可能错过的加载阶段，遵守流程转换限制。
                case RoomPhase.InGame:
                    if (_flow.Current == GameFlowState.Room)
                        MoveTo(GameFlowState.LoadingGame);
                    MoveTo(GameFlowState.InGame);
                    break;
                case RoomPhase.None:
                    if (_network.IsConnected && _flow.Current != GameFlowState.Lobby)
                        MoveTo(GameFlowState.Lobby);
                    break;
            }
        }

        // 显示房间进入游戏的加载进度。
        // progress 为当前进度。
        private void OnLoadProgress(RoomGameLoadProgressChanged progress)
        {
            _view.SetLoadProgress(progress);
            if (!string.IsNullOrEmpty(progress.Message))
                _view.SetStatus(progress.Message);
        }

        // 在界面协程宿主上驱动异步操作。
        // routine 为协程过程。
        private void Run(IEnumerator routine)
        {
            if (_busy || routine == null)
                return;
            _view.Run(routine);
        }

        // 限制重复提交并更新忙碌显示。
        // value 表示是否正在处理大厅请求。
        private void SetBusy(bool value)
        {
            _busy = value;
            _view.SetBusy(value);
        }

        // 经流程服务申请状态切换。
        // target 为操作目标。
        private void MoveTo(GameFlowState target)
        {
            if (_flow.Current != target)
                _flow.TryTransition(target);
        }

        // 为网络阶段提供可读提示。
        // snapshot 为房间成员与阶段。
        private static string StatusFor(RoomSnapshot snapshot)
        {
            return snapshot.Phase switch
            {
                RoomPhase.Lobby => $"已进入房间 {snapshot.RoomCode}。",
                RoomPhase.Loading => "所有人已准备，正在加载 WorldGenMap。",
                RoomPhase.InGame => "所有成员已进入 WorldGenMap。",
                _ => "已返回大厅。"
            };
        }

        // 按错误原因生成中文反馈。
        // error 为失败原因。
        private static string ToChinese(FrameworkError error)
        {
            if (error == null)
                return "操作失败，请重试。";
            return error.Code switch
            {
                RoomErrorCodes.NotFound => "没有找到该房间，请检查房间码。",
                RoomErrorCodes.Full => "房间已满。",
                RoomErrorCodes.InProgress => "房间已经开始游戏。",
                RoomErrorCodes.NotHost => "只有房主可以开始游戏。",
                RoomErrorCodes.MinimumPlayers => "至少需要两名玩家才能开始。",
                RoomErrorCodes.NotReady => "仍有玩家尚未准备。",
                RoomErrorCodes.InvalidName => "昵称必须包含 1–16 个有效字符。",
                RoomErrorCodes.DuplicateName => "房间内已有相同昵称。",
                RoomErrorCodes.RequestTimeout => "请求超时，请检查网络后重试。",
                RoomErrorCodes.ProtocolMismatch => "客户端与服务器版本不一致，请重新构建并更新双方。",
                RoomErrorCodes.LoadFailed => "玩家或场景尚未就绪，请稍后重试。",
                _ => error.Message
            };
        }
    }
}
