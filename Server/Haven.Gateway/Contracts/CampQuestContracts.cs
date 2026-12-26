namespace Haven.Gateway.Contracts;

// 定义允许的物资交换规则。
// Id（唯一标识）、Title（标题）、ItemId（物品标识）、Quantity（物品数量）、RewardId（奖励标识）。
// RewardQuantity（奖励数量）、Condition（生效条件）、Priority（优先级）、Large（是否为大额委托）。
// FallbackDialogue（离线对白）。
public sealed record CampQuestDefinition(string Id, string Title, string ItemId, int Quantity,
    string RewardId, int RewardQuantity, string Condition, int Priority, bool Large, string FallbackDialogue);
// 汇集可供核对的委托定义。
// Version（数据版本）、Quests（委托集合）。
public sealed record CampQuestCatalog(int Version, CampQuestDefinition[] Quests);
// 描述影响候选资格的当前世界。
// SessionId（会话标识）、Day（游戏日）、Hour（当前小时）、HasFirepit（是否已有火坑）。
// WallCount（墙体数量）、Wood（木材）、Rock（石料）、Bread（面包）、Distance（交互距离）。
// Alive（角色是否存活）。
public sealed record CampQuestWorld(string SessionId, int Day, float Hour, bool HasFirepit, int WallCount,
    int Wood, int Rock, int Bread, float Distance, bool Alive);
// 提交允许的委托候选和环境。
// RequestId（请求标识）、CatalogVersion（目录版本）、Preference（玩家偏好）。
// PlayerMessage（玩家发言）、Context（生成时的环境信息）、CompletedItems（已完成物品）。
// Candidates（可用候选集合）。
public sealed record CampQuestRequest(string RequestId, int CatalogVersion, string Preference, string PlayerMessage,
    CampQuestWorld Context, string[] CompletedItems, CampQuestDefinition[] Candidates);
// 返回候选选择与展示信息。
// RequestId（请求标识）、CandidateId（入选条目标识）、Dialogue（管事对白）、Source（数据来源）。
public sealed record CampQuestProposal(string RequestId, string CandidateId, string Dialogue, string Source);
