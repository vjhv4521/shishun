namespace Haven.Gateway.Contracts;

// 记录一轮聊天的角色和内容。
// Role（会话角色）、Text（文本内容）。
public sealed record CampNpcChatTurn(string Role, string Text);

// 传递玩家提问、对话历史与世界信息。
// RequestId（请求标识）、PlayerMessage（玩家发言）、Context（生成时的环境信息）。
// ActiveQuestId（当前委托编号）、ActiveHeld（已有任务物资数）、CompletedToday（今日完成数）。
// History（对话历史）。
public sealed record CampNpcChatRequest(string RequestId, string PlayerMessage, CampQuestWorld Context,
    string ActiveQuestId, int ActiveHeld, int CompletedToday, CampNpcChatTurn[] History);

// 返回经过策略检查的答复。
// RequestId（请求标识）、Reply（管事答复）、Source（数据来源）。
public sealed record CampNpcChatResponse(string RequestId, string Reply, string Source);
