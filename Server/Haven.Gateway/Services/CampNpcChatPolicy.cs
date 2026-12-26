using System.Text.Json;
using Haven.Gateway.Contracts;

namespace Haven.Gateway.Services;

// 约束管事可接收的上下文和可返回的文字。
public sealed class CampNpcChatPolicy
{
    private readonly CampQuestPolicy _quests; // 目录与候选校验策略

    // 准备聊天策略所依赖的配置。
    // quests 为目录与候选校验策略。
    public CampNpcChatPolicy(CampQuestPolicy quests) { _quests = quests; }

    // 核对世界数据、问题和历史消息。
    // request 为请求数据。
    public string? Validate(CampNpcChatRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.RequestId) || request.RequestId.Length > 64)
            return "Invalid requestId.";
        if (string.IsNullOrWhiteSpace(request.PlayerMessage) || request.PlayerMessage.Length > 120 ||
            HasUnsafeText(request.PlayerMessage)) return "Invalid player message.";
        var world = request.Context; // 世界状态
        if (world is null || string.IsNullOrWhiteSpace(world.SessionId) || world.SessionId.Length > 128 ||
            world.Day < 1 || !float.IsFinite(world.Hour) || world.Hour < 0 || world.Hour >= 24 ||
            world.WallCount < 0 || world.Wood < 0 || world.Rock < 0 || world.Bread < 0 || !world.Alive ||
            !float.IsFinite(world.Distance) || world.Distance < 0 || world.Distance > 3)
            return "Invalid world snapshot.";
        if (request.CompletedToday is < 0 or > 2 || request.ActiveHeld < 0 ||
            request.ActiveQuestId is null || request.ActiveQuestId.Length > 64)
            return "Invalid quest snapshot.";
        // 没有活动委托时不能凭空附带该委托的持有量。
        if (request.ActiveQuestId.Length == 0)
        {
            if (request.ActiveHeld != 0) return "Invalid held quantity.";
        }
        else
        {
            var active = _quests.Catalog.Quests.FirstOrDefault(q => q.Id == request.ActiveQuestId); // 已接取的委托
            if (active is null || request.ActiveHeld != (active.ItemId == "wood" ? world.Wood : world.Rock))
                return "Unknown or inconsistent active quest.";
        }
        if (request.History is null || request.History.Length > 6 || request.History.Length % 2 != 0)
            return "Invalid chat history length.";
        // 逐轮核对发言角色与消息长度，限制传给模型的上下文。
        for (var index = 0; index < request.History.Length; index++)
        {
            var turn = request.History[index]; // 对话轮次
            if (turn is null || turn.Role != (index % 2 == 0 ? "player" : "steward") ||
                string.IsNullOrWhiteSpace(turn.Text) || turn.Text.Length > 240 || HasUnsafeText(turn.Text))
                return "Invalid chat history turn.";
        }
        return null;
    }

    // 读取结构化答复并排除不允许的内容。
    // content（内容数据）、request（请求数据）。
    public static CampNpcChatResponse Parse(string? content, CampNpcChatRequest request)
    {
        if (string.IsNullOrWhiteSpace(content)) throw new InvalidDataException("Empty chat content.");
        using var json = JsonDocument.Parse(content); // 序列化文本
        var root = json.RootElement; // 响应根元素
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
            !root.TryGetProperty("reply", out var replyElement) || replyElement.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Generated chat fields do not match the schema.");
        var reply = replyElement.GetString()?.Trim(); // 管事答复
        if (string.IsNullOrWhiteSpace(reply) || reply.Length > 240 || HasUnsafeText(reply))
            throw new InvalidDataException("Generated chat reply is invalid.");
        return new CampNpcChatResponse(request.RequestId, reply, "deepseek");
    }

    // 识别超出对话用途的文本。
    // value 为待检查的文本。
    private static bool HasUnsafeText(string value) => value.Contains('<') || value.Contains('>') ||
        value.Any(character => char.IsControl(character) && character != '\n');
}
