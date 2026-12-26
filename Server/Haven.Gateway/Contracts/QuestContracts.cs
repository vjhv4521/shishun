namespace Haven.Gateway.Contracts;

// 定义生成任务需要的玩家输入。
// RequestId（请求标识）、NpcId（交互角色编号）、PlayerMessage（玩家发言）、Context（生成时的环境信息）。
public sealed record QuestGenerateRequest(
    string RequestId,
    string NpcId,
    string PlayerMessage,
    QuestContext Context);

// 提供有限的游戏环境信息。
// Day（游戏日）、AllowedTargets（允许的任务目标）、AllowedRewards（允许的奖励）。
public sealed record QuestContext(
    int Day,
    string[] AllowedTargets,
    string[] AllowedRewards);

// 返回经过规则校验的任务。
// RequestId（请求标识）、Dialogue（管事对白）、QuestType（任务类别）、TargetId（目标标识）。
// Count（数量）、RewardId（奖励标识）、Source（数据来源）。
public sealed record QuestGenerateResponse(
    string RequestId,
    string Dialogue,
    string QuestType,
    string TargetId,
    int Count,
    string RewardId,
    string Source);

// 接收尚待校验的模型输出。
// Dialogue（管事对白）、QuestType（任务类别）、TargetId（目标标识）、Count（数量）。
// RewardId（奖励标识）。
public sealed record DeepSeekQuestPayload(
    string Dialogue,
    string QuestType,
    string TargetId,
    int Count,
    string RewardId);
