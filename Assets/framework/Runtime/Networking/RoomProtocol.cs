using FishNet.Broadcast;
using Haven.Framework.Services;

namespace Haven.Networking
{
    // 区分房间内可发起的操作。
    internal enum RoomCommand : byte
    {
        Create, // 创建房间
        Join, // 加入房间
        SetReady, // 切换准备状态
        StartGame, // 开始对局
        Leave // 离开房间
    }

    // 封装一次房间命令的输入。
    internal struct RoomCommandBroadcast : IBroadcast
    {
        public string RequestId; // 请求标识
        public int ProtocolVersion; // 协议版本
        public RoomCommand Command; // 操作命令
        public string DisplayName; // 显示昵称
        public string RoomCode; // 房间码
        public bool Ready; // 目标准备状态
    }

    // 表示可跨网络传递的单个成员。
    internal struct RoomMemberWire
    {
        public int MemberId; // 成员编号
        public string DisplayName; // 显示昵称
        public bool IsHost; // 是否为房主
        public bool IsReady; // 是否就绪
    }

    // 传输房间阶段和成员集合。
    internal struct RoomSnapshotWire
    {
        public string RoomCode; // 房间码
        public RoomPhase Phase; // 房间阶段
        public int MaximumPlayers; // 房间人数上限
        public int LocalMemberId; // 本机成员编号
        public RoomMemberWire[] Members; // 房间成员
    }

    // 将房间处理结果与原请求关联。
    internal struct RoomResponseBroadcast : IBroadcast
    {
        public string RequestId; // 请求标识
        public bool Succeeded; // 是否执行成功
        public string ErrorCode; // 错误码
        public string ErrorMessage; // 错误说明
        public bool Retryable; // 是否允许重试
        public RoomSnapshotWire Snapshot; // 房间成员与阶段
    }

    // 主动同步房间最新状态。
    internal struct RoomSnapshotBroadcast : IBroadcast
    {
        public RoomSnapshotWire Snapshot; // 房间成员与阶段
    }

    // 报告同一房间的场景加载进度。
    internal struct RoomLoadProgressBroadcast : IBroadcast
    {
        public float Progress; // 当前进度
        public int LoadedMembers; // 已加载成员数
        public int TotalMembers; // 成员总数
        public string Message; // 消息内容
    }
}
