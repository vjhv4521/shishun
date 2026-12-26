using System;
using System.Collections;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using Haven.Framework.Core;
using Haven.Framework.Services;
using UnityEngine;

namespace Haven.Networking
{
    // 管理主机、客户端和本机网络角色之间的连接生命周期。
    internal sealed class FishNetNetworkService : INetworkService, INetworkHostService, ILLMService, ISurvivalSessionService, IDisposable
    {
        private readonly FrameworkContext _context; // 运行上下文
        private readonly NetworkManager _manager; // 网络管理器
        private readonly HavenNetworkSettings _settings; // 运行设置
        private readonly HavenRoomAuthenticator _authenticator; // 连接认证器
        private readonly NetworkStateMachine _stateMachine = new NetworkStateMachine(); // 连接状态机
        private FishNetPlayerAvatar _localPlayer; // 本机角色
        private bool _disposed; // 是否已释放
        private bool _disconnectRequested; // 断开请求事件

        // 安装连接、认证和远端成员变化监听。
        // context（运行上下文）、manager（网络管理器）、settings（运行设置）、authenticator（连接认证器）。
        public FishNetNetworkService(
            FrameworkContext context,
            NetworkManager manager,
            HavenNetworkSettings settings,
            HavenRoomAuthenticator authenticator)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _manager = manager ? manager : throw new ArgumentNullException(nameof(manager));
            _settings = settings ? settings : throw new ArgumentNullException(nameof(settings));
            _authenticator = authenticator ? authenticator : throw new ArgumentNullException(nameof(authenticator));

            _manager.ClientManager.OnClientConnectionState += OnClientConnectionState;
            _manager.ServerManager.OnRemoteConnectionState += OnRemoteConnectionState;
            _authenticator.OnClientAuthenticationResult += OnClientAuthenticationResult;
            if (_manager.ClientManager.Started)
                _stateMachine.Reset(NetworkState.Connecting);
        }

        public NetworkState State => _stateMachine.State; // 当前状态
        public bool IsConnected => State == NetworkState.Connected; // 是否已连接
        // 是否承载房间。
        public bool IsHosting => _manager && _manager.ServerManager.Started && _manager.ClientManager.Started && IsConnected;
        // 已连接节点数。
        public int ConnectedPeerCount
        {
            get
            {
                if (!_manager)
                    return 0;
                if (!_manager.ServerManager.Started)
                    return IsConnected ? 1 : 0;

                var count = 0;
                // 按当前服务的有效连接计算在线数量。
                foreach (var connection in _manager.ServerManager.Clients.Values)
                {
                    if (connection.IsAuthenticated)
                        count++;
                }
                return count;
            }
        }

        public NetworkEndpoint ConnectedEndpoint { get; private set; } // 当前连接端点
        public NetworkEndpoint ShareEndpoint { get; private set; } // 供其他设备连接的地址
        public int MaximumPlayers => _settings.MaximumPlayers; // 房间人数上限
        public FrameworkError LastError { get; private set; } // 最近错误
        public SurvivalSnapshot Current { get; private set; } = SurvivalSnapshot.Empty; // 当前生存快照

        // 先提供本地服务，再建立房主自己的客户端连接。
        // endpoint（连接地址）、completed（接收处理结果的回调）。
        public IEnumerator StartHost(NetworkEndpoint endpoint, Action<FrameworkResult> completed)
        {
            if (!TryBegin(false, out var beginFailure))
            {
                completed?.Invoke(beginFailure);
                yield break;
            }

            LastError = null;
            _disconnectRequested = false;
            ConnectedEndpoint = new NetworkEndpoint("127.0.0.1", endpoint.Port);
            ShareEndpoint = new NetworkEndpoint(LanAddressResolver.ResolveIPv4(), endpoint.Port);
            SetState(NetworkState.Starting, $"Starting a LAN room on UDP port {endpoint.Port}.");
            ConfigureTransport(ConnectedEndpoint);

            if (!_manager.ServerManager.Started && !_manager.ServerManager.StartConnection())
            {
                completed?.Invoke(Fail("NETWORK_HOST_SERVER_REJECTED", "FishNet could not start the room server.", true));
                yield break;
            }

            SetState(NetworkState.Connecting, "Room server started; authenticating the local host client.");
            // 房主也需要客户端连接，启动失败时收回已经建立的服务。
            if (!_manager.ClientManager.Started && !_manager.ClientManager.StartConnection())
            {
                completed?.Invoke(Fail("NETWORK_HOST_CLIENT_REJECTED", "The room server started, but its local client could not connect.", true));
                StopConnections();
                yield break;
            }

            yield return WaitForConnection(completed, "NETWORK_HOST_TIMEOUT", $"Could not create the room within {_settings.ConnectTimeoutSeconds:0.#} seconds.");
        }

        // 配置传输层并等待目标服务器接受连接。
        // endpoint（连接地址）、completed（接收处理结果的回调）。
        public IEnumerator Connect(NetworkEndpoint endpoint, Action<FrameworkResult> completed)
        {
            if (!TryBegin(true, out var beginFailure))
            {
                completed?.Invoke(beginFailure);
                yield break;
            }

            LastError = null;
            _disconnectRequested = false;
            ConnectedEndpoint = endpoint;
            ShareEndpoint = default;
            SetState(NetworkState.Starting, $"Starting a client connection to {endpoint}.");
            ConfigureTransport(endpoint);

            // 无法启动传输时立即结束，避免继续轮询一个未创建的连接。
            if (!_manager.ClientManager.StartConnection())
            {
                completed?.Invoke(Fail("NETWORK_START_REJECTED", "FishNet could not start the client connection.", true));
                yield break;
            }

            if (State == NetworkState.Starting)
                SetState(NetworkState.Connecting, $"Transport started; authenticating with {endpoint}.");
            yield return WaitForConnection(completed, "NETWORK_CONNECT_TIMEOUT", $"Could not connect to {endpoint} within {_settings.ConnectTimeoutSeconds:0.#} seconds.");
        }

        // 结束本机连接并清理会话。
        public void Disconnect()
        {
            if (_disposed)
                return;
            if (_manager.ServerManager.Started)
            {
                StopHost();
                return;
            }

            _disconnectRequested = true;
            if (_manager.ClientManager.Started)
                _manager.ClientManager.StopConnection();
            else if (State != NetworkState.Disconnected)
                SetState(NetworkState.Disconnected, "Client disconnect completed.");
            ConnectedEndpoint = default;
        }

        // 停止本机承载的服务及连接。
        public void StopHost()
        {
            if (_disposed || !_manager)
                return;
            _disconnectRequested = true;
            StopConnections();
            ConnectedEndpoint = default;
            ShareEndpoint = default;
            if (State != NetworkState.Disconnected)
                SetState(NetworkState.Disconnected, "Room host stopped.");
        }

        // 经已绑定的本机角色转交任务请求。
        // request（请求数据）、completed（接收处理结果的回调）。
        public IEnumerator RequestQuest(AiQuestRequest request, Action<FrameworkResult<AiQuestResponse>> completed)
        {
            if (!IsConnected || !_localPlayer)
            {
                completed?.Invoke(FrameworkResult<AiQuestResponse>.Failure(new FrameworkError(
                    "AI_NOT_CONNECTED",
                    "Connect to the Dedicated Server before requesting an AIGC quest.",
                    "AIGCClient",
                    true)));
                yield break;
            }

            yield return _localPlayer.RequestQuest(request, completed);
        }

        // 把生存命令转交给拥有该连接的网络角色。
        // command 为生存操作意图。
        public bool Submit(SurvivalCommand command)
        {
            return _localPlayer && _localPlayer.Submit(command);
        }

        // 请求本机角色的最新权威快照。
        // completed 为接收处理结果的回调。
        public IEnumerator Refresh(Action<FrameworkResult<SurvivalSnapshot>> completed)
        {
            if (!_localPlayer || !_localPlayer.RequestSurvivalRefresh())
            {
                completed?.Invoke(FrameworkResult<SurvivalSnapshot>.Failure(new FrameworkError(
                    GameplayErrorCodes.NotConnected, "生存会话尚未连接。", "SurvivalSession", true)));
                yield break;
            }

            var previousRevision = Current.Revision; // 上一修订号
            var deadline = Time.realtimeSinceStartup + _settings.RoomRequestTimeoutSeconds; // 等待截止时刻
            // 等待比请求前更新的修订号，避免把原快照当作新结果。
            while (_localPlayer && Current.Revision <= previousRevision && Time.realtimeSinceStartup < deadline)
                yield return null;

            // 只有修订号前进才能把这次刷新视为成功。
            if (Current.Revision > previousRevision)
                completed?.Invoke(FrameworkResult<SurvivalSnapshot>.Success(Current));
            else
                completed?.Invoke(FrameworkResult<SurvivalSnapshot>.Failure(new FrameworkError(
                    GameplayErrorCodes.RequestTimeout, "请求完整生存状态超时。", "SurvivalSession", true)));
        }

        // 丢弃本局客户端数据，避免带入下一次连接。
        public void ClearSession()
        {
            Current = SurvivalSnapshot.Empty;
            _localPlayer?.ClearSurvivalClientState();
            _context.Events.Publish(new SurvivalSnapshotChanged(Current));
        }

        // 登记当前拥有者并订阅其快照及命令回执。
        // player 为玩家对象。
        internal void AttachLocalPlayer(FishNetPlayerAvatar player)
        {
            if (_localPlayer)
                UnsubscribeLocalPlayer(_localPlayer);
            _localPlayer = player;
            if (_localPlayer)
            {
                _localPlayer.SurvivalSnapshotReceived += OnSurvivalSnapshot;
                _localPlayer.SurvivalCommandResultReceived += OnSurvivalCommandResult;
            }
        }

        // 角色失效时解除对应绑定。
        // player 为玩家对象。
        internal void DetachLocalPlayer(FishNetPlayerAvatar player)
        {
            // 旧角色延迟销毁时不能解除新角色的绑定。
            if (_localPlayer == player)
            {
                UnsubscribeLocalPlayer(_localPlayer);
                _localPlayer = null;
                Current = SurvivalSnapshot.Empty;
            }
        }

        // 释放服务订阅并结束仍在使用的连接。
        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_manager)
            {
                _manager.ClientManager.OnClientConnectionState -= OnClientConnectionState;
                _manager.ServerManager.OnRemoteConnectionState -= OnRemoteConnectionState;
                _authenticator.OnClientAuthenticationResult -= OnClientAuthenticationResult;
                StopConnections();
            }
            if (_localPlayer)
                UnsubscribeLocalPlayer(_localPlayer);
            _localPlayer = null;
            Current = SurvivalSnapshot.Empty;
            ConnectedEndpoint = default;
            ShareEndpoint = default;
            ForceState(NetworkState.Disconnected, "Network service disposed.");
        }

        // 轮询连接和认证结果，超过期限后返回失败。
        // completed（接收处理结果的回调）、timeoutCode（超时错误码）、timeoutMessage（超时提示）。
        private IEnumerator WaitForConnection(Action<FrameworkResult> completed, string timeoutCode, string timeoutMessage)
        {
            var deadline = Time.realtimeSinceStartup + _settings.ConnectTimeoutSeconds; // 等待截止时刻
            // 等待连接或认证结束，同时遵守超时限制。
            while ((State == NetworkState.Starting || State == NetworkState.Connecting) && Time.realtimeSinceStartup < deadline)
                yield return null;

            if (State == NetworkState.Connected)
            {
                completed?.Invoke(FrameworkResult.Success());
                yield break;
            }
            if (State == NetworkState.Failed && LastError != null)
            {
                completed?.Invoke(FrameworkResult.Failure(LastError));
                yield break;
            }

            var timeout = Fail(timeoutCode, timeoutMessage, true); // 超时限制
            StopConnections();
            completed?.Invoke(timeout);
        }

        // 检查当前状态是否允许启动新的网络操作。
        // clientOnly（是否仅启动客户端）、failure（失败结果）。
        private bool TryBegin(bool clientOnly, out FrameworkResult failure)
        {
            if (_disposed)
            {
                failure = Failure("NETWORK_DISPOSED", "Network service has already been disposed.", false);
                return false;
            }
            // 在启动和连接过程中拒绝重入，防止前后两次请求共用底层状态。
            if (State == NetworkState.Starting || State == NetworkState.Connecting)
            {
                failure = Failure("NETWORK_OPERATION_IN_PROGRESS", "A room connection operation is already in progress.", true);
                return false;
            }
            if (_manager.ServerManager.Started || IsHosting)
            {
                failure = Failure("NETWORK_ALREADY_HOSTING", "This process is already hosting a room.", false);
                return false;
            }
            if (_manager.ClientManager.Started || IsConnected)
            {
                failure = Failure("NETWORK_ALREADY_CONNECTED", clientOnly ? "This client is already connected to a room." : "Disconnect from the current room before creating another one.", false);
                return false;
            }

            failure = default;
            return true;
        }

        // 将目标主机和端口交给实际传输组件。
        // endpoint 为连接地址。
        private void ConfigureTransport(NetworkEndpoint endpoint)
        {
            _manager.TransportManager.Transport.SetClientAddress(endpoint.Host);
            _manager.TransportManager.Transport.SetPort(endpoint.Port);
            _manager.TransportManager.Transport.SetMaximumClients(_settings.MaximumPlayers + 1);
        }

        // 协调关闭客户端和服务端，避免旧连接残留。
        private void StopConnections()
        {
            if (!_manager)
                return;
            if (_manager.ClientManager.Started)
                _manager.ClientManager.StopConnection();
            if (_manager.ServerManager.Started)
                _manager.ServerManager.StopConnection(true);
        }

        // 将底层客户端事件映射为业务连接阶段。
        // args 为网络事件参数。
        private void OnClientConnectionState(ClientConnectionStateArgs args)
        {
            // 把底层连接事件转换成业务层可观察的状态。
            switch (args.ConnectionState)
            {
                case LocalConnectionState.Starting:
                    if (State == NetworkState.Idle || State == NetworkState.Disconnected || State == NetworkState.Failed)
                        SetState(NetworkState.Starting, "FishNet client is starting.");
                    break;
                case LocalConnectionState.Started:
                    if (State == NetworkState.Starting)
                        SetState(NetworkState.Connecting, "Transport connected; waiting for room authentication.");
                    break;
                case LocalConnectionState.Stopping:
                    break;
                case LocalConnectionState.Stopped:
                    _localPlayer = null;
                    if (State != NetworkState.Failed && State != NetworkState.Disconnected)
                        SetState(NetworkState.Disconnected, _disconnectRequested ? "Client disconnected." : "The room connection closed.");
                    if (_manager.ServerManager.Started && !_disconnectRequested)
                        _manager.ServerManager.StopConnection(true);
                    break;
            }
        }

        // 根据认证结果决定是否进入已连接状态。
        // accepted（是否接受）、errorCode（错误码）、errorMessage（错误说明）。
        private void OnClientAuthenticationResult(bool accepted, string errorCode, string errorMessage)
        {
            // 认证通过后才把传输层连接标记为可用。
            if (accepted)
            {
                LastError = null;
                SetState(NetworkState.Connected, "Room authentication succeeded.");
                return;
            }

            var code = string.IsNullOrWhiteSpace(errorCode) ? "NETWORK_CONNECTION_REJECTED" : errorCode; // 诊断代码
            var message = string.IsNullOrWhiteSpace(errorMessage) ? "The room rejected this connection." : errorMessage; // 消息内容
            LastError = new FrameworkError(code, message, "FishNet", code != "NETWORK_PROTOCOL_MISMATCH");
            SetState(NetworkState.Failed, message);
        }

        // 远端上下线时刷新在线数量。
        // connection（网络连接）、args（网络事件参数）。
        private void OnRemoteConnectionState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            _context.Events.Publish(new NetworkPeerCountChanged(ConnectedPeerCount));
        }

        // 记录连接失败原因并通知观察者。
        // code（诊断代码）、message（消息内容）、retryable（是否允许重试）。
        private FrameworkResult Fail(string code, string message, bool retryable)
        {
            LastError = new FrameworkError(code, message, "FishNet", retryable);
            SetState(NetworkState.Failed, message);
            return FrameworkResult.Failure(LastError);
        }

        // 按合法转换规则更新连接状态。
        // value（目标网络状态）、reason（原因说明）。
        private void SetState(NetworkState value, string reason)
        {
            if (State == value)
                return;
            var previous = State;
            if (!_stateMachine.TryTransition(value))
            {
                GameLog.Warning("FishNet", $"Rejected invalid network state transition {previous} -> {value}. {reason}", "NETWORK_STATE_INVALID");
                return;
            }
            PublishState(previous, value, reason);
        }

        // 在重置或底层事件中直接校正当前状态。
        // value（目标网络状态）、reason（原因说明）。
        private void ForceState(NetworkState value, string reason)
        {
            if (State == value)
                return;
            var previous = State;
            _stateMachine.Reset(value);
            PublishState(previous, value, reason);
        }

        // 广播状态变化，供大厅同步提示。
        // previous（变化前的值）、value（目标网络状态）、reason（原因说明）。
        private void PublishState(NetworkState previous, NetworkState value, string reason)
        {
            _context.Events.Publish(new NetworkStateChanged(previous, value, reason));
            _context.Events.Publish(new NetworkPeerCountChanged(ConnectedPeerCount));
            GameLog.Info("FishNet", $"Network state {previous} -> {value}. {reason}", "NETWORK_STATE", _context.CorrelationId);
        }

        // 封装网络故障供协程回调读取。
        // code（诊断代码）、message（消息内容）、retryable（是否允许重试）。
        private static FrameworkResult Failure(string code, string message, bool retryable)
        {
            return FrameworkResult.Failure(new FrameworkError(code, message, "FishNet", retryable));
        }

        // 接收本机专属的生存快照。
        // snapshot 为状态快照。
        private void OnSurvivalSnapshot(SurvivalSnapshot snapshot)
        {
            Current = snapshot;
        }

        // 把生存操作结果交给等待中的调用方。
        // result 为服务端操作回执。
        private void OnSurvivalCommandResult(SurvivalCommandCompleted result)
        {
            if (!result.Succeeded)
                GameLog.Warning("SurvivalSession", result.Message, result.ErrorCode);
        }

        // 取消本机角色上的事件订阅。
        // player 为玩家对象。
        private void UnsubscribeLocalPlayer(FishNetPlayerAvatar player)
        {
            player.SurvivalSnapshotReceived -= OnSurvivalSnapshot;
            player.SurvivalCommandResultReceived -= OnSurvivalCommandResult;
        }
    }
}
