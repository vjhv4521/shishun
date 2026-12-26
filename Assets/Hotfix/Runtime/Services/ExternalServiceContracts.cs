using System;
using System.Collections;
using Haven.Framework.Core;
using Haven.Framework.Services;

namespace Haven.Hotfix.Services
{
    // 未安装联网组件时提供可预期的离线行为。
    public sealed class OfflineNetworkService : INetworkService
    {
        public NetworkState State { get; private set; } = NetworkState.Idle; // 当前状态
        public bool IsConnected { get; private set; } // 是否已连接
        public int ConnectedPeerCount => IsConnected ? 1 : 0; // 已连接节点数
        public NetworkEndpoint ConnectedEndpoint { get; private set; } // 当前连接端点
        public FrameworkError LastError => null; // 最近错误

        // 向调用方反馈当前无法联网。
        // endpoint（连接地址）、completed（接收处理结果的回调）。
        public IEnumerator Connect(NetworkEndpoint endpoint, Action<FrameworkResult> completed)
        {
            State = NetworkState.Connected;
            IsConnected = true;
            ConnectedEndpoint = endpoint;
            completed?.Invoke(FrameworkResult.Success());
            yield break;
        }

        // 结束本地连接流程。
        public void Disconnect()
        {
            State = NetworkState.Disconnected;
            IsConnected = false;
            ConnectedEndpoint = default;
        }
    }

    // 在线模型不可用时提供确定的任务替代方案。
    public sealed class LocalFallbackLlmService : ILLMService
    {
        // 从本地规则返回任务结果。
        // request（请求数据）、completed（接收处理结果的回调）。
        public IEnumerator RequestQuest(AiQuestRequest request, Action<FrameworkResult<AiQuestResponse>> completed)
        {
            completed?.Invoke(FrameworkResult<AiQuestResponse>.Success(new AiQuestResponse
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Dialogue = "通信暂不可用，请先收集基础物资。",
                QuestType = "Collect",
                TargetId = "Wood",
                Count = 3,
                RewardId = "Food",
                Source = AiQuestSource.LocalFallback
            }));
            yield break;
        }
    }

    // 缺少房间后端时统一回应房间操作。
    public sealed class OfflineRoomService : IRoomService
    {
        public RoomSnapshot Current => RoomSnapshot.Empty; // 离线房间视图

        // 反馈当前无法建房。
        // displayName（显示昵称）、completed（接收处理结果的回调）。
        public IEnumerator CreateRoom(string displayName, Action<FrameworkResult<RoomSnapshot>> completed)
        {
            return Fail(completed);
        }

        // 反馈当前无法加入房间。
        // roomCode（房间码）、displayName（显示昵称）、completed（接收处理结果的回调）。
        public IEnumerator JoinRoom(string roomCode, string displayName, Action<FrameworkResult<RoomSnapshot>> completed)
        {
            return Fail(completed);
        }

        // 反馈无法同步准备状态。
        // ready（目标准备状态）、completed（接收处理结果的回调）。
        public IEnumerator SetReady(bool ready, Action<FrameworkResult<RoomSnapshot>> completed)
        {
            return Fail(completed);
        }

        // 反馈无法启动联机对局。
        // completed 为接收处理结果的回调。
        public IEnumerator StartGame(Action<FrameworkResult<RoomSnapshot>> completed)
        {
            return Fail(completed);
        }

        // 处理离线状态下的离房请求。
        // completed 为接收处理结果的回调。
        public IEnumerator LeaveRoom(Action<FrameworkResult<RoomSnapshot>> completed)
        {
            return Fail(completed);
        }

        // 生成统一的离线房间错误。
        // completed 为接收处理结果的回调。
        private static IEnumerator Fail(Action<FrameworkResult<RoomSnapshot>> completed)
        {
            completed?.Invoke(FrameworkResult<RoomSnapshot>.Failure(new FrameworkError(
                RoomErrorCodes.NotConnected, "当前运行环境未安装 FishNet 房间服务。", "OfflineRoom", true)));
            yield break;
        }
    }
}
