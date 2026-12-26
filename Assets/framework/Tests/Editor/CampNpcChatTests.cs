using System;
using System.Collections;
using Haven.Framework.CampQuests;
using Haven.Framework.Core;
using Haven.Hotfix.CampQuests;
using NUnit.Framework;

namespace Haven.Framework.Tests
{
    // 验证对话与任务状态互不干扰。
    public sealed class CampNpcChatTests
    {
        private Quests _quests; // 委托服务
        private Generator _generator; // 生成器
        private CampNpcChatService _service; // 服务实例

        // 建立可控的世界和生成器。
        [SetUp]
        public void Setup()
        {
            _quests = new Quests();
            _generator = new Generator();
            _service = new CampNpcChatService(_quests, _generator);
        }

        // 回收本例的服务实例。
        [TearDown] public void Teardown() { _service.Dispose(); }

        // 离线回复可读世界状态但不能执行任务。
        [Test]
        public void OfflineChatUsesWorldStateWithoutTouchingQuestActions()
        {
            var response = Send("今晚怎么办？");
            Assert.That(response.Succeeded, Is.True);
            Assert.That(response.Value.source, Is.EqualTo("local-fallback"));
            Assert.That(response.Value.reply, Does.Contain("篝火"));
            Assert.That(_generator.Last.context.day, Is.EqualTo(2));
            Assert.That(_generator.Last.context.hasFirepit, Is.False);
            Assert.That(_generator.Last.history, Is.Empty);
            Assert.That(_quests.Actions, Is.Zero);
            Assert.That(_service.GetHistory().Length, Is.EqualTo(2));
        }

        // 只发送最近六轮对话。
        [Test]
        public void ValidAnswerAndOnlySixRecentTurnsAreSent()
        {
            _generator.Mode = "valid";
            // 累积多轮历史以覆盖截断边界。
            for (var index = 0; index < 5; index++) Assert.That(Send("第 " + index + " 次").Succeeded, Is.True);
            Assert.That(_generator.Last.history.Length, Is.EqualTo(6));
            Assert.That(_generator.Last.history[0].role, Is.EqualTo("player"));
            Assert.That(_service.GetHistory().Length, Is.EqualTo(10));
            Assert.That(_service.GetHistory()[9].text, Is.EqualTo("先在营地备些石料。"));
        }

        // 非法回复改用本地文案。
        // mode 为工作模式。
        [TestCase("wrong-request")]
        [TestCase("markup")]
        [TestCase("empty")]
        public void InvalidGatewayAnswerUsesLocalFallback(string mode)
        {
            _generator.Mode = mode;
            Assert.That(Send("营地有什么需要？").Value.source, Is.EqualTo("local-fallback"));
        }

        // 切档后忽略旧回复并清空历史。
        [Test]
        public void ChangingSaveDiscardsLateResultAndConversation()
        {
            _generator.BeforeComplete = () => _quests.View.World.sessionId = "new-save";
            var response = Send("还有什么要做？");
            Assert.That(response.Succeeded, Is.False);
            Assert.That(response.Error.Code, Is.EqualTo("CAMP_CHAT_STALE"));
            Assert.That(_service.GetHistory(), Is.Empty);
        }

        // 检查距离和输入长度限制。
        [Test]
        public void DistanceAndInputLimitsAreEnforced()
        {
            Assert.That(Send(" ").Error.Code, Is.EqualTo("CAMP_CHAT_INPUT"));
            Assert.That(Send(new string('x', 121)).Error.Code, Is.EqualTo("CAMP_CHAT_INPUT"));
            _quests.View.World.distance = 4;
            Assert.That(Send("你好").Error.Code, Is.EqualTo("CAMP_CHAT_NOT_READY"));
            Assert.That(_generator.Calls, Is.Zero);
        }

        // 收集异步对话结果供断言。
        // message 为消息内容。
        private FrameworkResult<CampNpcChatResponse> Send(string message)
        {
            FrameworkResult<CampNpcChatResponse> result = default;
            var routine = SafeCoroutine.Run(_service.Send(message, value => result = value), exception => throw exception); // 协程过程
            // 同步推进模拟协程直至回调完成。
            while (routine.MoveNext()) { }
            return result;
        }

        // 记录对话期间发起的委托操作。
        private sealed class Quests : ICampQuestService
        {
            public int Actions; // 触发的操作
            // 模拟委托状态。
            public CampQuestView View = new CampQuestView
            {
                World = new CampQuestWorldState { sessionId = "save-1", day = 2, hour = 18, alive = true, distance = 1 }
            };
            // 提供可控的任务视图。
            public CampQuestView GetView() => View;
            // 跟踪提议请求。
            // preference（玩家偏好）、message（消息内容）、completed（接收处理结果的回调）。
            public IEnumerator Propose(string preference, string message, Action<FrameworkResult> completed)
            { Actions++; yield break; }
            // 跟踪接取请求。
            public FrameworkResult Accept() { Actions++; return FrameworkResult.Success(); }
            // 跟踪交付请求。
            public FrameworkResult Deliver() { Actions++; return FrameworkResult.Success(); }
            // 跟踪放弃请求。
            public FrameworkResult Abandon() { Actions++; return FrameworkResult.Success(); }
            // 结束模拟委托服务。
            public void Dispose() { }
        }

        // 控制答复时机和内容的生成替身。
        private sealed class Generator : ICampNpcChatGenerator
        {
            public int Calls; // 调用次数
            public string Mode; // 工作模式
            public CampNpcChatRequest Last; // 上次请求
            public Action BeforeComplete; // 完成前钩子
            // 按预设内容回应请求。
            // request（请求数据）、completed（接收处理结果的回调）。
            public IEnumerator Generate(CampNpcChatRequest request, Action<FrameworkResult<CampNpcChatResponse>> completed)
            {
                Calls++;
                Last = request;
                yield return null;
                BeforeComplete?.Invoke();
                if (Mode == null)
                    completed(FrameworkResult<CampNpcChatResponse>.Failure(new FrameworkError("OFFLINE", "offline", "test")));
                else completed(FrameworkResult<CampNpcChatResponse>.Success(new CampNpcChatResponse
                {
                    requestId = Mode == "wrong-request" ? "wrong" : request.requestId,
                    reply = Mode == "empty" ? "" : Mode == "markup" ? "<b>你好</b>" : "先在营地备些石料。",
                    source = "deepseek"
                }));
            }
            // 处理对话取消。
            public void Cancel() { }
            // 结束模拟生成器。
            public void Dispose() { }
        }
    }
}
