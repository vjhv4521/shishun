using Haven.Framework.Services;
using Haven.Networking;
using NUnit.Framework;

namespace Haven.Framework.Tests
{
    // 验证成员变更对房主、准备状态及对局阶段的影响。
    public sealed class RoomSessionTests
    {
        // 创建者默认就绪并拥有房主权限。
        [Test]
        public void Create_MakesCreatorReadyHost()
        {
            var room = CreateRoom();
            var member = room.SnapshotFor(10).Members[0]; // 房间成员

            Assert.AreEqual(RoomPhase.Lobby, room.Phase);
            Assert.AreEqual(10, member.MemberId);
            Assert.IsTrue(member.IsHost);
            Assert.IsTrue(member.IsReady);
        }

        // 拒绝同名成员及第五名玩家。
        [Test]
        public void Join_RejectsDuplicateNameAndFifthMember()
        {
            var room = CreateRoom(4);
            Assert.IsTrue(room.Join(20, "Guest").Succeeded);
            Assert.IsTrue(room.Join(30, "Third").Succeeded);
            Assert.IsTrue(room.Join(40, "Fourth").Succeeded);

            var duplicateRoom = CreateRoom(); // 重复房间
            Assert.IsTrue(duplicateRoom.Join(20, "Guest").Succeeded);
            Assert.AreEqual(RoomErrorCodes.DuplicateName, duplicateRoom.Join(30, "guest").Error.Code);
            Assert.AreEqual(RoomErrorCodes.Full, room.Join(50, "Fifth").Error.Code);
        }

        // 拒绝不符合规则的昵称。
        [Test]
        public void Join_RejectsInvalidName()
        {
            var room = CreateRoom();
            var result = room.Join(20, "\u0001\u0002");

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(RoomErrorCodes.InvalidName, result.Error.Code);
        }

        // 客机可以准备也可以取消。
        [Test]
        public void Guest_CanReadyAndCancelReady()
        {
            var room = CreateRoom();
            room.Join(20, "Guest");

            Assert.IsTrue(room.SetReady(20, true).Value.Members[1].IsReady);
            Assert.IsFalse(room.SetReady(20, false).Value.Members[1].IsReady);
        }

        // 核对身份、最低人数和全员准备限制。
        [Test]
        public void Start_RejectsNonHostMinimumPlayersAndUnreadyGuest()
        {
            var room = CreateRoom();
            Assert.AreEqual(RoomErrorCodes.MinimumPlayers, room.BeginLoading(10).Error.Code);

            room.Join(20, "Guest");
            Assert.AreEqual(RoomErrorCodes.NotHost, room.BeginLoading(20).Error.Code);
            Assert.AreEqual(RoomErrorCodes.NotReady, room.BeginLoading(10).Error.Code);
        }

        // 客机全部准备后允许开局。
        [Test]
        public void Start_SucceedsWhenEveryGuestIsReady()
        {
            var room = CreateRoom();
            room.Join(20, "Guest");
            room.SetReady(20, true);

            var result = room.BeginLoading(10);

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(RoomPhase.Loading, room.Phase);
            room.CompleteLoading();
            Assert.AreEqual(RoomPhase.InGame, room.Phase);
        }

        // 房主离开时按入房顺序移交权限。
        [Test]
        public void HostLeave_TransfersHostByJoinOrder()
        {
            var room = CreateRoom();
            room.Join(20, "First");
            room.Join(30, "Second");

            room.Remove(10);
            var snapshot = room.SnapshotFor(20);

            Assert.IsTrue(snapshot.Members[0].IsHost);
            Assert.AreEqual(20, snapshot.Members[0].MemberId);
            Assert.IsTrue(snapshot.Members[0].IsReady);
        }

        // 加载回退后客机需重新准备。
        [Test]
        public void LoadingDisconnectRollback_ReturnsLobbyAndClearsGuestReady()
        {
            var room = CreateRoom();
            room.Join(20, "Guest");
            room.Join(30, "Disconnecting");
            room.SetReady(20, true);
            room.SetReady(30, true);
            room.BeginLoading(10);

            room.Remove(30);
            room.RollbackLoading();
            var snapshot = room.SnapshotFor(10);

            Assert.AreEqual(RoomPhase.Lobby, snapshot.Phase);
            Assert.IsFalse(snapshot.Members[1].IsReady);
        }

        // 对局中最后一人也能离开。
        [Test]
        public void InGameDisconnect_CanLeaveRoomEmpty()
        {
            var room = CreateRoom();
            room.Join(20, "Guest");
            room.SetReady(20, true);
            room.BeginLoading(10);
            room.CompleteLoading();

            room.Remove(20);
            Assert.AreEqual(RoomPhase.InGame, room.Phase);
            room.Remove(10);
            Assert.IsTrue(room.IsEmpty);
        }

        // 游戏中加入的成员直接就绪。
        [Test]
        public void Join_InGameAllowsLatePlayerAndMarksReady()
        {
            var room = CreateRoom();
            room.Join(20, "Guest");
            room.SetReady(20, true);
            room.BeginLoading(10);
            room.CompleteLoading();

            var result = room.Join(30, "LatePlayer");

            Assert.IsTrue(result.Succeeded, result.Error?.ToString());
            Assert.AreEqual(RoomPhase.InGame, result.Value.Phase);
            Assert.IsTrue(result.Value.Members[2].IsReady);
        }

        // 加载期间禁止插入新成员。
        [Test]
        public void Join_LoadingStillRejectsPlayer()
        {
            var room = CreateRoom();
            room.Join(20, "Guest");
            room.SetReady(20, true);
            room.BeginLoading(10);

            var result = room.Join(30, "TooEarly");

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(RoomErrorCodes.InProgress, result.Error.Code);
        }

        // 建立带初始房主的测试房间。
        // maximumPlayers 为房间人数上限。
        private static RoomSession CreateRoom(int maximumPlayers = 4)
        {
            var result = RoomSession.Create("123456", maximumPlayers, 2, 10, "Host");
            Assert.IsTrue(result.Succeeded, result.Error?.ToString());
            return result.Value;
        }
    }
}
