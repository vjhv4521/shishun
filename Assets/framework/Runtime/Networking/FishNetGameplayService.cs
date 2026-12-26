using System;
using System.Collections;
using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using Haven.Framework.Core;
using Haven.Framework.Services;
using UnityEngine;

namespace Haven.Networking
{
    // 在 FishNet 消息与权威玩法会话之间转交命令和快照。
    internal sealed class FishNetGameplayService : ICoopGameplayService, IDisposable
    {
        private const float SnapshotIntervalSeconds = 0.2f; // 快照发送间隔（秒）

        // 保存请求结束前需要匹配的回执状态。
        private sealed class PendingRequest
        {
            public bool Completed; // 是否已收到结果
            public FrameworkResult<GameplaySnapshot> Result; // 处理结果
            public string Command; // 操作命令
        }

        private readonly FrameworkContext _context; // 运行上下文
        private readonly NetworkManager _manager; // 网络管理器
        private readonly HavenNetworkSettings _settings; // 运行设置
        private readonly FishNetRoomService _roomService; // 房间服务
        private readonly MonoBehaviour _coroutineHost; // 协程宿主
        private readonly Dictionary<string, PendingRequest> _pendingRequests = new Dictionary<string, PendingRequest>(); // 等待回执的请求
        private AuthoritativeGameplaySession _session = new AuthoritativeGameplaySession(); // 当前会话
        private float _nextSnapshotAt; // 下次同步时刻
        private bool _serverSessionActive; // 服务端会话是否有效
        private bool _questRequested; // 是否已经申请任务
        private bool _disposed; // 是否已释放

        // 注册服务端命令与客户端响应，连接会话依赖。
        // context（运行上下文）、manager（网络管理器）、settings（运行设置）、roomService（房间服务）。
        // coroutineHost（协程宿主）。
        public FishNetGameplayService(
            FrameworkContext context,
            NetworkManager manager,
            HavenNetworkSettings settings,
            FishNetRoomService roomService,
            MonoBehaviour coroutineHost)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _manager = manager ? manager : throw new ArgumentNullException(nameof(manager));
            _settings = settings ? settings : throw new ArgumentNullException(nameof(settings));
            _roomService = roomService ?? throw new ArgumentNullException(nameof(roomService));
            _coroutineHost = coroutineHost ? coroutineHost : throw new ArgumentNullException(nameof(coroutineHost));
            _session.ValidatePlacement = ValidatePlacement;

            Current = GameplaySnapshot.Empty;
            _manager.ServerManager.RegisterBroadcast<GameplayCommandBroadcast>(OnServerCommand);
            _manager.ClientManager.RegisterBroadcast<GameplayResponseBroadcast>(OnClientResponse);
            _manager.ClientManager.RegisterBroadcast<GameplaySnapshotBroadcast>(OnClientSnapshot);
            _manager.ServerManager.OnRemoteConnectionState += OnRemoteConnectionState;
            _manager.ClientManager.OnClientConnectionState += OnClientConnectionState;
        }

        public GameplaySnapshot Current { get; private set; } // 最新玩法视图

        // 请求当前玩家可见的完整状态。
        // completed 为接收处理结果的回调。
        public IEnumerator Refresh(Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            return SendRequest(new GameplayCommandBroadcast { Command = GameplayCommand.Refresh }, completed);
        }

        // 发送目标采集点标识，请服务端判断是否可采。
        // resourceNodeId（资源点编号）、completed（接收处理结果的回调）。
        public IEnumerator Collect(string resourceNodeId, Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            return SendRequest(new GameplayCommandBroadcast
            {
                Command = GameplayCommand.Collect,
                TargetId = resourceNodeId
            }, completed);
        }

        // 提交制作斧头的意图，客户端不直接修改材料。
        // completed 为接收处理结果的回调。
        public IEnumerator CraftAxe(Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            return SendRequest(new GameplayCommandBroadcast { Command = GameplayCommand.CraftAxe }, completed);
        }

        // 请求向共享目标交付指定数量的物品。
        // itemId（物品标识）、quantity（物资数量）、completed（接收处理结果的回调）。
        public IEnumerator Contribute(string itemId, int quantity, Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            return SendRequest(new GameplayCommandBroadcast
            {
                Command = GameplayCommand.Contribute,
                TargetId = itemId,
                Quantity = quantity
            }, completed);
        }

        // 发送建筑类型、候选落点与水平朝向。
        // buildingType（建筑类别）、requestedPosition（候选世界坐标）、yaw（绕竖轴的角度（度））。
        // completed（接收处理结果的回调）。
        public IEnumerator Build(string buildingType, Vector3 requestedPosition, float yaw,
            Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            return SendRequest(new GameplayCommandBroadcast
            {
                Command = GameplayCommand.Build,
                TargetId = buildingType,
                RequestedPosition = requestedPosition,
                Yaw = yaw
            }, completed);
        }

        // 请求攻击指定敌人，命中和伤害由服务端结算。
        // enemyId（敌人编号）、completed（接收处理结果的回调）。
        public IEnumerator Attack(string enemyId, Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            return SendRequest(new GameplayCommandBroadcast
            {
                Command = GameplayCommand.Attack,
                TargetId = enemyId
            }, completed);
        }

        // 请求结算本人的共享任务奖励。
        // completed 为接收处理结果的回调。
        public IEnumerator ClaimQuestReward(Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            return SendRequest(new GameplayCommandBroadcast { Command = GameplayCommand.ClaimQuestReward }, completed);
        }

        // 驱动权威世界时间及周期同步。
        // now（当前时刻）、deltaTime（帧间隔（秒））。
        public void Tick(float now, float deltaTime)
        {
            if (_disposed || !_manager.ServerManager.Started)
                return;

            var memberIds = _roomService.InGameMemberIds(); // 成员编号集合
            // 最后一位成员离开后结束旧会话，下一局不能复用已消耗的资源。
            if (memberIds.Length == 0)
            {
                if (_serverSessionActive)
                {
                    _session = new AuthoritativeGameplaySession();
                    _session.ValidatePlacement = ValidatePlacement;
                    _serverSessionActive = false;
                    _questRequested = false;
                    _nextSnapshotAt = 0f;
                }
                return;
            }

            _serverSessionActive = true;
            if (!_questRequested)
            {
                _questRequested = true;
                _coroutineHost.StartCoroutine(GenerateQuestPresentation());
            }
            var changed = false; // 变化标记
            var activeMembers = new HashSet<int>(memberIds); // 当前有效成员
            // 清理已退出当前对局的玩家。
            foreach (var existingPlayerId in _session.PlayerIds())
            {
                if (!activeMembers.Contains(existingPlayerId))
                    changed |= _session.RemovePlayer(existingPlayerId);
            }
            // 用每个在线成员的实际位置更新服务器记录。
            foreach (var memberId in memberIds)
            {
                if (!_manager.ServerManager.Clients.TryGetValue(memberId, out var connection) ||
                    !connection.IsActive || connection.FirstObject == null)
                    continue;
                changed |= _session.AddOrUpdatePlayer(memberId, connection.FirstObject.transform.position);
            }
            changed |= _session.Step(now, deltaTime);
            // 变化标记配合发送间隔限制同步频率。
            if (changed && now >= _nextSnapshotAt)
            {
                _nextSnapshotAt = now + SnapshotIntervalSeconds;
                BroadcastSnapshots(now);
            }
        }

        // 解除网络监听并终止等待回执的请求。
        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_manager)
            {
                _manager.ServerManager.UnregisterBroadcast<GameplayCommandBroadcast>(OnServerCommand);
                _manager.ClientManager.UnregisterBroadcast<GameplayResponseBroadcast>(OnClientResponse);
                _manager.ClientManager.UnregisterBroadcast<GameplaySnapshotBroadcast>(OnClientSnapshot);
                _manager.ServerManager.OnRemoteConnectionState -= OnRemoteConnectionState;
                _manager.ClientManager.OnClientConnectionState -= OnClientConnectionState;
            }
            FailAllPending(GameplayErrorCodes.NotConnected, "玩法同步服务已停止。");
            SetCurrent(GameplaySnapshot.Empty);
        }

        // 关联请求与回执，在失败或超时后清理等待记录。
        // command（操作命令）、completed（接收处理结果的回调）。
        private IEnumerator SendRequest(
            GameplayCommandBroadcast command,
            Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            if (_disposed || !_manager.ClientManager.Started)
            {
                completed?.Invoke(Failure(GameplayErrorCodes.NotConnected, "尚未连接服务器。", true));
                yield break;
            }
            if (_roomService.Current.Phase != RoomPhase.InGame)
            {
                completed?.Invoke(Failure(GameplayErrorCodes.NotInGame, "当前不在联机游戏中。", false));
                yield break;
            }

            command.RequestId = Guid.NewGuid().ToString("N");
            command.ProtocolVersion = _settings.ProtocolVersion;
            var pending = new PendingRequest { Command = command.Command.ToString() }; // 在途请求
            _pendingRequests.Add(command.RequestId, pending);
            _manager.ClientManager.Broadcast(command, Channel.Reliable);

            var deadline = Time.realtimeSinceStartup + _settings.RoomRequestTimeoutSeconds; // 等待截止时刻
            // 等待对应回执，超时后停止挂起。
            while (!pending.Completed && Time.realtimeSinceStartup < deadline && _manager.ClientManager.Started)
                yield return null;

            _pendingRequests.Remove(command.RequestId);
            if (!pending.Completed)
                pending.Result = Failure(GameplayErrorCodes.RequestTimeout, "玩法请求超时，请重试。", true);
            completed?.Invoke(pending.Result);
        }

        // 从发送连接确定玩家身份，按命令分派并反馈结果。
        // connection（网络连接）、command（操作命令）、channel（消息通道）。
        private void OnServerCommand(NetworkConnection connection, GameplayCommandBroadcast command, Channel channel)
        {
            // 协议不匹配时提前拒绝，避免以错误格式解释命令。
            if (command.ProtocolVersion != _settings.ProtocolVersion)
            {
                SendFailure(connection, command.RequestId, GameplayErrorCodes.ProtocolMismatch,
                    $"协议版本不一致：客户端 {command.ProtocolVersion}，服务器 {_settings.ProtocolVersion}。");
                return;
            }
            if (connection == null || !connection.IsActive || !connection.IsAuthenticated)
            {
                SendFailure(connection, command.RequestId, GameplayErrorCodes.NotConnected, "连接尚未通过认证。");
                return;
            }
            // 未进入对局的连接不能直接操作世界。
            if (!_roomService.IsInGameMember(connection.ClientId) || connection.FirstObject == null)
            {
                SendFailure(connection, command.RequestId, GameplayErrorCodes.NotInGame, "当前连接不属于进行中的游戏。");
                return;
            }

            var now = Time.realtimeSinceStartup;
            var position = connection.FirstObject.transform.position; // 空间位置
            FrameworkResult<GameplaySnapshot> result;
            // 由操作类型决定调用哪条权威结算路径。
            switch (command.Command)
            {
                case GameplayCommand.Refresh:
                    result = _session.Refresh(connection.ClientId, command.RequestId, position);
                    break;
                case GameplayCommand.Collect:
                    result = _session.Collect(connection.ClientId, command.RequestId, command.TargetId, position, now);
                    break;
                // 建造请求同时传入候选落点与实际角色位置，后者来自连接绑定的角色。
                case GameplayCommand.Build:
                    result = _session.Build(connection.ClientId, command.RequestId, command.TargetId,
                        command.RequestedPosition, command.Yaw, position, now);
                    break;
                case GameplayCommand.Attack:
                    result = _session.Attack(connection.ClientId, command.RequestId, command.TargetId, position, now);
                    break;
                case GameplayCommand.ClaimQuestReward:
                    result = _session.ClaimReward(connection.ClientId, command.RequestId, position, now);
                    break;
                case GameplayCommand.CraftAxe:
                    result = _session.CraftAxe(connection.ClientId, command.RequestId, position, now);
                    break;
                case GameplayCommand.Contribute:
                    result = _session.Contribute(connection.ClientId, command.RequestId, command.TargetId,
                        command.Quantity, position, now);
                    break;
                default:
                    result = Failure(GameplayErrorCodes.InvalidRequest, "未知玩法命令。", false);
                    break;
            }

            // 失败只通知请求方，成功后再同步受影响的世界状态。
            if (!result.Succeeded)
            {
                SendFailure(connection, command.RequestId, result.Error.Code, result.Error.Message, result.Error.Retryable);
                return;
            }

            SendSuccess(connection, command.RequestId, result.Value);
            BroadcastSnapshots(now);
        }

        // 远端离线时移除相应玩法状态。
        // connection（网络连接）、args（网络事件参数）。
        private void OnRemoteConnectionState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState != RemoteConnectionState.Stopped)
                return;
            if (_session.RemovePlayer(connection.ClientId))
                BroadcastSnapshots(Time.realtimeSinceStartup);
        }

        // 本地连接结束时清空过期状态和待处理请求。
        // args 为网络事件参数。
        private void OnClientConnectionState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState != LocalConnectionState.Stopped)
                return;
            FailAllPending(GameplayErrorCodes.NotConnected, "与服务器的连接已断开。");
            SetCurrent(GameplaySnapshot.Empty);
        }

        // 逐个连接生成各自可见的数据，避免广播私有库存。
        // now 为当前时刻。
        private void BroadcastSnapshots(float now)
        {
            // 使用当前接收者身份构造快照，隔离个人数据。
            foreach (var memberId in _roomService.InGameMemberIds())
            {
                if (!_manager.ServerManager.Clients.TryGetValue(memberId, out var connection) || !connection.IsActive)
                    continue;
                _manager.ServerManager.Broadcast(connection, new GameplaySnapshotBroadcast
                {
                    Snapshot = ToWire(_session.SnapshotFor(memberId, now))
                });
            }
        }

        // 取得任务展示文案并关联当前会话。
        private IEnumerator GenerateQuestPresentation()
        {
            var activeSession = _session; // 活动会话
            var gateway = new GatewayQuestClient(_settings); // 网关客户端
            FrameworkResult<AiQuestResponse> result = default;
            yield return gateway.Generate(Guid.NewGuid().ToString("N"), "camp_steward",
                "请为双人合作收集木材与石料的营地委托写一句简短说明。", value => result = value);
            // 等待生成期间若已换局，丢弃旧结果。
            if (_disposed || !ReferenceEquals(activeSession, _session) || !_manager.ServerManager.Started)
                yield break;
            if (result.Succeeded)
                _session.SetQuestPresentation(result.Value.Dialogue,
                    result.Value.Source == AiQuestSource.DeepSeek ? "deepseek" : "local-fallback");
            BroadcastSnapshots(Time.realtimeSinceStartup);
        }

        // 结合场景空间检查候选建筑位置。
        // requested（申请值）、buildingType（建筑类别）。
        private static bool ValidatePlacement(Vector3 requested, string buildingType)
        {
            // 从提议位置上方向下检测，按有效命中的高度核对地表。
            var hits = Physics.RaycastAll(requested + Vector3.up * 8f, Vector3.down, 18f,
                ~0, QueryTriggerInteraction.Ignore);
            var surfaceY = float.NegativeInfinity; // 地表高度
            // 从射线命中中排除不应作为地面的对象。
            foreach (var hit in hits)
            {
                if (hit.collider.GetComponentInParent<FishNetPlayerAvatar>() != null ||
                    Vector3.Angle(hit.normal, Vector3.up) > 30f ||
                    Mathf.Abs(hit.point.y - requested.y) > 2.5f ||
                    hit.point.y <= surfaceY)
                    continue;
                surfaceY = hit.point.y;
            }
            // 没有命中有效地面时不能凭客户端高度确定落点。
            if (float.IsNegativeInfinity(surfaceY))
                return false;

            var halfExtents = buildingType == GameplayBuildingTypes.Firepit
                ? new Vector3(0.5f, 0.5f, 0.5f)
                : new Vector3(1.15f, 0.7f, 0.2f);
            // 检测盒中心上移半个盒高，底边贴近地表，检测轴与世界坐标轴对齐。
            var overlaps = Physics.OverlapBox(new Vector3(requested.x, surfaceY + halfExtents.y, requested.z),
                halfExtents, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
            // 逐个过滤允许重叠的对象，遇到阻挡即拒绝。
            foreach (var collider in overlaps)
            {
                if (collider is TerrainCollider ||
                    collider.GetComponentInParent<FishNetPlayerAvatar>() != null ||
                    collider.bounds.max.y <= surfaceY + 0.15f)
                    continue;
                return false;
            }
            return true;
        }

        // 向发起端回送成功结果及对应状态。
        // connection（网络连接）、requestId（请求标识）、snapshot（状态快照）。
        private void SendSuccess(NetworkConnection connection, string requestId, GameplaySnapshot snapshot)
        {
            _manager.ServerManager.Broadcast(connection, new GameplayResponseBroadcast
            {
                RequestId = requestId,
                Succeeded = true,
                Snapshot = ToWire(snapshot)
            });
        }

        // 向发起端回送错误码和原因。
        // connection（网络连接）、requestId（请求标识）、code（诊断代码）、message（消息内容）。
        // retryable（是否允许重试）。
        private void SendFailure(
            NetworkConnection connection,
            string requestId,
            string code,
            string message,
            bool retryable = false)
        {
            if (connection == null || !connection.IsActive)
                return;
            _manager.ServerManager.Broadcast(connection, new GameplayResponseBroadcast
            {
                RequestId = requestId ?? string.Empty,
                Succeeded = false,
                ErrorCode = code,
                ErrorMessage = message,
                Retryable = retryable,
                Snapshot = ToWire(_session.SnapshotFor(connection.ClientId, Time.realtimeSinceStartup))
            });
        }

        // 以请求标识匹配原调用，处理服务器应答。
        // response（服务响应）、channel（消息通道）。
        private void OnClientResponse(GameplayResponseBroadcast response, Channel channel)
        {
            // 迟到或已完成的回执不应再次唤醒调用方。
            if (!_pendingRequests.TryGetValue(response.RequestId ?? string.Empty, out var pending))
                return;
            var snapshot = FromWire(response.Snapshot);
            pending.Result = response.Succeeded
                ? FrameworkResult<GameplaySnapshot>.Success(snapshot)
                : Failure(response.ErrorCode, response.ErrorMessage, response.Retryable);
            pending.Completed = true;
            SetCurrent(snapshot);
            _context.Events.Publish(new GameplayCommandCompleted(new GameplayCommandResult
            {
                RequestId = response.RequestId,
                Command = pending.Command,
                Succeeded = response.Succeeded,
                ErrorCode = response.ErrorCode,
                Message = response.ErrorMessage
            }));
        }

        // 将收到的快照转换为客户端视图。
        // broadcast（广播消息）、channel（消息通道）。
        private void OnClientSnapshot(GameplaySnapshotBroadcast broadcast, Channel channel)
        {
            SetCurrent(FromWire(broadcast.Snapshot));
        }

        // 替换当前视图并通知依赖变化的界面。
        // snapshot 为状态快照。
        private void SetCurrent(GameplaySnapshot snapshot)
        {
            Current = snapshot;
            _context.Events.Publish(new GameplaySnapshotChanged(snapshot));
            if (snapshot.TryGetLocalPlayer(out var player))
                _context.Events.Publish(new GameplayInventoryChanged(player.Inventory));
            _context.Events.Publish(new GameplaySharedQuestChanged(snapshot.SharedQuest));
        }

        // 连接中断时为每个等待者提供失败结果。
        // code（诊断代码）、message（消息内容）。
        private void FailAllPending(string code, string message)
        {
            // 通知全部在途请求结束，避免界面永久等待。
            foreach (var pending in _pendingRequests.Values)
            {
                pending.Result = Failure(code, message, true);
                pending.Completed = true;
            }
            _pendingRequests.Clear();
        }

        // 将业务数据映射为网络传输结构。
        // snapshot 为状态快照。
        private static GameplaySnapshotWire ToWire(GameplaySnapshot snapshot)
        {
            var players = snapshot.Players ?? Array.Empty<GameplayPlayerSnapshot>(); // 玩家集合
            var playerWires = new GameplayPlayerWire[players.Length]; // 玩家传输数据
            // 按玩家索引组装要发送的角色数据。
            for (var playerIndex = 0; playerIndex < players.Length; playerIndex++)
            {
                var inventory = players[playerIndex].Inventory ?? Array.Empty<GameplayInventoryItemSnapshot>(); // 物品容器
                var inventoryWires = new GameplayInventoryItemWire[inventory.Length]; // 库存传输数据
                // 逐项编码该玩家可以看到的物品。
                for (var itemIndex = 0; itemIndex < inventory.Length; itemIndex++)
                {
                    inventoryWires[itemIndex] = new GameplayInventoryItemWire
                    {
                        ItemId = inventory[itemIndex].ItemId,
                        Quantity = inventory[itemIndex].Quantity
                    };
                }
                var quest = players[playerIndex].Quest;
                playerWires[playerIndex] = new GameplayPlayerWire
                {
                    PlayerId = players[playerIndex].PlayerId,
                    Position = players[playerIndex].Position,
                    Inventory = inventoryWires,
                    // 玩家自己的任务与整局共享目标需要分别编码。
                    Quest = new GameplayQuestWire
                    {
                        QuestId = quest.QuestId,
                        CollectedWood = quest.CollectedWood,
                        RequiredWood = quest.RequiredWood,
                        BuiltCampfires = quest.BuiltCampfires,
                        RequiredCampfires = quest.RequiredCampfires,
                        DefeatedEnemies = quest.DefeatedEnemies,
                        RequiredEnemies = quest.RequiredEnemies,
                        RewardClaimed = quest.RewardClaimed
                    }
                };
            }

            var nodes = snapshot.ResourceNodes ?? Array.Empty<GameplayResourceNodeSnapshot>(); // 节点集合
            var nodeWires = new GameplayResourceNodeWire[nodes.Length]; // 资源点传输数据
            // 编码采集点位置和余量。
            for (var index = 0; index < nodes.Length; index++)
            {
                nodeWires[index] = new GameplayResourceNodeWire
                {
                    NodeId = nodes[index].NodeId,
                    ItemId = nodes[index].ItemId,
                    Position = nodes[index].Position,
                    Remaining = nodes[index].Remaining,
                    Capacity = nodes[index].Capacity,
                    RespawnRemainingSeconds = nodes[index].RespawnRemainingSeconds
                };
            }

            var buildings = snapshot.Buildings ?? Array.Empty<GameplayBuildingSnapshot>(); // 建筑集合
            var buildingWires = new GameplayBuildingWire[buildings.Length]; // 建筑传输数据
            // 编码已放置的建筑。
            for (var index = 0; index < buildings.Length; index++)
            {
                buildingWires[index] = new GameplayBuildingWire
                {
                    BuildingId = buildings[index].BuildingId,
                    BuildingType = buildings[index].BuildingType,
                    OwnerPlayerId = buildings[index].OwnerPlayerId,
                    Position = buildings[index].Position,
                    Yaw = buildings[index].Yaw
                };
            }

            var enemies = snapshot.Enemies ?? Array.Empty<GameplayEnemySnapshot>(); // 敌人集合
            var enemyWires = new GameplayEnemyWire[enemies.Length]; // 敌人传输数据
            // 编码敌人状态与复活信息。
            for (var index = 0; index < enemies.Length; index++)
            {
                enemyWires[index] = new GameplayEnemyWire
                {
                    EnemyId = enemies[index].EnemyId,
                    Position = enemies[index].Position,
                    Health = enemies[index].Health,
                    MaximumHealth = enemies[index].MaximumHealth,
                    TargetPlayerId = enemies[index].TargetPlayerId,
                    IsAlive = enemies[index].IsAlive,
                    RespawnRemainingSeconds = enemies[index].RespawnRemainingSeconds
                };
            }

            return new GameplaySnapshotWire
            {
                Revision = snapshot.Revision,
                LocalPlayerId = snapshot.LocalPlayerId,
                Players = playerWires,
                ResourceNodes = nodeWires,
                Buildings = buildingWires,
                Enemies = enemyWires,
                // 共同进度和本人领奖状态随同一份快照下发。
                SharedQuest = new GameplaySharedQuestWire
                {
                    QuestId = snapshot.SharedQuest.QuestId,
                    Dialogue = snapshot.SharedQuest.Dialogue,
                    Source = snapshot.SharedQuest.Source,
                    WoodContributed = snapshot.SharedQuest.WoodContributed,
                    WoodRequired = snapshot.SharedQuest.WoodRequired,
                    StoneContributed = snapshot.SharedQuest.StoneContributed,
                    StoneRequired = snapshot.SharedQuest.StoneRequired,
                    ContributorCount = snapshot.SharedQuest.ContributorCount,
                    RequiredContributors = snapshot.SharedQuest.RequiredContributors,
                    LocalRewardClaimed = snapshot.SharedQuest.LocalRewardClaimed
                }
            };
        }

        // 将传输数据还原为业务快照。
        // wire 为网络传输结构。
        private static GameplaySnapshot FromWire(GameplaySnapshotWire wire)
        {
            var playerWires = wire.Players ?? Array.Empty<GameplayPlayerWire>(); // 玩家传输数据
            var players = new GameplayPlayerSnapshot[playerWires.Length]; // 玩家集合
            // 按网络数组顺序恢复角色视图。
            for (var playerIndex = 0; playerIndex < playerWires.Length; playerIndex++)
            {
                var inventoryWires = playerWires[playerIndex].Inventory ?? Array.Empty<GameplayInventoryItemWire>(); // 库存传输数据
                var inventory = new GameplayInventoryItemSnapshot[inventoryWires.Length]; // 物品容器
                // 还原快照内的库存条目。
                for (var itemIndex = 0; itemIndex < inventoryWires.Length; itemIndex++)
                {
                    inventory[itemIndex] = new GameplayInventoryItemSnapshot
                    {
                        ItemId = inventoryWires[itemIndex].ItemId ?? string.Empty,
                        Quantity = inventoryWires[itemIndex].Quantity
                    };
                }
                var quest = playerWires[playerIndex].Quest;
                // 先恢复物品列表，再与对应玩家的位置及任务合成完整视图。
                players[playerIndex] = new GameplayPlayerSnapshot
                {
                    PlayerId = playerWires[playerIndex].PlayerId,
                    Position = playerWires[playerIndex].Position,
                    Inventory = inventory,
                    Quest = new GameplayQuestSnapshot
                    {
                        QuestId = quest.QuestId ?? string.Empty,
                        CollectedWood = quest.CollectedWood,
                        RequiredWood = quest.RequiredWood,
                        BuiltCampfires = quest.BuiltCampfires,
                        RequiredCampfires = quest.RequiredCampfires,
                        DefeatedEnemies = quest.DefeatedEnemies,
                        RequiredEnemies = quest.RequiredEnemies,
                        RewardClaimed = quest.RewardClaimed
                    }
                };
            }

            var nodeWires = wire.ResourceNodes ?? Array.Empty<GameplayResourceNodeWire>(); // 资源点传输数据
            var nodes = new GameplayResourceNodeSnapshot[nodeWires.Length]; // 节点集合
            // 还原采集节点。
            for (var index = 0; index < nodeWires.Length; index++)
            {
                nodes[index] = new GameplayResourceNodeSnapshot
                {
                    NodeId = nodeWires[index].NodeId ?? string.Empty,
                    ItemId = nodeWires[index].ItemId ?? string.Empty,
                    Position = nodeWires[index].Position,
                    Remaining = nodeWires[index].Remaining,
                    Capacity = nodeWires[index].Capacity,
                    RespawnRemainingSeconds = nodeWires[index].RespawnRemainingSeconds
                };
            }

            var buildingWires = wire.Buildings ?? Array.Empty<GameplayBuildingWire>(); // 建筑传输数据
            var buildings = new GameplayBuildingSnapshot[buildingWires.Length]; // 建筑集合
            // 还原建筑位置与方向。
            for (var index = 0; index < buildingWires.Length; index++)
            {
                buildings[index] = new GameplayBuildingSnapshot
                {
                    BuildingId = buildingWires[index].BuildingId ?? string.Empty,
                    BuildingType = buildingWires[index].BuildingType ?? string.Empty,
                    OwnerPlayerId = buildingWires[index].OwnerPlayerId,
                    Position = buildingWires[index].Position,
                    Yaw = buildingWires[index].Yaw
                };
            }

            var enemyWires = wire.Enemies ?? Array.Empty<GameplayEnemyWire>(); // 敌人传输数据
            var enemies = new GameplayEnemySnapshot[enemyWires.Length]; // 敌人集合
            // 还原敌人状态。
            for (var index = 0; index < enemyWires.Length; index++)
            {
                enemies[index] = new GameplayEnemySnapshot
                {
                    EnemyId = enemyWires[index].EnemyId ?? string.Empty,
                    Position = enemyWires[index].Position,
                    Health = enemyWires[index].Health,
                    MaximumHealth = enemyWires[index].MaximumHealth,
                    TargetPlayerId = enemyWires[index].TargetPlayerId,
                    IsAlive = enemyWires[index].IsAlive,
                    RespawnRemainingSeconds = enemyWires[index].RespawnRemainingSeconds
                };
            }

            return new GameplaySnapshot
            {
                Revision = wire.Revision,
                LocalPlayerId = wire.LocalPlayerId,
                Players = players,
                ResourceNodes = nodes,
                Buildings = buildings,
                Enemies = enemies,
                // 恢复共享任务时兼容传输中缺失的显示文本。
                SharedQuest = new GameplaySharedQuestSnapshot
                {
                    QuestId = wire.SharedQuest.QuestId ?? string.Empty,
                    Dialogue = wire.SharedQuest.Dialogue ?? string.Empty,
                    Source = wire.SharedQuest.Source ?? string.Empty,
                    WoodContributed = wire.SharedQuest.WoodContributed,
                    WoodRequired = wire.SharedQuest.WoodRequired,
                    StoneContributed = wire.SharedQuest.StoneContributed,
                    StoneRequired = wire.SharedQuest.StoneRequired,
                    ContributorCount = wire.SharedQuest.ContributorCount,
                    RequiredContributors = wire.SharedQuest.RequiredContributors,
                    LocalRewardClaimed = wire.SharedQuest.LocalRewardClaimed
                }
            };
        }

        // 统一创建玩法通信错误。
        // code（诊断代码）、message（消息内容）、retryable（是否允许重试）。
        private static FrameworkResult<GameplaySnapshot> Failure(string code, string message, bool retryable)
        {
            return FrameworkResult<GameplaySnapshot>.Failure(new FrameworkError(
                string.IsNullOrEmpty(code) ? GameplayErrorCodes.InvalidRequest : code,
                message ?? "玩法请求失败。", "Gameplay", retryable));
        }
    }
}
