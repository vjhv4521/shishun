using Haven.Framework.Services;
using Haven.Networking;
using NUnit.Framework;

namespace Haven.Framework.Tests
{
    // 验证连接阶段和接纳条件。
    public sealed class NetworkStateMachineTests
    {
        // 正常连接最终可以断开。
        [Test]
        public void TryTransition_ConnectionLifecycle_ReachesDisconnected()
        {
            var machine = new NetworkStateMachine(); // 状态机

            Assert.AreEqual(NetworkState.Idle, machine.State);
            Assert.IsTrue(machine.TryTransition(NetworkState.Starting));
            Assert.IsTrue(machine.TryTransition(NetworkState.Connecting));
            Assert.IsTrue(machine.TryTransition(NetworkState.Connected));
            Assert.IsTrue(machine.TryTransition(NetworkState.Disconnected));
            Assert.AreEqual(NetworkState.Disconnected, machine.State);
        }

        // 禁止跨越必需阶段。
        [Test]
        public void TryTransition_InvalidJump_IsRejected()
        {
            var machine = new NetworkStateMachine(); // 状态机

            Assert.IsFalse(machine.TryTransition(NetworkState.Connected));
            Assert.AreEqual(NetworkState.Idle, machine.State);
        }

        // 失败后能重新尝试。
        [Test]
        public void TryTransition_Failure_AllowsRetry()
        {
            var machine = new NetworkStateMachine(); // 状态机

            Assert.IsTrue(machine.TryTransition(NetworkState.Starting));
            Assert.IsTrue(machine.TryTransition(NetworkState.Failed));
            Assert.IsTrue(machine.TryTransition(NetworkState.Starting));
        }

        // 按局域网保留范围识别地址。
        // a（IPv4 地址的第一段）、b（IPv4 地址的第二段）、c（IPv4 地址的第三段）、d（IPv4 地址的第四段）。
        // expected（预期值）。
        [TestCase(10, 0, 0, 1, true)]
        [TestCase(172, 16, 0, 1, true)]
        [TestCase(172, 31, 255, 254, true)]
        [TestCase(192, 168, 1, 1, true)]
        [TestCase(172, 32, 0, 1, false)]
        [TestCase(8, 8, 8, 8, false)]
        public void IsPrivateIPv4_RecognizesLanRanges(int a, int b, int c, int d, bool expected)
        {
            Assert.AreEqual(expected, LanAddressResolver.IsPrivateIPv4(new[] { (byte)a, (byte)b, (byte)c, (byte)d }));
        }

        // 协议不一致时拒绝加入。
        [Test]
        public void RoomAdmissionRules_ProtocolMismatch_IsRejected()
        {
            var decision = RoomAdmissionRules.Evaluate(2, 1, 1, 4); // 接纳决定

            Assert.IsFalse(decision.Accepted);
            Assert.AreEqual("NETWORK_PROTOCOL_MISMATCH", decision.ErrorCode);
        }

        // 人数达到上限时拒绝加入。
        [Test]
        public void RoomAdmissionRules_FullRoom_IsRejected()
        {
            var decision = RoomAdmissionRules.Evaluate(1, 1, 5, 4); // 接纳决定

            Assert.IsFalse(decision.Accepted);
            Assert.AreEqual("NETWORK_SERVER_FULL", decision.ErrorCode);
        }

        // 兼容且有空位时允许进入。
        [Test]
        public void RoomAdmissionRules_CompatibleRoom_IsAccepted()
        {
            var decision = RoomAdmissionRules.Evaluate(1, 1, 4, 4); // 接纳决定

            Assert.IsTrue(decision.Accepted);
            Assert.IsEmpty(decision.ErrorCode);
        }
    }
}
