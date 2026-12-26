using Haven.Framework.Services;
using Haven.Networking;
using NUnit.Framework;

namespace Haven.Framework.Tests
{
    // 检查网关建议能否进入游戏规则。
    public sealed class QuestResponseValidatorTests
    {
        // 接受允许的收集任务。
        [Test]
        public void Validate_AcceptsAllowedCollectQuest()
        {
            // 构造规则允许的任务，核对验证结果。
            var result = QuestResponseValidator.Validate(new AiQuestResponse
            {
                RequestId = "request-1",
                Dialogue = "请收集木材。",
                QuestType = "Collect",
                TargetId = "Wood",
                Count = 3,
                RewardId = "Food",
                Source = AiQuestSource.DeepSeek
            });

            Assert.IsTrue(result.Succeeded, result.Error?.ToString());
            Assert.AreEqual("Wood", result.Value.TargetId);
        }

        // 拒绝服务端目录之外的生成值。
        [Test]
        public void Validate_RejectsGeneratedValuesOutsideServerAllowList()
        {
            // 从正常请求中替换受限制字段，观察非法值是否会被拒绝。
            var result = QuestResponseValidator.Validate(new AiQuestResponse
            {
                RequestId = "request-2",
                Dialogue = "请收集金币。",
                QuestType = "Collect",
                TargetId = "Gold",
                Count = 3,
                RewardId = "Food"
            });

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual("AI_INVALID_TARGET", result.Error.Code);
        }

        // 本地回退始终满足相同规则。
        [Test]
        public void CreateFallback_AlwaysProducesValidDeterministicQuest()
        {
            var fallback = QuestResponseValidator.CreateFallback("fallback-1"); // 备用来源
            var result = QuestResponseValidator.Validate(fallback);

            Assert.IsTrue(result.Succeeded, result.Error?.ToString());
            Assert.AreEqual(AiQuestSource.LocalFallback, fallback.Source);
            Assert.AreEqual("fallback-1", fallback.RequestId);
        }
    }
}
