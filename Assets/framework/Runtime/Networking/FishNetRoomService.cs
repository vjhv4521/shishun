using System;
using System.Collections;
using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Managing.Scened;
using FishNet.Object;
using FishNet.Transporting;
using Haven.Framework.Core;
using Haven.Framework.Services;
using UnityEngine;

namespace Haven.Networking
{
    // 协调多房间成员关系、场景加载和掉线回退。
    internal sealed class FishNetRoomService : IRoomService, IDisposable
    {
        private const string GameSceneName = "WorldGenMap"; // 游戏场景名

        // 把房间请求与稍后到达的响应配对。
        private sealed class PendingRequest
        {
            public bool Completed; // 是否已收到结果
            public FrameworkResult<RoomSnapshot> Result; // 处理结果
        }

        private readonly FrameworkContext _context; // 运行上下文
        private readonly NetworkManager _manager; // 网络管理器
        private readonly HavenNetworkSettings _settings; // 运行设置
        private readonly MonoBehaviour _coroutineHost; // 协程宿主
        private readonly NetworkObject _playerPrefab; // 玩家预制体
        private readonly Dictionary<string, PendingRequest> _pendingRequests = new Dictionary<string, PendingRequest>(); // 等待回执的请求
        private readonly HashSet<int> _pendingSceneMembers = new HashSet<int>(); // 等待进图的成员
        private readonly HashSet<int> _lateJoiningMembers = new HashSet<int>(); // 中途加入的成员
        private RoomSession _session; // 当前会话
        private Coroutine _loadTimeoutRoutine; // 加载超时协程
        private bool _disposed; // 是否已释放

        // 建立房间索引并订阅网络与场景回调。
        // context（运行上下文）、manager（网络管理器）、settings（运行设置）、coroutineHost（协程宿主）。
        // playerPrefab（玩家预制体）。
        public FishNetRoomService(
            FrameworkContext context,
            NetworkManager manager,
            HavenNetworkSettings settings,
            MonoBehaviour coroutineHost,
            NetworkObject playerPrefab)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _manager = manager ? manager : throw new ArgumentNullException(nameof(manager));
            _settings = settings ? settings : throw new ArgumentNullException(nameof(settings));
            _coroutineHost = coroutineHost ? coroutineHost : throw new ArgumentNullException(nameof(coroutineHost));
            _playerPrefab = playerPrefab;

            Current = RoomSnapshot.Empty;
            _manager.ServerManager.RegisterBroadcast<RoomCommandBroadcast>(OnServerRoomCommand);
            _manager.ClientManager.RegisterBroadcast<RoomResponseBroadcast>(OnClientRoomResponse);
            // 房间回执与主动推送分开监听，前者需要关联本机请求。
            _manager.ClientManager.RegisterBroadcast<RoomSnapshotBroadcast>(OnClientRoomSnapshot);
            _manager.ClientManager.RegisterBroadcast<RoomLoadProgressBroadcast>(OnClientLoadProgress);
            _manager.ServerManager.OnRemoteConnectionState += OnRemoteConnectionState;
            _manager.ClientManager.OnClientConnectionState += OnClientConnectionState;
            _manager.SceneManager.OnClientPresenceChangeEnd += OnClientPresenceChangeEnd;
            _manager.SceneManager.OnLoadPercentChange += OnSceneLoadPercentChange;
        }

        public RoomSnapshot Current { get; private set; } // 当前房间快照

        // 向服务端申请建立新房间。
        // displayName（显示昵称）、completed（接收处理结果的回调）。
        public IEnumerator CreateRoom(string displayName, Action<FrameworkResult<RoomSnapshot>> completed)
        {
            return SendRequest(new RoomCommandBroadcast
            {
                Command = RoomCommand.Create,
                DisplayName = displayName
            }, completed);
        }

        // 提交房间码和昵称，等待接纳。
        // roomCode（房间码）、displayName（显示昵称）、completed（接收处理结果的回调）。
        public IEnumerator JoinRoom(string roomCode, string displayName, Action<FrameworkResult<RoomSnapshot>> completed)
        {
            return SendRequest(new RoomCommandBroadcast
            {
                Command = RoomCommand.Join,
                RoomCode = roomCode,
                DisplayName = displayName
            }, completed);
        }

        // 请求更改自己的准备标志。
        // ready（目标准备状态）、completed（接收处理结果的回调）。
        public IEnumerator SetReady(bool ready, Action<FrameworkResult<RoomSnapshot>> completed)
        {
            return SendRequest(new RoomCommandBroadcast
            {
                Command = RoomCommand.SetReady,
                Ready = ready
            }, completed);
        }

        // 由房主申请进入游戏加载阶段。
        // completed 为接收处理结果的回调。
        public IEnumerator StartGame(Action<FrameworkResult<RoomSnapshot>> completed)
        {
            return SendRequest(new RoomCommandBroadcast { Command = RoomCommand.StartGame }, completed);
        }

        // 请求解除成员关系并返回大厅。
        // completed 为接收处理结果的回调。
        public IEnumerator LeaveRoom(Action<FrameworkResult<RoomSnapshot>> completed)
        {
            return SendRequest(new RoomCommandBroadcast { Command = RoomCommand.Leave }, completed);
        }

        // 撤销注册并结束尚未完成的房间操作。
        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            if (_loadTimeoutRoutine != null && _coroutineHost)
                _coroutineHost.StopCoroutine(_loadTimeoutRoutine);
            _loadTimeoutRoutine = null;

            if (_manager)
            {
                // 撤销注册时使用和安装阶段一致的事件及处理方法。
                _manager.ServerManager.UnregisterBroadcast<RoomCommandBroadcast>(OnServerRoomCommand);
                _manager.ClientManager.UnregisterBroadcast<RoomResponseBroadcast>(OnClientRoomResponse);
                _manager.ClientManager.UnregisterBroadcast<RoomSnapshotBroadcast>(OnClientRoomSnapshot);
                _manager.ClientManager.UnregisterBroadcast<RoomLoadProgressBroadcast>(OnClientLoadProgress);
                _manager.ServerManager.OnRemoteConnectionState -= OnRemoteConnectionState;
                _manager.ClientManager.OnClientConnectionState -= OnClientConnectionState;
                _manager.SceneManager.OnClientPresenceChangeEnd -= OnClientPresenceChangeEnd;
                _manager.SceneManager.OnLoadPercentChange -= OnSceneLoadPercentChange;
            }

            FailAllPending(RoomErrorCodes.NotConnected, "房间服务已停止。");
            SetCurrent(RoomSnapshot.Empty);
            _pendingSceneMembers.Clear();
            _lateJoiningMembers.Clear();
            _session = null;
        }

        // 检查连接是否属于已进入对局的房间。
        // clientId 为客户端编号。
        internal bool IsInGameMember(int clientId)
        {
            return _session != null && _session.Phase == RoomPhase.InGame && _session.Contains(clientId);
        }

        // 枚举可参与当前对局的成员编号。
        internal int[] InGameMemberIds()
        {
            return _session != null && _session.Phase == RoomPhase.InGame
                ? _session.MemberIds()
                : Array.Empty<int>();
        }

        // 附上请求标识并等待对应回执或超时。
        // command（房间操作请求）、completed（接收处理结果的回调）。
        private IEnumerator SendRequest(RoomCommandBroadcast command, Action<FrameworkResult<RoomSnapshot>> completed)
        {
            if (_disposed || !_manager.ClientManager.Started)
            {
                completed?.Invoke(Failure(RoomErrorCodes.NotConnected, "尚未连接 Dedicated Server。", true));
                yield break;
            }

            command.RequestId = Guid.NewGuid().ToString("N");
            command.ProtocolVersion = _settings.ProtocolVersion;
            var pending = new PendingRequest(); // 在途请求
            _pendingRequests.Add(command.RequestId, pending);
            _manager.ClientManager.Broadcast(command, Channel.Reliable);

            var deadline = Time.realtimeSinceStartup + _settings.RoomRequestTimeoutSeconds; // 等待截止时刻
            // 在超时前等待本次房间操作的对应回执。
            while (!pending.Completed && Time.realtimeSinceStartup < deadline && _manager.ClientManager.Started)
                yield return null;

            _pendingRequests.Remove(command.RequestId);
            if (!pending.Completed)
                pending.Result = Failure(RoomErrorCodes.RequestTimeout, "房间请求超时，请重试。", true);
            completed?.Invoke(pending.Result);
        }

        // 从连接确定操作者并按命令分派房间逻辑。
        // connection（网络连接）、command（房间操作请求）、channel（消息通道）。
        private void OnServerRoomCommand(NetworkConnection connection, RoomCommandBroadcast command, Channel channel)
        {
            if (command.ProtocolVersion != _settings.ProtocolVersion)
            {
                SendFailure(connection, command.RequestId, RoomErrorCodes.ProtocolMismatch,
                    $"协议版本不一致：客户端 {command.ProtocolVersion}，服务器 {_settings.ProtocolVersion}。");
                return;
            }

            // 按命令类型分派创建、加入、准备、开局或离房操作。
            switch (command.Command)
            {
                case RoomCommand.Create:
                    HandleCreate(connection, command);
                    break;
                case RoomCommand.Join:
                    HandleJoin(connection, command);
                    break;
                case RoomCommand.SetReady:
                    HandleMutation(connection, command.RequestId, _session?.SetReady(connection.ClientId, command.Ready));
                    break;
                case RoomCommand.StartGame:
                    HandleStartGame(connection, command.RequestId);
                    break;
                case RoomCommand.Leave:
                    HandleLeave(connection, command.RequestId);
                    break;
                default:
                    // 未识别的房间命令直接返回错误，不更新成员状态。
                    SendFailure(connection, command.RequestId, RoomErrorCodes.NotFound, "未知房间命令。");
                    break;
            }
        }

        // 分配房间码并建立房主与房间的索引。
        // connection（网络连接）、command（房间操作请求）。
        private void HandleCreate(NetworkConnection connection, RoomCommandBroadcast command)
        {
            // 当前服务只维护一个活动房间，旧房间非空时不能覆盖。
            if (_session != null && !_session.IsEmpty)
            {
                var code = _session.Contains(connection.ClientId) ? RoomErrorCodes.AlreadyJoined : RoomErrorCodes.InProgress; // 结果代码
                SendFailure(connection, command.RequestId, code, "当前服务器已经承载一个逻辑房间。");
                return;
            }

            var created = RoomSession.Create(GenerateRoomCode(), _settings.MaximumPlayers, _settings.MinimumPlayers,
                connection.ClientId, command.DisplayName);
            if (!created.Succeeded)
            {
                SendFailure(connection, command.RequestId, created.Error.Code, created.Error.Message);
                return;
            }

            _session = created.Value;
            var snapshot = _session.SnapshotFor(connection.ClientId);
            SendSuccess(connection, command.RequestId, snapshot);
            BroadcastSnapshots();
        }

        // 核对目标房间，加入后同步成员及所处阶段。
        // connection（网络连接）、command（房间操作请求）。
        private void HandleJoin(NetworkConnection connection, RoomCommandBroadcast command)
        {
            // 先确认房间存在且房间码匹配，再核对成员资格。
            if (_session == null || _session.IsEmpty ||
                !string.Equals(_session.RoomCode, (command.RoomCode ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
            {
                SendFailure(connection, command.RequestId, RoomErrorCodes.NotFound, "没有找到该房间。");
                return;
            }

            var joiningInGame = _session.Phase == RoomPhase.InGame; // 是否中途加入
            // 中途加入需要已有的网络角色参与场景迁移。
            if (joiningInGame && (connection.FirstObject == null || !connection.FirstObject.IsSpawned))
            {
                SendFailure(connection, command.RequestId, RoomErrorCodes.LoadFailed, "玩家对象尚未就绪，请稍后重试。");
                return;
            }

            var result = _session.Join(connection.ClientId, command.DisplayName);
            if (!result.Succeeded)
            {
                SendFailure(connection, command.RequestId, result.Error.Code, result.Error.Message);
                return;
            }

            SendSuccess(connection, command.RequestId, result.Value);
            BroadcastSnapshots();
            if (!joiningInGame)
                return;

            _lateJoiningMembers.Add(connection.ClientId);
            // 只迁移新加入的成员，不重载正在运行的整局场景。
            var loadData = new SceneLoadData(GameSceneName)
            {
                MovedNetworkObjects = new[] { connection.FirstObject },
                ReplaceScenes = ReplaceOption.None,
                PreferredActiveScene = new PreferredScene(new SceneLookupData(GameSceneName)),
                Options = new LoadOptions { AutomaticallyUnload = true }
            };
            _manager.SceneManager.LoadConnectionScenes(new[] { connection }, loadData);
        }

        // 对已有房间执行状态变化并反馈结果。
        // connection（网络连接）、requestId（请求标识）、result（处理结果）。
        private void HandleMutation(NetworkConnection connection, string requestId, FrameworkResult<RoomSnapshot>? result)
        {
            if (!result.HasValue)
            {
                SendFailure(connection, requestId, RoomErrorCodes.NotFound, "当前没有房间。");
                return;
            }
            if (!result.Value.Succeeded)
            {
                SendFailure(connection, requestId, result.Value.Error.Code, result.Value.Error.Message);
                return;
            }

            SendSuccess(connection, requestId, result.Value.Value);
            BroadcastSnapshots();
        }

        // 检查开局资格，将成员一起转到游戏场景。
        // connection（网络连接）、requestId（请求标识）。
        private void HandleStartGame(NetworkConnection connection, string requestId)
        {
            if (_session == null)
            {
                SendFailure(connection, requestId, RoomErrorCodes.NotFound, "当前没有房间。");
                return;
            }

            var result = _session.BeginLoading(connection.ClientId);
            if (!result.Succeeded)
            {
                SendFailure(connection, requestId, result.Error.Code, result.Error.Message);
                return;
            }

            var connections = GetRoomConnections(out var movedObjects); // 连接集合
            // 开局前比对有效连接和成员数量，避免有人掉线后仍集体加载。
            if (connections.Length != _session.Count || movedObjects.Length != _session.Count)
            {
                _session.RollbackLoading();
                SendFailure(connection, requestId, RoomErrorCodes.LoadFailed, "玩家对象尚未就绪，请稍后重试。");
                BroadcastSnapshots();
                return;
            }

            _pendingSceneMembers.Clear();
            // 为本轮加载建立待确认成员集合。
            foreach (var memberId in _session.MemberIds())
                _pendingSceneMembers.Add(memberId);

            SendSuccess(connection, requestId, _session.SnapshotFor(connection.ClientId));
            BroadcastSnapshots();
            BroadcastLoadProgress(0f, "正在同步加载世界场景…");

            // 将本次开局涉及的角色一同带入游戏场景。
            var loadData = new SceneLoadData(GameSceneName)
            {
                MovedNetworkObjects = movedObjects,
                ReplaceScenes = ReplaceOption.None,
                PreferredActiveScene = new PreferredScene(new SceneLookupData(GameSceneName)),
                Options = new LoadOptions { AutomaticallyUnload = true }
            };
            _manager.SceneManager.LoadConnectionScenes(connections, loadData);
            _loadTimeoutRoutine = _coroutineHost.StartCoroutine(WatchLoadTimeout());
        }

        // 移除离房成员，处理房主交接和空房清理。
        // connection（网络连接）、requestId（请求标识）。
        private void HandleLeave(NetworkConnection connection, string requestId)
        {
            if (_session == null || !_session.Contains(connection.ClientId))
            {
                SendFailure(connection, requestId, RoomErrorCodes.NotFound, "你不在当前房间中。");
                return;
            }

            var previousPhase = _session.Phase; // 原房间阶段
            _session.Remove(connection.ClientId);
            _lateJoiningMembers.Remove(connection.ClientId);
            SendSuccess(connection, requestId, RoomSnapshot.Empty);

            // 加载中离房会改变原先的等待集合，需要一并处理剩余成员。
            if (previousPhase == RoomPhase.Loading)
            {
                _session.RollbackLoading();
                ReturnAllMembersToLobby(connection);
            }
            else if (previousPhase == RoomPhase.InGame)
            {
                ReturnConnectionToLobby(connection);
            }

            if (_session.IsEmpty)
                _session = null;
            else
                BroadcastSnapshots();
        }

        // 远端断开时修正成员关系及加载状态。
        // connection（网络连接）、args（网络事件参数）。
        private void OnRemoteConnectionState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState != RemoteConnectionState.Stopped || _session == null || !_session.Contains(connection.ClientId))
                return;

            var wasLoading = _session.Phase == RoomPhase.Loading; // 之前是否正在加载
            _session.Remove(connection.ClientId);
            _pendingSceneMembers.Remove(connection.ClientId);
            _lateJoiningMembers.Remove(connection.ClientId);
            // 最后一人断开时清理房间引用和本轮加载状态。
            if (_session.IsEmpty)
            {
                StopLoadTimeout();
                _session = null;
                _pendingSceneMembers.Clear();
                return;
            }

            // 加载期间掉线需要让剩余玩家回到一致的大厅状态。
            if (wasLoading)
            {
                _session.RollbackLoading();
                ReturnAllMembersToLobby(null);
            }
            BroadcastSnapshots();
        }

        // 本机断开时撤销等待请求并清空房间视图。
        // args 为网络事件参数。
        private void OnClientConnectionState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState != LocalConnectionState.Stopped)
                return;
            FailAllPending(RoomErrorCodes.NotConnected, "与服务器的连接已断开。");
            SetCurrent(RoomSnapshot.Empty);
        }

        // 场景成员关系更新完毕后确认加载或安排角色。
        // args 为网络事件参数。
        private void OnClientPresenceChangeEnd(ClientPresenceChangeEventArgs args)
        {
            if (!args.Added || args.Scene.name != GameSceneName || _session == null)
                return;
            if (_session.Phase == RoomPhase.InGame)
            {
                // 补入对局的连接单独处理，不计入原来的开局等待队列。
                if (!_lateJoiningMembers.Remove(args.Connection.ClientId))
                    return;
                PlacePlayer(args.Connection);
                BroadcastSnapshots();
                return;
            }
            if (_session.Phase != RoomPhase.Loading)
                return;
            // 同一连接的重复回调不能重复减少待加载人数。
            if (!_pendingSceneMembers.Remove(args.Connection.ClientId))
                return;

            PlacePlayer(args.Connection);

            var loaded = _session.Count - _pendingSceneMembers.Count; // 已进图人数
            BroadcastLoadProgress((float)loaded / _session.Count, $"已进入世界：{loaded}/{_session.Count}");
            // 等最后一位成员进入场景后再统一开始。
            if (_pendingSceneMembers.Count > 0)
                return;

            StopLoadTimeout();
            _session.CompleteLoading();
            BroadcastSnapshots();
        }

        // 将连接对应角色放入目标世界。
        // connection 为网络连接。
        private void PlacePlayer(NetworkConnection connection)
        {
            var player = connection.FirstObject;
            if (!player || _session == null)
                return;
            var index = Math.Max(0, Array.IndexOf(_session.MemberIds(), connection.ClientId)); // 索引
            var angle = index * Mathf.PI * 2f / Math.Max(1, _session.Count); // 角度
            player.transform.SetPositionAndRotation(
                new Vector3(Mathf.Cos(angle) * 2f, 1f, Mathf.Sin(angle) * 2f),
                Quaternion.identity);
        }

        // 把本地加载进度转交给观察者。
        // args 为网络事件参数。
        private void OnSceneLoadPercentChange(SceneLoadPercentEventArgs args)
        {
            if (_session == null || _session.Phase != RoomPhase.Loading)
                return;
            var loaded = _session.Count - _pendingSceneMembers.Count; // 已进图人数
            BroadcastLoadProgress(args.Percent, $"正在加载世界… {args.Percent:P0}");
            if (loaded > 0)
                BroadcastLoadProgress(Mathf.Max(args.Percent, (float)loaded / _session.Count), $"已进入世界：{loaded}/{_session.Count}");
        }

        // 超过等待时间仍未完成时执行回退。
        private IEnumerator WatchLoadTimeout()
        {
            var deadline = Time.realtimeSinceStartup + _settings.RoomLoadTimeoutSeconds; // 等待截止时刻
            // 仅在当前房间仍处于加载阶段时等待。
            while (!_disposed && _session != null && _session.Phase == RoomPhase.Loading &&
                   _pendingSceneMembers.Count > 0 && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            _loadTimeoutRoutine = null;
            // 超时回调可能属于上一轮加载，先确认当前阶段仍需回退。
            if (_disposed || _session == null || _session.Phase != RoomPhase.Loading || _pendingSceneMembers.Count == 0)
                yield break;

            GameLog.Warning("Room", "WorldGenMap load timed out; rolling the room back to Lobby.", RoomErrorCodes.RequestTimeout);
            _session.RollbackLoading();
            ReturnAllMembersToLobby(null);
            BroadcastSnapshots();
            BroadcastLoadProgress(0f, "场景加载超时，已返回房间。");
        }

        // 批量把仍在线的成员送回大厅。
        // additionalConnection 为额外通知的连接。
        private void ReturnAllMembersToLobby(NetworkConnection additionalConnection)
        {
            StopLoadTimeout();
            _pendingSceneMembers.Clear();
            if (_session != null)
            {
                // 逐个恢复仍在线的成员到大厅。
                foreach (var memberId in _session.MemberIds())
                {
                    if (_manager.ServerManager.Clients.TryGetValue(memberId, out var memberConnection))
                        ReturnConnectionToLobby(memberConnection);
                }
            }
            if (additionalConnection != null && additionalConnection.IsActive)
                ReturnConnectionToLobby(additionalConnection);
        }

        // 恢复指定连接的大厅场景和角色。
        // connection 为网络连接。
        private void ReturnConnectionToLobby(NetworkConnection connection)
        {
            if (connection == null || !connection.IsActive)
                return;
            if (connection.FirstObject != null && connection.FirstObject.IsSpawned)
                _manager.ServerManager.Despawn(connection.FirstObject);
            _manager.SceneManager.UnloadConnectionScenes(connection, new SceneUnloadData(GameSceneName));
            _coroutineHost.StartCoroutine(RestoreLobbyPlayer(connection));
        }

        // 重新建立大厅中可用的玩家表现。
        // connection 为网络连接。
        private IEnumerator RestoreLobbyPlayer(NetworkConnection connection)
        {
            yield return null;
            yield return null;
            if (_disposed || connection == null || !connection.IsActive || connection.FirstObject != null || !_playerPrefab)
                yield break;

            var player = _manager.GetPooledInstantiated(_playerPrefab, Vector3.zero, Quaternion.identity, true);
            _manager.ServerManager.Spawn(player, connection);
            _manager.SceneManager.AddOwnerToDefaultScene(player);
        }

        // 查找该房间当前有效的网络连接。
        // movedObjects 为随场景迁移的对象。
        private NetworkConnection[] GetRoomConnections(out NetworkObject[] movedObjects)
        {
            var connections = new List<NetworkConnection>(); // 连接集合
            var objects = new List<NetworkObject>();
            // 从房间成员编号取得可以参与迁移的连接。
            foreach (var memberId in _session.MemberIds())
            {
                if (!_manager.ServerManager.Clients.TryGetValue(memberId, out var connection) || !connection.IsActive)
                    continue;
                connections.Add(connection);
                if (connection.FirstObject != null && connection.FirstObject.IsSpawned)
                    objects.Add(connection.FirstObject);
            }
            movedObjects = objects.ToArray();
            return connections.ToArray();
        }

        // 按成员身份发送各自的房间快照。
        private void BroadcastSnapshots()
        {
            if (_session == null)
                return;
            // 只向本房间的在线成员发送各自视图。
            foreach (var memberId in _session.MemberIds())
            {
                if (_manager.ServerManager.Clients.TryGetValue(memberId, out var connection) && connection.IsActive)
                {
                    _manager.ServerManager.Broadcast(connection, new RoomSnapshotBroadcast
                    {
                        Snapshot = ToWire(_session.SnapshotFor(memberId))
                    });
                }
            }
        }

        // 向房间成员报告共同加载进度。
        // progress（当前进度）、message（消息内容）。
        private void BroadcastLoadProgress(float progress, string message)
        {
            if (_session == null)
                return;
            var data = new RoomLoadProgressBroadcast
            {
                Progress = Mathf.Clamp01(progress),
                LoadedMembers = _session.Count - _pendingSceneMembers.Count,
                TotalMembers = _session.Count,
                Message = message ?? string.Empty
            };
            // 将同一轮的加载人数同步到各成员。
            foreach (var memberId in _session.MemberIds())
            {
                if (_manager.ServerManager.Clients.TryGetValue(memberId, out var connection) && connection.IsActive)
                    _manager.ServerManager.Broadcast(connection, data);
            }
        }

        // 把房间操作的成功状态回送给请求者。
        // connection（网络连接）、requestId（请求标识）、snapshot（房间成员与阶段）。
        private void SendSuccess(NetworkConnection connection, string requestId, RoomSnapshot snapshot)
        {
            _manager.ServerManager.Broadcast(connection, new RoomResponseBroadcast
            {
                RequestId = requestId,
                Succeeded = true,
                Snapshot = ToWire(snapshot)
            });
        }

        // 对被拒绝的操作返回明确原因。
        // connection（网络连接）、requestId（请求标识）、code（结果代码）、message（消息内容）。
        // retryable（是否允许重试）。
        private void SendFailure(NetworkConnection connection, string requestId, string code, string message, bool retryable = false)
        {
            _manager.ServerManager.Broadcast(connection, new RoomResponseBroadcast
            {
                RequestId = requestId,
                Succeeded = false,
                ErrorCode = code,
                ErrorMessage = message,
                Retryable = retryable,
                Snapshot = ToWire(RoomSnapshot.Empty)
            });
        }

        // 以请求编号定位等待中的房间操作。
        // response（服务响应）、channel（消息通道）。
        private void OnClientRoomResponse(RoomResponseBroadcast response, Channel channel)
        {
            if (!_pendingRequests.TryGetValue(response.RequestId ?? string.Empty, out var pending))
                return;
            pending.Result = response.Succeeded
                ? FrameworkResult<RoomSnapshot>.Success(FromWire(response.Snapshot))
                : Failure(response.ErrorCode, response.ErrorMessage, response.Retryable);
            pending.Completed = true;
            if (response.Succeeded)
                SetCurrent(pending.Result.Value);
        }

        // 接收服务端主动推送的成员及阶段变化。
        // broadcast（广播消息）、channel（消息通道）。
        private void OnClientRoomSnapshot(RoomSnapshotBroadcast broadcast, Channel channel)
        {
            SetCurrent(FromWire(broadcast.Snapshot));
        }

        // 向上层转发房间加载进度。
        // broadcast（广播消息）、channel（消息通道）。
        private void OnClientLoadProgress(RoomLoadProgressBroadcast broadcast, Channel channel)
        {
            _context.Events.Publish(new RoomGameLoadProgressChanged(
                broadcast.Progress, broadcast.LoadedMembers, broadcast.TotalMembers, broadcast.Message));
        }

        // 缓存最新房间视图并通知界面。
        // snapshot 为房间成员与阶段。
        private void SetCurrent(RoomSnapshot snapshot)
        {
            Current = snapshot;
            _context.Events.Publish(new RoomSnapshotChanged(snapshot));
        }

        // 让所有未完成的请求以相同故障结束。
        // code（结果代码）、message（消息内容）。
        private void FailAllPending(string code, string message)
        {
            // 连接结束时唤醒所有房间请求。
            foreach (var pending in _pendingRequests.Values)
            {
                pending.Result = Failure(code, message, true);
                pending.Completed = true;
            }
            _pendingRequests.Clear();
        }

        // 取消不再适用的加载超时协程。
        private void StopLoadTimeout()
        {
            if (_loadTimeoutRoutine != null && _coroutineHost)
                _coroutineHost.StopCoroutine(_loadTimeoutRoutine);
            _loadTimeoutRoutine = null;
        }

        // 生成当前未被占用的房间码。
        private static string GenerateRoomCode()
        {
            return UnityEngine.Random.Range(0, 1000000).ToString("D6");
        }

        // 把成员及阶段打包为可传输结构。
        // snapshot 为房间成员与阶段。
        private static RoomSnapshotWire ToWire(RoomSnapshot snapshot)
        {
            var source = snapshot.Members ?? Array.Empty<RoomMemberSnapshot>();
            var members = new RoomMemberWire[source.Length]; // 房间成员
            // 将成员视图按原顺序转成网络结构。
            for (var index = 0; index < source.Length; index++)
            {
                members[index] = new RoomMemberWire
                {
                    MemberId = source[index].MemberId,
                    DisplayName = source[index].DisplayName,
                    IsHost = source[index].IsHost,
                    IsReady = source[index].IsReady
                };
            }
            return new RoomSnapshotWire
            {
                RoomCode = snapshot.RoomCode ?? string.Empty,
                Phase = snapshot.Phase,
                MaximumPlayers = snapshot.MaximumPlayers,
                LocalMemberId = snapshot.LocalMemberId,
                Members = members
            };
        }

        // 重建供业务层读取的房间视图。
        // wire 为网络传输结构。
        private static RoomSnapshot FromWire(RoomSnapshotWire wire)
        {
            var source = wire.Members ?? Array.Empty<RoomMemberWire>();
            var members = new RoomMemberSnapshot[source.Length]; // 房间成员
            // 按收到的成员顺序恢复大厅视图。
            for (var index = 0; index < source.Length; index++)
            {
                members[index] = new RoomMemberSnapshot
                {
                    MemberId = source[index].MemberId,
                    DisplayName = source[index].DisplayName ?? string.Empty,
                    IsHost = source[index].IsHost,
                    IsReady = source[index].IsReady
                };
            }
            return new RoomSnapshot
            {
                RoomCode = wire.RoomCode ?? string.Empty,
                Phase = wire.Phase,
                MaximumPlayers = wire.MaximumPlayers,
                LocalMemberId = wire.LocalMemberId,
                Members = members
            };
        }

        // 封装房间操作的失败原因。
        // code（结果代码）、message（消息内容）、retryable（是否允许重试）。
        private static FrameworkResult<RoomSnapshot> Failure(string code, string message, bool retryable = false)
        {
            return FrameworkResult<RoomSnapshot>.Failure(new FrameworkError(
                string.IsNullOrEmpty(code) ? RoomErrorCodes.NotFound : code,
                message ?? "房间请求失败。", "Room", retryable));
        }
    }
}
