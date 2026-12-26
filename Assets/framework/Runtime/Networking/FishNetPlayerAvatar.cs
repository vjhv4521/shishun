using System;
using System.Collections;
using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Object;
using Haven.Framework.Bootstrap;
using Haven.Framework.Core;
using Haven.Framework.Services;
using UnityEngine;

namespace Haven.Networking
{
    // 通过角色所有权划分输入采集、服务端模拟和客户端表现。
    [DisallowMultipleComponent]
    public sealed class FishNetPlayerAvatar : NetworkBehaviour, ISurvivalCommandRouter
    {
        // 在途请求。
        private readonly Dictionary<string, Action<FrameworkResult<AiQuestResponse>>> _pending = new Dictionary<string, Action<FrameworkResult<AiQuestResponse>>>();
        private readonly Dictionary<string, float> _processedSurvivalRequests = new Dictionary<string, float>(); // 已处理的生存请求
        private GatewayQuestClient _gateway; // 网关客户端
        private HavenNetworkSettings _settings; // 运行设置
        private INetworkPlayerSimulation _simulation; // 角色模拟器
        private Vector3 _serverInput; // 服务端输入
        private Vector3 _lastSentInput; // 最近发送的方向
        private float _nextInputSendAt; // 下次发送输入时刻
        private float _nextAiRequestAt; // 下次允许生成时刻
        private float _nextSurvivalSnapshotAt; // 下次生存快照时刻
        private float _nextPublicStateAt; // 下次公开状态同步时刻
        private float _nextSurvivalCommandAt; // 下次可执行生存命令时刻
        private float _nextSnapshotRequestAt; // 下次可请求快照时刻
        private long _survivalRevision; // 生存状态修订号
        private long _lastReceivedSurvivalRevision; // 已接收的最新修订号
        private bool _executingSurvivalCommand; // 是否正在执行权威命令
        private bool _simulationRoleInitialized; // 模拟身份是否就绪
        private bool _simulationServerRole; // 模拟端是否有服务端权限
        private bool _simulationOwnerRole; // 模拟端是否拥有角色
        private int _simulationPlayerId = -1; // 模拟角色编号

        internal event Action<SurvivalSnapshot> SurvivalSnapshotReceived; // 收到生存快照的通知
        internal event Action<SurvivalCommandCompleted> SurvivalCommandResultReceived; // 收到命令结果的通知

        // 操作是否应经网络转发。
        public bool ShouldRouteCommands => !_executingSurvivalCommand && IsOwner && IsClientStarted &&
                                           _simulation != null && _simulation.IsReady;
        public bool BlockLocalCommands => !_executingSurvivalCommand && IsOwner; // 是否拦截本机操作

        // 网络对象生成后准备角色模拟及服务引用。
        public override void OnStartNetwork()
        {
            base.OnStartNetwork();
            _settings = Resources.Load<HavenNetworkSettings>(HavenNetworkSettings.DefaultResourceName) ?? HavenNetworkSettings.CreateRuntimeDefault();
            if (IsServerStarted)
                _gateway = new GatewayQuestClient(_settings);
            EnsureSimulation();
        }

        // 客户端就绪后只为本机拥有者绑定操作入口。
        public override void OnStartClient()
        {
            base.OnStartClient();
            EnsureSimulation();
            if (!IsOwner)
                return;
            if (TryGetNetworkService(out var service))
                service.AttachLocalPlayer(this);
        }

        // 停止客户端时解除本机角色绑定。
        public override void OnStopClient()
        {
            if (IsOwner && TryGetNetworkService(out var service))
                service.DetachLocalPlayer(this);
            FailPending("AI_CLIENT_STOPPED", "The network player stopped before the AIGC request completed.");
            base.OnStopClient();
        }

        // 网络对象退场时释放模拟并结束待处理请求。
        public override void OnStopNetwork()
        {
            _simulation?.ShutdownNetworkRole();
            _simulation = null;
            _simulationRoleInitialized = false;
            _processedSurvivalRequests.Clear();
            _lastReceivedSurvivalRevision = 0;
            base.OnStopNetwork();
        }

        // 按本机角色和时间间隔分别驱动输入上传与状态下发。
        private void Update()
        {
            EnsureSimulation();
            if (IsOwner)
                SendLocalInput();
            if (IsServerStarted)
            {
                _simulation?.ApplyServerMovement(_serverInput);
                SendSurvivalState();
            }
        }

        // 发出可追踪的生存命令并等待权威回执。
        // command 为生存操作意图。
        public bool Submit(SurvivalCommand command)
        {
            if (!ShouldRouteCommands)
                return false;
            // 先补齐操作标识，再按固定字段顺序跨网络提交，回执沿用同一编号。
            if (string.IsNullOrWhiteSpace(command.RequestId))
                command.RequestId = Guid.NewGuid().ToString("N");
            ServerSubmitSurvivalCommand(
                command.RequestId,
                (byte)command.Type,
                command.TargetUid ?? string.Empty,
                command.DataId ?? string.Empty,
                command.ActionId ?? string.Empty,
                (byte)command.SourceInventory,
                (byte)command.TargetInventory,
                command.SourceSlot,
                command.TargetSlot,
                command.Quantity,
                command.Position,
                command.Rotation,
                _settings.ProtocolVersion);
            return true;
        }

        // 向服务端索取当前角色视图。
        internal bool RequestSurvivalRefresh()
        {
            if (!ShouldRouteCommands)
                return false;
            ServerRequestSurvivalSnapshot(_settings.ProtocolVersion);
            return true;
        }

        // 清空本机已收取的版本与等待状态。
        internal void ClearSurvivalClientState()
        {
            _lastReceivedSurvivalRevision = 0;
            SurvivalSnapshotReceived?.Invoke(SurvivalSnapshot.Empty);
        }

        // 登记任务请求并经角色发送给服务端。
        // request（请求数据）、completed（接收处理结果的回调）。
        internal IEnumerator RequestQuest(AiQuestRequest request, Action<FrameworkResult<AiQuestResponse>> completed)
        {
            if (!IsOwner || !IsClientStarted)
            {
                completed?.Invoke(Failure("AI_PLAYER_NOT_READY", "The local network player is not ready.", true));
                yield break;
            }

            var requestId = Guid.NewGuid().ToString("N"); // 请求标识
            var finished = false; // 是否结束
            FrameworkResult<AiQuestResponse> result = default;
            _pending.Add(requestId, value =>
            {
                result = value;
                finished = true;
            });

            ServerRequestQuest(
                requestId,
                Limit(request.NpcId, 64),
                Limit(request.PlayerMessage, 240),
                _settings.ProtocolVersion);

            var deadline = Time.realtimeSinceStartup + _settings.GatewayTimeoutSeconds + 5f; // 等待截止时刻
            // 在时间预算内等待任务响应。
            while (!finished && Time.realtimeSinceStartup < deadline)
                yield return null;

            if (!finished)
            {
                _pending.Remove(requestId);
                result = Failure("AI_REQUEST_TIMEOUT", "The Dedicated Server did not return an AIGC quest in time.", true);
            }
            completed?.Invoke(result);
        }

        // 在输入变化或达到发送间隔时上传移动方向。
        private void SendLocalInput()
        {
            if (Time.unscaledTime < _nextInputSendAt)
                return;
            var movement = _simulation != null && _simulation.IsReady
                ? _simulation.CaptureWorldMovement() : Vector3.zero;
            // 输入变化很小时抑制重复发送，减少静止角色的网络流量。
            if ((movement - _lastSentInput).sqrMagnitude > 0.0001f || movement.sqrMagnitude > 0f)
            {
                ServerSetInput(movement, _settings.ProtocolVersion);
                _lastSentInput = movement;
            }
            _nextInputSendAt = Time.unscaledTime + _settings.InputSendInterval;
        }

        // 服务端过滤异常数值并限制输入幅度。
        // input（客户端上传的移动向量）、protocolVersion（协议版本）。
        [ServerRpc]
        private void ServerSetInput(Vector3 input, int protocolVersion)
        {
            if (protocolVersion != _settings.ProtocolVersion || !IsFinite(input))
            {
                _serverInput = Vector3.zero;
                return;
            }
            input.y = 0f;
            _serverInput = Vector3.ClampMagnitude(input, 1f);
        }

        // 校验拥有者请求，处理去重和频率限制，再执行权威逻辑。
        // requestId（请求标识）、commandType（命令种类）、targetUid（目标对象唯一标识）、dataId（物品或配方标识）。
        // actionId（动作标识）、sourceInventory（来源容器类别）、targetInventory（目标容器类别）。
        // sourceSlot（来源格）、targetSlot（目标格）、quantity（物品数量）、position（世界空间位置向量）。
        // rotation（空间旋转）、protocolVersion（协议版本）。
        [ServerRpc]
        private void ServerSubmitSurvivalCommand(
            string requestId,
            byte commandType,
            string targetUid,
            string dataId,
            string actionId,
            byte sourceInventory,
            byte targetInventory,
            int sourceSlot,
            int targetSlot,
            int quantity,
            Vector3 position,
            Quaternion rotation,
            int protocolVersion)
        {
            // 协议检查先于参数解包，不把未知命令交给角色模拟器。
            if (protocolVersion != _settings.ProtocolVersion)
            {
                TargetSurvivalCommandResult(Owner, requestId, false, GameplayErrorCodes.ProtocolMismatch,
                    "客户端与房主的玩法协议版本不一致。");
                return;
            }
            // 使用请求编号关联回执，防止相同意图到达两次。
            if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64 ||
                _processedSurvivalRequests.ContainsKey(requestId))
            {
                TargetSurvivalCommandResult(Owner, requestId, false, GameplayErrorCodes.DuplicateRequest,
                    "该操作已经处理，未重复结算。");
                return;
            }

            var maximumTargetLength = (SurvivalCommandType)commandType == SurvivalCommandType.QuestAction
                ? 8192 : 128;
            if (targetUid?.Length > maximumTargetLength || dataId?.Length > 128 || actionId?.Length > 32)
            {
                TargetSurvivalCommandResult(Owner, requestId, false, GameplayErrorCodes.InvalidRequest,
                    "请求字段长度超过允许范围。");
                return;
            }
            // 服务器按本机时钟约束操作频率，无需依赖客户端时间。
            if (Time.unscaledTime < _nextSurvivalCommandAt)
            {
                TargetSurvivalCommandResult(Owner, requestId, false, GameplayErrorCodes.RateLimited,
                    "操作过快，请稍后重试。");
                return;
            }
            // 限制请求历史规模，同时阻止同一操作反复执行。
            if (_processedSurvivalRequests.Count >= 65536)
            {
                TargetSurvivalCommandResult(Owner, requestId, false, GameplayErrorCodes.RateLimited,
                    "本局操作记录已达到上限，请重新创建房间。");
                return;
            }
            _nextSurvivalCommandAt = Time.unscaledTime + 0.05f;

            _processedSurvivalRequests[requestId] = Time.unscaledTime;
            EnsureSimulation();
            // 角色可能刚刚生成，未接入地图时拒绝修改世界。
            if (_simulation == null || !_simulation.IsReady)
            {
                TargetSurvivalCommandResult(Owner, requestId, false, GameplayErrorCodes.NotInGame,
                    "生存世界尚未准备完成。");
                return;
            }

            // 用接收到的值重建操作意图，实际角色由本网络对象决定。
            var command = new SurvivalCommand
            {
                RequestId = requestId,
                Type = (SurvivalCommandType)commandType,
                TargetUid = targetUid,
                DataId = dataId,
                ActionId = actionId,
                SourceInventory = (SurvivalInventoryKind)sourceInventory,
                TargetInventory = (SurvivalInventoryKind)targetInventory,
                SourceSlot = sourceSlot,
                TargetSlot = targetSlot,
                Quantity = quantity,
                Position = position,
                Rotation = rotation
            };
            _executingSurvivalCommand = true;
            var succeeded = false; // 是否执行成功
            var errorCode = GameplayErrorCodes.InvalidRequest;
            var message = "房主未能执行该操作。"; // 消息内容
            try
            {
                succeeded = _simulation.ExecuteServerCommand(command, out errorCode, out message);
            }
            finally
            {
                _executingSurvivalCommand = false;
            }
            TargetSurvivalCommandResult(Owner, requestId, succeeded, errorCode, message);
            // 成功变更后尽快同步，让发起端得到最新状态。
            if (succeeded)
                SendSnapshotToOwner();
        }

        // 按允许的频率返回请求者自己的完整快照。
        // protocolVersion 为协议版本。
        [ServerRpc]
        private void ServerRequestSurvivalSnapshot(int protocolVersion)
        {
            if (protocolVersion == _settings.ProtocolVersion && Time.unscaledTime >= _nextSnapshotRequestAt)
            {
                _nextSnapshotRequestAt = Time.unscaledTime + 0.25f;
                SendSnapshotToOwner();
            }
        }

        // 仅把命令执行结果发送到对应客户端。
        // connection（网络连接）、requestId（请求标识）、succeeded（是否执行成功）、errorCode（错误码）。
        // message（消息内容）。
        [TargetRpc]
        private void TargetSurvivalCommandResult(NetworkConnection connection, string requestId, bool succeeded,
            string errorCode, string message)
        {
            var result = new SurvivalCommandCompleted(requestId, succeeded, errorCode, message);
            SurvivalCommandResultReceived?.Invoke(result);
            GameBootstrap.Instance?.Context?.Events.Publish(result);
        }

        // 根据修订号过滤过期状态后更新拥有者数据。
        // connection（网络连接）、json（序列化文本）。
        [TargetRpc]
        private void TargetSurvivalSnapshot(NetworkConnection connection, string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return;
            var snapshot = JsonUtility.FromJson<SurvivalSnapshot>(json);
            // 忽略空快照和旧修订，避免网络乱序让库存回退。
            if (!snapshot.HasState || snapshot.Revision <= _lastReceivedSurvivalRevision)
                return;
            _lastReceivedSurvivalRevision = snapshot.Revision;
            _simulation?.ApplySnapshot(snapshot);
            SurvivalSnapshotReceived?.Invoke(snapshot);
            GameBootstrap.Instance?.Context?.Events.Publish(new SurvivalSnapshotChanged(snapshot));
        }

        // 只把角色公开外观及状态应用到观察者。
        // playerId（玩家编号）、position（世界空间位置向量）、rotation（空间旋转）、isMoving（是否正在移动）。
        // isBusy（是否正忙）、isDead（是否死亡）、health（当前生命值）、equippedItemId（当前装备标识）。
        [ObserversRpc(BufferLast = true)]
        private void ObserversApplyPublicState(int playerId, Vector3 position, Quaternion rotation,
            bool isMoving, bool isBusy, bool isDead, float health, string equippedItemId)
        {
            // 主机已经持有权威状态，无需用广播覆盖本地模拟。
            if (IsServerStarted)
                return;
            _simulation?.ApplyPublicState(new SurvivalPublicPlayerSnapshot
            {
                PlayerId = playerId,
                Position = position,
                Rotation = rotation,
                IsMoving = isMoving,
                IsBusy = isBusy,
                IsDead = isDead,
                Health = health,
                EquippedItemId = equippedItemId
            });
        }

        // 分别投递所有者私有数据和其他玩家可见信息。
        private void SendSurvivalState()
        {
            if (_simulation == null || !_simulation.IsReady)
                return;
            // 观察者只需要动作、位置和外观等公开信息。
            if (Time.unscaledTime >= _nextPublicStateAt)
            {
                _nextPublicStateAt = Time.unscaledTime + _settings.InputSendInterval;
                var state = _simulation.CapturePublicState();
                ObserversApplyPublicState(state.PlayerId, state.Position, state.Rotation, state.IsMoving,
                    state.IsBusy, state.IsDead, state.Health, state.EquippedItemId ?? string.Empty);
            }
            // 完整快照单独发给拥有者，避免其他客户端拿到私人数据。
            if (Time.unscaledTime >= _nextSurvivalSnapshotAt)
            {
                _nextSurvivalSnapshotAt = Time.unscaledTime + 0.25f;
                SendSnapshotToOwner();
            }
        }

        // 为拥有者构造带修订号的快照。
        private void SendSnapshotToOwner()
        {
            if (!IsServerStarted || Owner == null || !Owner.IsActive || _simulation == null || !_simulation.IsReady)
                return;
            var snapshot = _simulation.CaptureSnapshot(++_survivalRevision);
            TargetSurvivalSnapshot(Owner, JsonUtility.ToJson(snapshot));
        }

        // 按网络角色和归属变化准备模拟组件。
        private void EnsureSimulation()
        {
            if (_simulation == null)
            {
                // 从角色组件中寻找实现模拟契约的对象。
                foreach (var behaviour in GetComponents<MonoBehaviour>())
                {
                    if (behaviour is INetworkPlayerSimulation simulation)
                    {
                        _simulation = simulation;
                        break;
                    }
                }
            }
            if (_simulation == null)
                return;
            var serverRole = IsServerStarted;
            var ownerRole = IsOwner;
            var playerId = Owner != null ? Owner.ClientId : -1; // 玩家编号
            if (_simulationRoleInitialized && serverRole == _simulationServerRole &&
                ownerRole == _simulationOwnerRole && playerId == _simulationPlayerId)
                return;
            _simulationServerRole = serverRole;
            _simulationOwnerRole = ownerRole;
            _simulationPlayerId = playerId;
            _simulationRoleInitialized = true;
            _simulation.InitializeNetworkRole(serverRole, ownerRole, playerId, this);
        }

        // 拒绝包含非法浮点数的输入。
        // value 为待检查的向量。
        private static bool IsFinite(Vector3 value)
        {
            return float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
        }

        // 接收任务生成请求并限制重复调用。
        // requestId（请求标识）、npcId（交互角色编号）、playerMessage（玩家发言）。
        // protocolVersion（协议版本）。
        [ServerRpc]
        private void ServerRequestQuest(string requestId, string npcId, string playerMessage, int protocolVersion)
        {
            if (protocolVersion != _settings.ProtocolVersion)
            {
                TargetQuestFailed(Owner, requestId, "NETWORK_PROTOCOL_MISMATCH", "Client and server protocol versions do not match.", false);
                return;
            }
            // 玩家短时间内重复发起生成时直接反馈冷却限制。
            if (Time.unscaledTime < _nextAiRequestAt)
            {
                TargetQuestFailed(Owner, requestId, "AI_RATE_LIMITED", "Please wait before requesting another generated quest.", true);
                return;
            }
            if (string.IsNullOrWhiteSpace(npcId) || string.IsNullOrWhiteSpace(playerMessage))
            {
                TargetQuestFailed(Owner, requestId, "AI_INVALID_REQUEST", "NPC id and player message are required.", false);
                return;
            }

            _nextAiRequestAt = Time.unscaledTime + _settings.AiRequestCooldownSeconds;
            StartCoroutine(ProcessQuest(requestId, Limit(npcId, 64), Limit(playerMessage, 240), Owner));
        }

        // 等待网关答复并校验结果，必要时使用本地候选。
        // requestId（请求标识）、npcId（交互角色编号）、playerMessage（玩家发言）、target（操作目标）。
        private IEnumerator ProcessQuest(string requestId, string npcId, string playerMessage, NetworkConnection target)
        {
            FrameworkResult<AiQuestResponse> gatewayResult = default; // 网关结果
            var completed = false;
            yield return _gateway.Generate(requestId, npcId, playerMessage, value =>
            {
                gatewayResult = value;
                completed = true;
            });

            AiQuestResponse response;
            // 网关超时或校验失败时沿用本地规则，保持任务可用。
            if (!completed || !gatewayResult.Succeeded)
            {
                response = QuestResponseValidator.CreateFallback(requestId);
                GameLog.Warning("AIGCServer", gatewayResult.Error?.Message ?? "AIGC gateway did not complete; local fallback was used.", "AI_FALLBACK_USED");
            }
            else
            {
                response = gatewayResult.Value;
            }

            TargetQuestCompleted(
                target,
                response.RequestId,
                response.Dialogue,
                response.QuestType,
                response.TargetId,
                response.Count,
                response.RewardId,
                (int)response.Source);
        }

        // 把有效任务交给对应的本地请求。
        // connection（网络连接）、requestId（请求标识）、dialogue（管事对白）、questType（任务类别）。
        // targetId（目标标识）、count（数量）、rewardId（奖励标识）、source（数据来源）。
        [TargetRpc]
        private void TargetQuestCompleted(NetworkConnection connection, string requestId, string dialogue, string questType, string targetId, int count, string rewardId, int source)
        {
            // 回执内容仍需经过本机规则校验，不能直接作为已经发放的奖励。
            var response = new AiQuestResponse
            {
                RequestId = requestId,
                Dialogue = dialogue,
                QuestType = questType,
                TargetId = targetId,
                Count = count,
                RewardId = rewardId,
                Source = source == (int)AiQuestSource.LocalFallback ? AiQuestSource.LocalFallback : AiQuestSource.DeepSeek
            };
            var validated = QuestResponseValidator.Validate(response); // 校验结果
            if (_pending.TryGetValue(requestId, out var callback))
            {
                _pending.Remove(requestId);
                callback(validated);
            }
            if (validated.Succeeded)
                GameBootstrap.Instance?.Context?.Events.Publish(new AiQuestCompleted(validated.Value));
            else
                GameBootstrap.Instance?.Context?.Events.Publish(new AiQuestFailed(validated.Error));
        }

        // 把拒绝原因返回给等待的客户端。
        // connection（网络连接）、requestId（请求标识）、code（诊断代码）、message（消息内容）。
        // retryable（是否允许重试）。
        [TargetRpc]
        private void TargetQuestFailed(NetworkConnection connection, string requestId, string code, string message, bool retryable)
        {
            var result = Failure(code, message, retryable);
            if (_pending.TryGetValue(requestId, out var callback))
            {
                _pending.Remove(requestId);
                callback(result);
            }
            GameBootstrap.Instance?.Context?.Events.Publish(new AiQuestFailed(result.Error));
        }

        // 从框架容器取得当前联网服务。
        // service 为服务实例。
        private bool TryGetNetworkService(out FishNetNetworkService service)
        {
            service = null;
            var context = GameBootstrap.Instance?.Context;
            return context != null && context.Services.TryResolve<INetworkService>(out var abstraction) && (service = abstraction as FishNetNetworkService) != null;
        }

        // 结束未得到应答的调用，避免离线后继续等待。
        // code（诊断代码）、message（消息内容）。
        private void FailPending(string code, string message)
        {
            if (_pending.Count == 0)
                return;
            var failure = Failure(code, message, true); // 失败结果
            // 逐个通知尚未返回的请求，防止离线后仍处于等待状态。
            foreach (var callback in _pending.Values)
                callback(failure);
            _pending.Clear();
        }

        // 限制传输文本的长度。
        // value（待截取的文本）、maximumLength（长度上限）。
        private static string Limit(string value, int maximumLength)
        {
            value = (value ?? string.Empty).Trim();
            return value.Length <= maximumLength ? value : value.Substring(0, maximumLength);
        }

        // 统一封装角色通信失败。
        // code（诊断代码）、message（消息内容）、retryable（是否允许重试）。
        private static FrameworkResult<AiQuestResponse> Failure(string code, string message, bool retryable)
        {
            return FrameworkResult<AiQuestResponse>.Failure(new FrameworkError(code, message, "AIGCClient", retryable));
        }
    }
}
