using System.Net;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Haven.Gateway.Contracts;
using Haven.Gateway.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haven.Gateway.Tests;

// 覆盖委托生成网关的目录校验、响应解析和超时。
public sealed class CampQuestTests
{
    private readonly CampQuestPolicy _policy = new(); // 业务约束

    // 准备包含目录候选的测试请求。
    private CampQuestRequest Request() => new("camp-request", 1, "easy", "今天想采石头",
        new CampQuestWorld("save-session", 1, 8, false, 0, 0, 0, 0, 1, true), [],
        [_policy.Catalog.Quests.Single(q => q.Id == "fire_preparation_small")]);

    // 目录中允许的候选可以通过。
    [Fact]
    public void RealCatalogCandidatePasses() => Assert.Null(_policy.Validate(Request()));

    // 无效请求在调用接口前被拒绝。
    // scenario 为测试情形。
    [Theory]
    [InlineData("reward")]
    [InlineData("quantity")]
    [InlineData("id")]
    [InlineData("completed")]
    [InlineData("duplicate")]
    [InlineData("large")]
    [InlineData("world")]
    public void InvalidInputsAreRejectedBeforeApiCall(string scenario)
    {
        var request = Request();
        var quest = request.Candidates[0];
        // 在合法请求上构造不同的目录或候选错误，确认网关会提前拒绝。
        request = scenario switch
        {
            "reward" => request with { Candidates = [quest with { RewardQuantity = 999 }] },
            "quantity" => request with { Candidates = [quest with { Quantity = -1 }] },
            "id" => request with { Candidates = [quest with { ItemId = "gold" }] },
            "completed" => request with { CompletedItems = ["rock"] },
            "duplicate" => request with { Candidates = [quest, quest] },
            "large" => request with { Candidates = [_policy.Catalog.Quests.Single(q => q.Id == "fire_preparation_large")] },
            "world" => request with { Context = request.Context with { Hour = float.NaN } },
            _ => request
        };
        Assert.NotNull(_policy.Validate(request));
    }

    // 按环境筛选可用候选。
    [Fact]
    public void ContextEligibilityIsValidated()
    {
        var request = Request();
        Assert.NotNull(_policy.Validate(request with { Context = request.Context with { HasFirepit = true } }));
    }

    // 拒绝空内容及越界生成结果。
    // content 为内容数据。
    [Theory]
    [InlineData("")]
    [InlineData("{\"candidateId\":\"gold\",\"dialogue\":\"奖励金币\"}")]
    [InlineData("{\"candidateId\":\"fire_preparation_small\",\"dialogue\":\"\"}")]
    [InlineData("{\"candidateId\":\"fire_preparation_small\",\"dialogue\":\"<b>木材</b>\"}")]
    [InlineData("{\"candidateId\":\"fire_preparation_small\",\"dialogue\":\"石料\",\"rewardQuantity\":999}")]
    [InlineData("[]")]
    public void UnsafeOrEmptyModelPayloadIsRejected(string content)
    {
        Assert.Throws<InvalidDataException>(() => CampQuestPolicy.Parse(content, Request()));
    }

    // 核对结构化输出、思考模式和八秒预算。
    [Fact]
    public async Task ValidResponseUsesNonThinkingJsonAndEightSecondBoundedCall()
    {
        var handler = new Handler { Body = Envelope("{\"candidateId\":\"fire_preparation_small\",\"dialogue\":\"先为营地储备些石料吧。\"}") };
        var result = await Service(handler).GenerateAsync(Request(), CancellationToken.None);
        Assert.Equal("camp-request", result.RequestId);
        Assert.Equal("deepseek", result.Source);
        Assert.Equal(1, handler.Calls);
        using var sent = JsonDocument.Parse(handler.RequestBody!); // 已发送内容
        Assert.Equal("disabled", sent.RootElement.GetProperty("thinking").GetProperty("type").GetString());
        Assert.Equal("json_object", sent.RootElement.GetProperty("response_format").GetProperty("type").GetString());
    }

    // 响应包装缺失或损坏时返回可处理的错误。
    // body 为请求正文。
    [Theory]
    [InlineData("{\"choices\":[]}")]
    [InlineData("{\"choices\":[null]}")]
    [InlineData("[]")]
    [InlineData("malformed")]
    public async Task MissingOrMalformedEnvelopesAreRecoverable(string body)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(new Handler { Body = body }).GenerateAsync(Request(), CancellationToken.None));
    }

    // 空白正文应触发回退路径。
    [Fact]
    public async Task EmptyJsonContentIsRecoverable()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(new Handler { Body = Envelope("") }).GenerateAsync(Request(), CancellationToken.None));
    }

    // 没有配置时不发出请求。
    [Fact]
    public async Task NoKeyDoesNotSendAnyRequest()
    {
        var handler = new Handler(); // 处理器
        await Assert.ThrowsAsync<DeepSeekUnavailableException>(() => Service(handler, "").GenerateAsync(Request(), CancellationToken.None));
        Assert.Equal(0, handler.Calls);
    }

    // 超时和网络故障不触发重复调用。
    [Fact]
    public async Task TimeoutOrHttpFailureDoesNotRetry()
    {
        var handler = new Handler { Cancel = true }; // 处理器
        await Assert.ThrowsAsync<DeepSeekUnavailableException>(() => Service(handler).GenerateAsync(Request(), CancellationToken.None));
        Assert.Equal(1, handler.Calls);
        handler = new Handler { Status = HttpStatusCode.TooManyRequests };
        await Assert.ThrowsAsync<DeepSeekUnavailableException>(() => Service(handler).GenerateAsync(Request(), CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }

    // 超时预算需要实际中断等待中的请求。
    [Fact]
    public async Task UnresponsiveApiIsActuallyCancelledByEightSecondBudget()
    {
        var handler = new Handler { Stall = true }; // 处理器
        var elapsed = Stopwatch.StartNew(); // 已经过时间
        await Assert.ThrowsAsync<DeepSeekUnavailableException>(() => Service(handler).GenerateAsync(Request(), CancellationToken.None));
        Assert.InRange(elapsed.Elapsed.TotalSeconds, 7.5, 12);
        Assert.Equal(1, handler.Calls);
    }

    // 构造模型接口外层响应。
    // content 为内容数据。
    private static string Envelope(string content) => JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });
    // 创建带可控通信层的委托服务。
    // handler（处理器）、key（模拟配置值）。
    private static CampQuestGenerationService Service(Handler handler, string key = "unit-test-not-a-real-key") =>
        new(new HttpClient(handler), Options.Create(new DeepSeekOptions { ApiKey = key }), NullLogger<CampQuestGenerationService>.Instance);

    // 模拟外部接口的成功与异常行为。
    private sealed class Handler : HttpMessageHandler
    {
        public int Calls; // 调用次数
        public string? RequestBody; // 请求正文
        public string Body = "{}"; // 请求正文
        public bool Cancel; // 取消标记
        public bool Stall; // 模拟无响应
        public HttpStatusCode Status = HttpStatusCode.OK; // 模拟响应状态码
        // 交由本例配置的响应逻辑处理。
        // request（请求数据）、cancellationToken（取消信号）。
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (Cancel) throw new TaskCanceledException("Simulated API deadline.");
            // 模拟不主动返回的接口，等待调用方取消信号中断请求。
            if (Stall) await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
        }
    }
}
