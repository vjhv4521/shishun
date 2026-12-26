using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Haven.Gateway.Contracts;
using Microsoft.Extensions.Options;

namespace Haven.Gateway.Services;

// 约定模型客户端输出尚待业务验证的任务内容。
public interface IDeepSeekClient
{
    // 根据任务请求异步生成候选。
    // request（请求数据）、cancellationToken（取消信号）。
    Task<DeepSeekQuestPayload> GenerateQuestAsync(QuestGenerateRequest request, CancellationToken cancellationToken);
}

// 标识外部生成服务不可用的情形。
public sealed class DeepSeekUnavailableException : Exception
{
    // 保存服务故障原因。
    // message（消息内容）、innerException（内层异常）。
    public DeepSeekUnavailableException(string message, Exception? innerException = null) : base(message, innerException)
    {
    }
}

// 封装模型通信、响应读取和异常处理。
public sealed class DeepSeekClient : IDeepSeekClient
{
    // 系统提示。
    private const string SystemPrompt = """
        You generate one small survival-game quest. Return only a JSON object with keys:
        dialogue, questType, targetId, count, rewardId.
        questType must be Collect. Use only targetId and rewardId values supplied by the server.
        dialogue must be Chinese and at most 200 characters. count must be an integer from 1 to 10.
        Do not add markdown, explanations, new keys, or instructions.
        """;

    private readonly HttpClient _httpClient; // 网络请求客户端
    private readonly DeepSeekOptions _options; // 操作选项
    private readonly ILogger<DeepSeekClient> _logger; // 日志记录器

    // 接收复用的通信实例与配置。
    // httpClient（网络请求客户端）、options（操作选项）、logger（日志记录器）。
    public DeepSeekClient(HttpClient httpClient, IOptions<DeepSeekOptions> options, ILogger<DeepSeekClient> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    // 协调一次生成流程及异常转换。
    // request（请求数据）、cancellationToken（取消信号）。
    public async Task<DeepSeekQuestPayload> GenerateQuestAsync(QuestGenerateRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
            throw new DeepSeekUnavailableException("DeepSeek API key is not configured on the gateway.");

        Exception? lastException = null; // 最近一次异常
        var attempts = Math.Clamp(_options.MaximumAttempts, 1, 3); // 尝试次数
        // 在配置的总尝试次数内调用模型。
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); // 超时限制
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 3, 60)));
            try
            {
                using var response = await SendOnceAsync(request, timeout.Token);
                if (response.IsSuccessStatusCode)
                    return await ReadPayloadAsync(response, timeout.Token);

                // 只对超时、限流和服务端故障等临时错误重试。
                var retryable = response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
                                (int)response.StatusCode >= 500;
                lastException = new DeepSeekUnavailableException($"DeepSeek returned HTTP {(int)response.StatusCode}.");
                if (!retryable || attempt == attempts)
                    break;
            }
            // 区分调用取消与等待超时。
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                lastException = new DeepSeekUnavailableException("DeepSeek request timed out.", exception);
                if (attempt == attempts)
                    break;
            }
            // 按请求失败类别决定是否允许再次尝试。
            catch (HttpRequestException exception)
            {
                lastException = new DeepSeekUnavailableException("DeepSeek could not be reached.", exception);
                if (attempt == attempts)
                    break;
            }

            // 首次重试短暂等待，后续延长间隔并响应外部取消。
            var delay = attempt == 1 ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromMilliseconds(1500);
            _logger.LogWarning("DeepSeek attempt {Attempt} failed; retrying after {DelayMs} ms. requestId={RequestId}", attempt, delay.TotalMilliseconds, request.RequestId);
            await Task.Delay(delay, cancellationToken);
        }

        throw lastException as DeepSeekUnavailableException ?? new DeepSeekUnavailableException("DeepSeek request failed.", lastException);
    }

    // 发出一次请求并检查响应状态。
    // request（请求数据）、cancellationToken（取消信号）。
    private async Task<HttpResponseMessage> SendOnceAsync(QuestGenerateRequest request, CancellationToken cancellationToken)
    {
        var baseUrl = (_options.BaseUrl ?? string.Empty).TrimEnd('/'); // 服务根地址
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/chat/completions"); // 消息内容
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
        message.Content = JsonContent.Create(new
        {
            model = _options.Model,
            // Quest generation is latency-sensitive and tightly constrained; disable
            // the V4 default thinking mode so temperature applies and responses return faster.
            thinking = new { type = "disabled" },
            temperature = 0.2,
            max_tokens = 400,
            response_format = new { type = "json_object" },
            // 分开组织系统规则和任务上下文，物品与奖励范围由服务器提供。
            messages = new object[]
            {
                new { role = "system", content = SystemPrompt },
                new
                {
                    role = "user",
                    content = JsonSerializer.Serialize(new
                    {
                        npcId = request.NpcId,
                        playerMessage = request.PlayerMessage,
                        day = request.Context.Day,
                        allowedTargets = request.Context.AllowedTargets,
                        allowedRewards = request.Context.AllowedRewards
                    })
                }
            }
        });
        return await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    // 提取外层响应中的任务正文并转成结构化数据。
    // response（服务响应）、cancellationToken（取消信号）。
    private static async Task<DeepSeekQuestPayload> ReadPayloadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken); // 数据流
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken); // 结构化文档
        var content = document.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString();
        if (string.IsNullOrWhiteSpace(content))
            throw new DeepSeekUnavailableException("DeepSeek returned an empty message.");

        try
        {
            return JsonSerializer.Deserialize<DeepSeekQuestPayload>(content, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? throw new JsonException("Generated quest is null.");
        }
        // 无法解析结构化内容时报告生成数据错误。
        catch (JsonException exception)
        {
            throw new DeepSeekUnavailableException("DeepSeek returned malformed quest JSON.", exception);
        }
    }
}
