using Haven.Gateway.Contracts;
using Haven.Gateway.Services;
using Xunit;

namespace Haven.Gateway.Tests;

// 检查任务请求与生成值的允许范围。
public sealed class QuestPolicyTests
{
    // 建立合法任务请求作为对照。
    private static QuestGenerateRequest ValidRequest() => new(
        "request-1",
        "camp_guide",
        "营地需要什么？",
        new QuestContext(1, ["Wood", "Stone"], ["Food"]));

    // 接受符合规则的任务。
    [Fact]
    public void ValidQuest_PassesPolicy()
    {
        var quest = new DeepSeekQuestPayload("请收集木材。", "Collect", "Wood", 3, "Food");

        Assert.Null(QuestPolicy.ValidateRequest(ValidRequest()));
        Assert.Null(QuestPolicy.ValidateGenerated(quest, ValidRequest()));
    }

    // 拒绝超出策略的生成内容。
    // type（数据类型）、target（操作目标）、count（数量）、reward（奖励物品）。
    [Theory]
    [InlineData("Destroy", "Wood", 3, "Food")]
    [InlineData("Collect", "Gold", 3, "Food")]
    [InlineData("Collect", "Wood", 0, "Food")]
    [InlineData("Collect", "Wood", 3, "Gem")]
    public void OutOfPolicyQuest_IsRejected(string type, string target, int count, string reward)
    {
        var quest = new DeepSeekQuestPayload("测试", type, target, count, reward);

        Assert.NotNull(QuestPolicy.ValidateGenerated(quest, ValidRequest()));
    }

    // 空白玩家消息不能进入生成流程。
    [Fact]
    public void EmptyPlayerMessage_IsRejected()
    {
        var request = ValidRequest() with { PlayerMessage = "" };

        Assert.NotNull(QuestPolicy.ValidateRequest(request));
    }
}
