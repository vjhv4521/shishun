using System;
using System.Collections.Generic;
using Haven.Framework.Core;
using Haven.Framework.Services;

namespace Haven.Networking
{
    // 在内存中维护一个房间的成员顺序、身份与开局条件。
    internal sealed class RoomSession
    {
        // 保存成员昵称、房主资格、准备状态和加入顺序。
        private sealed class Member
        {
            public int Id; // 成员连接编号
            public string Name; // 玩家昵称
            public bool IsHost; // 是否为房主
            public bool IsReady; // 是否就绪
            public long JoinOrder; // 入房次序
        }

        private readonly List<Member> _members = new List<Member>(); // 房间成员
        private readonly int _minimumPlayers; // 开局最低人数
        private long _nextJoinOrder; // 下个入房序号

        // 初始化大厅阶段和人数上下限。
        // roomCode（房间码）、maximumPlayers（房间人数上限）、minimumPlayers（开局最低人数）。
        private RoomSession(string roomCode, int maximumPlayers, int minimumPlayers)
        {
            RoomCode = roomCode;
            MaximumPlayers = maximumPlayers;
            _minimumPlayers = minimumPlayers;
            Phase = RoomPhase.Lobby;
        }

        public string RoomCode { get; } // 房间码
        public int MaximumPlayers { get; } // 房间人数上限
        public RoomPhase Phase { get; private set; } // 房间阶段
        public int Count => _members.Count; // 当前成员数
        public bool IsEmpty => _members.Count == 0; // 是否为空

        // 规范化昵称，创建默认已准备的首位房主。
        // roomCode（房间码）、maximumPlayers（房间人数上限）、minimumPlayers（开局最低人数）。
        // creatorId（创建者编号）、displayName（显示昵称）。
        public static FrameworkResult<RoomSession> Create(string roomCode, int maximumPlayers, int minimumPlayers, int creatorId, string displayName)
        {
            if (!TryNormalizeName(displayName, out var normalized))
                return Failure<RoomSession>(RoomErrorCodes.InvalidName, "昵称必须包含 1–16 个非控制字符。");

            var room = new RoomSession(roomCode, Math.Max(2, maximumPlayers), Math.Max(2, minimumPlayers));
            room._members.Add(new Member
            {
                Id = creatorId,
                Name = normalized,
                IsHost = true,
                IsReady = true,
                JoinOrder = room._nextJoinOrder++
            });
            return FrameworkResult<RoomSession>.Success(room);
        }

        // 拒绝重复、超员和加载中加入，对局中补入的玩家直接就绪。
        // memberId（成员编号）、displayName（显示昵称）。
        public FrameworkResult<RoomSnapshot> Join(int memberId, string displayName)
        {
            if (Contains(memberId))
                return Failure<RoomSnapshot>(RoomErrorCodes.AlreadyJoined, "该连接已经在房间中。");
            // 集体切换场景时冻结成员集合，对局开始后才允许中途加入。
            if (Phase == RoomPhase.Loading)
                return Failure<RoomSnapshot>(RoomErrorCodes.InProgress, "房间正在加载场景，请稍后加入。");
            if (_members.Count >= MaximumPlayers)
                return Failure<RoomSnapshot>(RoomErrorCodes.Full, "房间已满。");
            if (!TryNormalizeName(displayName, out var normalized))
                return Failure<RoomSnapshot>(RoomErrorCodes.InvalidName, "昵称必须包含 1–16 个非控制字符。");
            // 昵称忽略大小写比较，避免两个近似名字出现在同一房间。
            if (_members.Exists(member => string.Equals(member.Name, normalized, StringComparison.OrdinalIgnoreCase)))
                return Failure<RoomSnapshot>(RoomErrorCodes.DuplicateName, "房间内已有相同昵称。");

            _members.Add(new Member
            {
                Id = memberId,
                Name = normalized,
                IsHost = false,
                IsReady = Phase == RoomPhase.InGame,
                JoinOrder = _nextJoinOrder++
            });
            return FrameworkResult<RoomSnapshot>.Success(SnapshotFor(memberId));
        }

        // 仅大厅成员可改准备状态，房主始终就绪。
        // memberId（成员编号）、ready（目标准备状态）。
        public FrameworkResult<RoomSnapshot> SetReady(int memberId, bool ready)
        {
            var member = Find(memberId); // 房间成员
            if (member == null)
                return Failure<RoomSnapshot>(RoomErrorCodes.NotFound, "你不在当前房间中。");
            if (Phase != RoomPhase.Lobby)
                return Failure<RoomSnapshot>(RoomErrorCodes.InProgress, "游戏加载或进行中，不能修改准备状态。");

            member.IsReady = member.IsHost || ready;
            return FrameworkResult<RoomSnapshot>.Success(SnapshotFor(memberId));
        }

        // 核对房主、人数和准备情况后才允许集体加载。
        // memberId 为成员编号。
        public FrameworkResult<RoomSnapshot> BeginLoading(int memberId)
        {
            var member = Find(memberId); // 房间成员
            if (member == null)
                return Failure<RoomSnapshot>(RoomErrorCodes.NotFound, "你不在当前房间中。");
            if (!member.IsHost)
                return Failure<RoomSnapshot>(RoomErrorCodes.NotHost, "只有房主可以开始游戏。");
            if (Phase != RoomPhase.Lobby)
                return Failure<RoomSnapshot>(RoomErrorCodes.InProgress, "房间已经开始加载或游戏。");
            if (_members.Count < _minimumPlayers)
                return Failure<RoomSnapshot>(RoomErrorCodes.MinimumPlayers, $"至少需要 {_minimumPlayers} 名玩家才能开始。");
            // 房主默认就绪，所有客机都必须明确准备。
            if (_members.Exists(value => !value.IsHost && !value.IsReady))
                return Failure<RoomSnapshot>(RoomErrorCodes.NotReady, "仍有玩家尚未准备。");

            Phase = RoomPhase.Loading;
            return FrameworkResult<RoomSnapshot>.Success(SnapshotFor(memberId));
        }

        // 将已完成加载的房间切换到对局阶段。
        public void CompleteLoading()
        {
            if (Phase == RoomPhase.Loading)
                Phase = RoomPhase.InGame;
        }

        // 加载中断时返回大厅并重置客机准备状态。
        public void RollbackLoading()
        {
            if (Phase != RoomPhase.Loading)
                return;
            Phase = RoomPhase.Lobby;
            // 回到大厅时保留房主就绪标记，客机重新准备。
            foreach (var member in _members)
                member.IsReady = member.IsHost;
        }

        // 删除成员，必要时按加入顺序移交房主权限。
        // memberId 为成员编号。
        public bool Remove(int memberId)
        {
            var member = Find(memberId); // 房间成员
            if (member == null)
                return false;

            var wasHost = member.IsHost; // 原先是否为房主
            _members.Remove(member);
            // 房主离开时按进入顺序选出继任者，空房间无需移交。
            if (wasHost && _members.Count > 0)
            {
                var nextHost = _members[0]; // 接任房主
                // 比较入房顺序，选择最早加入的剩余成员。
                foreach (var candidate in _members)
                {
                    if (candidate.JoinOrder < nextHost.JoinOrder)
                        nextHost = candidate;
                }
                nextHost.IsHost = true;
                nextHost.IsReady = true;
            }
            return true;
        }

        // 按连接标识确认房间成员资格。
        // memberId 为成员编号。
        public bool Contains(int memberId)
        {
            return Find(memberId) != null;
        }

        // 提取成员编号供网络层定位连接。
        public int[] MemberIds()
        {
            var result = new int[_members.Count];
            // 按成员顺序导出连接编号。
            for (var index = 0; index < _members.Count; index++)
                result[index] = _members[index].Id;
            return result;
        }

        // 以指定成员为本机视角生成房间状态。
        // localMemberId 为本机成员编号。
        public RoomSnapshot SnapshotFor(int localMemberId)
        {
            var members = new RoomMemberSnapshot[_members.Count]; // 房间成员
            // 把内部记录复制为可发送的成员快照。
            for (var index = 0; index < _members.Count; index++)
            {
                var member = _members[index]; // 房间成员
                members[index] = new RoomMemberSnapshot
                {
                    MemberId = member.Id,
                    DisplayName = member.Name,
                    IsHost = member.IsHost,
                    IsReady = member.IsReady
                };
            }

            return new RoomSnapshot
            {
                RoomCode = RoomCode,
                Phase = Phase,
                MaximumPlayers = MaximumPlayers,
                LocalMemberId = localMemberId,
                Members = members
            };
        }

        // 按编号查找内部成员记录。
        // memberId 为成员编号。
        private Member Find(int memberId)
        {
            return _members.Find(member => member.Id == memberId);
        }

        // 去除昵称首尾空白并检查长度和控制字符。
        // value（原始昵称）、normalized（规范化结果）。
        private static bool TryNormalizeName(string value, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrWhiteSpace(value))
                return false;

            var buffer = new char[Math.Min(16, value.Length)]; // 缓冲区
            var length = 0; // 有效长度
            // 逐字符过滤控制字符并检查昵称长度。
            foreach (var character in value.Trim())
            {
                // 拒绝不可见控制字符，保证成员名单可正常显示。
                if (char.IsControl(character))
                    continue;
                if (length == buffer.Length)
                    break;
                buffer[length++] = character;
            }
            normalized = new string(buffer, 0, length).Trim();
            return normalized.Length > 0;
        }

        // 统一返回房间规则拒绝的原因。
        // code（结果代码）、message（消息内容）。
        private static FrameworkResult<T> Failure<T>(string code, string message)
        {
            return FrameworkResult<T>.Failure(new FrameworkError(code, message, "Room", false));
        }
    }
}
