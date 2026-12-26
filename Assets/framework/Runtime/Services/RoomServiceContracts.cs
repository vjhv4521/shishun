using System;
using System.Collections;
using Haven.Framework.Core;

namespace Haven.Framework.Services
{
    // 标识大厅、加载及对局阶段。
    public enum RoomPhase
    {
        None, // 未选择
        Lobby, // 大厅
        Loading, // 加载中
        InGame // 对局进行中
    }

    // 记录成员的身份和准备状态。
    [Serializable]
    public struct RoomMemberSnapshot
    {
        public int MemberId; // 成员编号
        public string DisplayName; // 显示昵称
        public bool IsHost; // 是否为房主
        public bool IsReady; // 是否就绪
    }

    // 从当前连接的视角描述整个房间。
    [Serializable]
    public struct RoomSnapshot
    {
        public string RoomCode; // 房间码
        public RoomPhase Phase; // 房间阶段
        public int MaximumPlayers; // 房间人数上限
        public int LocalMemberId; // 本机成员编号
        public RoomMemberSnapshot[] Members; // 房间成员

        public bool HasRoom => Phase != RoomPhase.None && !string.IsNullOrEmpty(RoomCode); // 是否已有房间
        public int MemberCount => Members?.Length ?? 0; // 成员人数

        // 空状态。
        public static RoomSnapshot Empty => new RoomSnapshot
        {
            RoomCode = string.Empty,
            Phase = RoomPhase.None,
            MaximumPlayers = 0,
            LocalMemberId = -1,
            Members = Array.Empty<RoomMemberSnapshot>()
        };
    }

    // 通知房间视图需要重新绘制。
    public readonly struct RoomSnapshotChanged
    {
        // 携带最新的成员及阶段信息。
        // snapshot 为房间成员与阶段。
        public RoomSnapshotChanged(RoomSnapshot snapshot)
        {
            Snapshot = snapshot;
        }

        public RoomSnapshot Snapshot { get; } // 房间成员与阶段
    }

    // 通知客户端场景加载进度。
    public readonly struct RoomGameLoadProgressChanged
    {
        // 保存当前加载状态。
        // progress（当前进度）、loadedMembers（已加载成员数）、totalMembers（成员总数）、message（消息内容）。
        public RoomGameLoadProgressChanged(float progress, int loadedMembers, int totalMembers, string message = null)
        {
            Progress = Math.Max(0f, Math.Min(1f, progress));
            LoadedMembers = Math.Max(0, loadedMembers);
            TotalMembers = Math.Max(0, totalMembers);
            Message = message ?? string.Empty;
        }

        public float Progress { get; } // 当前进度
        public int LoadedMembers { get; } // 已加载成员数
        public int TotalMembers { get; } // 成员总数
        public string Message { get; } // 消息内容
    }

    // 提供稳定的房间操作错误标识。
    public static class RoomErrorCodes
    {
        public const string NotFound = "ROOM_NOT_FOUND"; // 目标不存在
        public const string Full = "ROOM_FULL"; // 人数已满
        public const string InProgress = "ROOM_IN_PROGRESS"; // 流程已开始
        public const string NotHost = "ROOM_NOT_HOST"; // 需要房主权限
        public const string MinimumPlayers = "ROOM_MIN_PLAYERS"; // 开局最低人数
        public const string NotReady = "ROOM_NOT_READY"; // 成员尚未就绪
        public const string InvalidName = "ROOM_INVALID_NAME"; // 昵称不符合要求
        public const string RequestTimeout = "ROOM_REQUEST_TIMEOUT"; // 请求超时
        public const string NotConnected = "ROOM_NOT_CONNECTED"; // 尚未连接
        public const string AlreadyJoined = "ROOM_ALREADY_JOINED"; // 已在房间中
        public const string DuplicateName = "ROOM_DUPLICATE_NAME"; // 昵称重复
        public const string ProtocolMismatch = "ROOM_PROTOCOL_MISMATCH"; // 协议不一致
        public const string LoadFailed = "ROOM_LOAD_FAILED"; // 加载失败
    }

    // 面向大厅的房间操作契约。
    public interface IRoomService
    {
        RoomSnapshot Current { get; } // 当前房间快照
        // 以指定昵称创建房间。
        // displayName（显示昵称）、completed（接收处理结果的回调）。
        IEnumerator CreateRoom(string displayName, Action<FrameworkResult<RoomSnapshot>> completed);
        // 按房间码申请加入。
        // roomCode（房间码）、displayName（显示昵称）、completed（接收处理结果的回调）。
        IEnumerator JoinRoom(string roomCode, string displayName, Action<FrameworkResult<RoomSnapshot>> completed);
        // 更新本人的准备状态。
        // ready（目标准备状态）、completed（接收处理结果的回调）。
        IEnumerator SetReady(bool ready, Action<FrameworkResult<RoomSnapshot>> completed);
        // 申请从大厅进入游戏。
        // completed 为接收处理结果的回调。
        IEnumerator StartGame(Action<FrameworkResult<RoomSnapshot>> completed);
        // 离开当前房间。
        // completed 为接收处理结果的回调。
        IEnumerator LeaveRoom(Action<FrameworkResult<RoomSnapshot>> completed);
    }
}
