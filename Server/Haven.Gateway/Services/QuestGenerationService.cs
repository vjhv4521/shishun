using System.Diagnostics;
using Haven.Gateway.Contracts;

namespace Haven.Gateway.Services;

// 在模型调用前后执行游戏任务策略。
public sealed class QuestGenerationService
{
    private readonly IDeepSeekClient _deepSeek; // 模型服务
    private readonly ILogger<QuestGenerationService> _logger; // 日志记录器

    // 关联模型客户端与生成约束。
    // deepSeek（模型服务）、logger（日志记录器）。
    public QuestGenerationService(IDeepSeekClient deepSeek, ILogger<QuestGenerationService> logger)
    {
        _deepSeek = deepSeek;
        _logger = logger;
    }

    // 验证请求，调用生成器并核对最终任务是否合法。
    // request（请求数据）、cancellationToken（取消信号）。
    public async Task<QuestGenerateResponse> GenerateAsync(QuestGenerateRequest request, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew(); // 耗时计时器
        var generated = await _deepSeek.GenerateQuestAsync(request, cancellationToken); // 生成结果
        var validationError = QuestPolicy.ValidateGenerated(generated, request); // 校验错误
        // 输入不合法时在调用模型前返回，避免产生无效开销。
        if (validationError is not null)
            throw new InvalidDataException(validationError);

        _logger.LogInformation("Generated and validated quest in {ElapsedMs} ms. requestId={RequestId}", stopwatch.ElapsedMilliseconds, request.RequestId);
        return new QuestGenerateResponse(
            request.RequestId,
            generated.Dialogue.Trim(),
            generated.QuestType,
            generated.TargetId,
            generated.Count,
            generated.RewardId,
            "deepseek");
    }
}
