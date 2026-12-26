using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Haven.Framework.CampQuests;
using Haven.Framework.Core;
using Haven.Hotfix.CampQuests;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Haven.Framework.Tests
{
    // 检查委托规则、结算一致性和存档恢复。
    public sealed class CampQuestTests
    {
        private CampQuestCatalog _catalog; // 委托目录
        private World _world; // 世界状态
        private Generator _generator; // 生成器
        private CampQuestService _service; // 委托服务

        // 准备测试目录、世界和服务。
        [SetUp]
        public void Setup()
        {
            _catalog = JsonUtility.FromJson<CampQuestCatalog>(File.ReadAllText("Assets/Hotfix/Content/CampQuestCatalog.json"));
            _world = new World();
            _generator = new Generator();
            _service = new CampQuestService(_catalog, _world, _generator, new EventBus());
        }

        // 释放本轮使用的服务。
        [TearDown] public void Teardown() { _service.Dispose(); }

        // 夜晚和建筑状态应改变候选范围。
        [Test]
        public void NightAndBuildingsChangeEligibleCandidates()
        {
            var state = _world.State;
            Assert.That(Candidates().Any(q => q.condition == "no_fire"), Is.True);
            Assert.That(Candidates().Any(q => q.condition == "night_fire"), Is.False);
            state.hasFirepit = true; state.hour = 18; state.wallCount = 2;
            Assert.That(Candidates().Any(q => q.condition == "no_fire"), Is.False);
            Assert.That(Candidates().Any(q => q.condition == "few_walls"), Is.False);
            Assert.That(Candidates().First().condition, Is.EqualTo("night_fire"));
            state.hour = 10;
            Assert.That(Candidates().Any(q => q.condition == "night_fire"), Is.False);
        }

        // 生成前先过滤偏好和已完成项。
        [Test]
        public void PreferenceAndCompletionFilterBeforeCallingModel()
        {
            Assert.That(Candidates("easy").Any(q => q.large), Is.False);
            Assert.That(Candidates("more").First().large, Is.True);
            Assert.That(CampQuestRules.Candidates(_catalog, _world.State, new[] { "wood", "rock" }, "urgent"), Is.Empty);
        }

        // 拒绝无效或重复的目录标识。
        [Test]
        public void InvalidAndDuplicateCatalogIdsAreRejected()
        {
            _catalog.quests[1].id = _catalog.quests[0].id;
            Assert.Throws<ArgumentException>(() => CampQuestRules.ValidateCatalog(_catalog));
            _catalog.quests[1].id = "restored";
            _catalog.quests[0].itemId = "gold";
            Assert.Throws<ArgumentException>(() => CampQuestRules.ValidateCatalog(_catalog));
        }

        // 模型不可用时回退，重复打开复用原建议。
        [Test]
        public void UnavailableModelFallsBackAndOpeningReusesProposal()
        {
            Propose();
            Assert.That(_service.GetView().Offer.source, Is.EqualTo("local-fallback"));
            Propose();
            Assert.That(_generator.Calls, Is.EqualTo(1));
        }

        // 非法输出不能绕过本地规则。
        // mode 为工作模式。
        [TestCase("forged")]
        [TestCase("wrong-request")]
        [TestCase("empty")]
        public void InvalidModelOutputFallsBack(string mode)
        {
            _generator.Mode = mode;
            Propose();
            Assert.That(_service.GetView().Offer.source, Is.EqualTo("local-fallback"));
        }

        // 接受落在候选列表中的生成结果。
        [Test]
        public void ValidGeneratedCandidateIsUsed()
        {
            _generator.Mode = "valid";
            Propose();
            Assert.That(_service.GetView().Offer.source, Is.EqualTo("deepseek"));
        }

        // 缺料或距离过远时拒绝交付。
        [Test]
        public void InsufficientMaterialsAndDistanceRejectDelivery()
        {
            Propose(); Assert.That(_service.Accept().Succeeded, Is.True);
            Assert.That(_service.Deliver().Error.Code, Is.EqualTo("CAMP_MATERIALS"));
            _world.State.rock = 8; _world.State.wood = 8; _world.State.distance = 4;
            Assert.That(_service.Deliver().Error.Code, Is.EqualTo("CAMP_DISTANCE"));
        }

        // 写盘失败保留活动任务，重试只奖励一次。
        [Test]
        public void SaveFailureKeepsActiveQuestAndRetryPaysOnlyOnce()
        {
            Propose(); _service.Accept();
            _world.State.rock = 8; _world.State.wood = 8;
            _world.FailCommit = true;
            Assert.That(_service.Deliver().Succeeded, Is.False);
            Assert.That(_service.GetView().Active, Is.Not.Null);
            Assert.That(_world.State.bread, Is.Zero);
            _world.FailCommit = false;
            Assert.That(_service.Deliver().Succeeded, Is.True);
            Assert.That(_service.Deliver().Succeeded, Is.False);
            Assert.That(_world.State.bread, Is.EqualTo(1));
        }

        // 重建服务后仍保留当日完成记录。
        [Test]
        public void CompletionSurvivesRecreationAndBlocksSameMaterial()
        {
            Propose(); _service.Accept(); _world.State.rock = 8; _world.State.wood = 8;
            var item = _service.GetView().Active.definition.itemId;
            _service.Deliver();
            _service.Dispose();
            _service = new CampQuestService(_catalog, _world, _generator, new EventBus());
            Assert.That(_service.GetView().CompletedToday, Is.EqualTo(1));
            Propose();
            Assert.That(_service.GetView().Offer.definition.itemId, Is.Not.EqualTo(item));
        }

        // 同场景的共享进度变化也能被重新读入。
        [Test]
        public void SharedRoomSaveChangeIsReloadedWithoutChangingScene()
        {
            Propose();
            Assert.That(_service.GetView().Offer, Is.Not.Null);
            _world.Json = JsonUtility.ToJson(new CampQuestSave { completionDay = _world.State.day });
            Assert.That(_service.GetView().Offer, Is.Null);
        }

        // 跨日保留已接取任务并丢弃未确认建议。
        [Test]
        public void ActiveQuestSurvivesMidnightButUnacceptedOfferExpires()
        {
            Propose(); _world.State.day++;
            Assert.That(_service.GetView().Offer, Is.Null);
            Propose(); _service.Accept(); var id = _service.GetView().Active.questId;
            _world.State.day++;
            Assert.That(_service.GetView().Active.questId, Is.EqualTo(id));
        }

        // 放弃不扣料且允许重新申请。
        [Test]
        public void AbandonDoesNotConsumeAndAllowsNewProposal()
        {
            Propose(); _service.Accept(); _world.State.wood = 5;
            Assert.That(_service.Abandon().Succeeded, Is.True);
            Assert.That(_world.State.wood, Is.EqualTo(5));
            Propose(); Assert.That(_generator.Calls, Is.EqualTo(2));
        }

        // 存档损坏时阻止继续结算。
        [Test]
        public void CorruptSaveFailsClosed()
        {
            _world.Json = "{\"version\":999}";
            LogAssert.Expect(LogType.Error, new Regex("CAMP_SAVE_INVALID"));
            Assert.That(_service.GetView().Error, Is.Not.Empty);
            Assert.That(_service.Accept().Succeeded, Is.False);
            Assert.That(_world.Json, Does.Contain("999"));
        }

        // 切档或死亡后忽略迟到的建议。
        [Test]
        public void LateResultAfterSaveSwitchOrDeathIsIgnored()
        {
            _generator.BeforeComplete = () => _world.State.sessionId = "another-save";
            Assert.That(Propose().Succeeded, Is.False);
            Assert.That(_service.GetView().Offer, Is.Null);
            _generator.BeforeComplete = () => _world.State.alive = false;
            Assert.That(Propose().Succeeded, Is.False);
            Assert.That(_service.GetView().Offer, Is.Null);
        }

        // 取得用于比较的候选列表。
        // preference 为玩家偏好。
        private CampQuestDefinition[] Candidates(string preference = "urgent") => CampQuestRules.Candidates(_catalog, _world.State, Array.Empty<string>(), preference);
        // 触发建议生成并收集结果。
        private FrameworkResult Propose()
        {
            FrameworkResult result = default;
            var routine = SafeCoroutine.Run(_service.Propose("easy", "", value => result = value), exception => throw exception); // 协程过程
            // 推进委托模拟直至生成过程结束。
            while (routine.MoveNext()) { }
            return result;
        }

        // 模拟世界状态、存档和提交失败。
        private sealed class World : ICampQuestWorldBridge
        {
            // 当前状态。
            public CampQuestWorldState State = new CampQuestWorldState { sessionId = "test", day = 1, hour = 8, alive = true, distance = 1 };
            public string Json; // 序列化文本
            public bool FailCommit; // 是否模拟提交失败
            public bool IsReady => true; // 是否就绪
            // 返回本例设置的环境。
            public CampQuestWorldState Capture() => JsonUtility.FromJson<CampQuestWorldState>(JsonUtility.ToJson(State));
            // 读取模拟进度。
            public string ReadSave() => Json;
            // 模拟物资交换和落盘结果。
            // sessionId（会话标识）、saveJson（委托存档文本）、exchange（物资交换）。
            public FrameworkResult Commit(string sessionId, string saveJson, CampQuestDefinition exchange = null)
            {
                // 模拟写入失败时在扣料前返回，便于检查服务是否错误推进了任务。
                if (FailCommit) return FrameworkResult.Failure(new FrameworkError("SAVE", "test failure", "test"));
                if (exchange != null)
                {
                    if (exchange.itemId == "wood") State.wood -= exchange.quantity;
                    else State.rock -= exchange.quantity;
                    State.bread += exchange.rewardQuantity;
                }
                Json = saveJson;
                return FrameworkResult.Success();
            }
        }

        // 控制生成器答复时机和内容。
        private sealed class Generator : ICampQuestGenerator
        {
            public int Calls; // 调用次数
            public string Mode; // 工作模式
            public Action BeforeComplete; // 完成前钩子
            // 提供本例指定的建议。
            // request（请求数据）、completed（接收处理结果的回调）。
            public IEnumerator Generate(CampQuestRequest request, Action<FrameworkResult<CampQuestProposal>> completed)
            {
                Calls++;
                yield return null;
                BeforeComplete?.Invoke();
                if (Mode != null)
                    completed(FrameworkResult<CampQuestProposal>.Success(new CampQuestProposal
                    {
                        requestId = Mode == "wrong-request" ? "wrong" : request.requestId,
                        candidateId = Mode == "forged" ? "gold" : request.candidates[0].id,
                        dialogue = Mode == "empty" ? "" : "请为营地准备些物资。", source = "deepseek"
                    }));
                else completed(FrameworkResult<CampQuestProposal>.Failure(new FrameworkError("UNAVAILABLE", "offline", "test")));
            }
            // 处理在途请求取消。
            public void Cancel() { }
            // 释放模拟依赖。
            public void Dispose() { }
        }
    }
}
