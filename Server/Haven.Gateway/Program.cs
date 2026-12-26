using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Haven.Gateway.Contracts;
using Haven.Gateway.Services;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args); // 应用构建器

// 绑定网关、模型与补丁设置，随后由依赖注入提供给各请求处理器。
builder.Services.Configure<GatewayOptions>(builder.Configuration.GetSection(GatewayOptions.SectionName));
builder.Services.Configure<DeepSeekOptions>(builder.Configuration.GetSection(DeepSeekOptions.SectionName));
builder.Services.Configure<PatchStorageOptions>(builder.Configuration.GetSection(PatchStorageOptions.SectionName));
builder.Services.AddHttpClient<IDeepSeekClient, DeepSeekClient>();
builder.Services.AddSingleton<QuestGenerationService>();
builder.Services.AddSingleton<CampQuestPolicy>();
builder.Services.AddHttpClient<CampQuestGenerationService>();
builder.Services.AddSingleton<CampNpcChatPolicy>();
builder.Services.AddHttpClient<CampNpcChatGenerationService>();
// 按来源地址分开计数，窗口内超过上限的请求直接收到限流响应。
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("aigc", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});

var app = builder.Build(); // 网关应用
var patchOptions = app.Services.GetRequiredService<IOptions<PatchStorageOptions>>().Value; // 补丁配置
var patchRoot = Path.GetFullPath(patchOptions.Root, app.Environment.ContentRootPath); // 补丁根目录
Directory.CreateDirectory(patchRoot);

app.UseRateLimiter();
// 在静态文件服务之前模拟下载故障，用于观察客户端的恢复流程。
app.Use(async (context, next) =>
{
    if (PatchRequestPolicy.ShouldSimulateDownloadFailure(context.Request.Path.Value, patchOptions.SimulateDownloadFailure))
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.RetryAfter = "1";
        await context.Response.WriteAsJsonAsync(new { error = "simulated_patch_download_failure" });
        return;
    }

    await next();
});
// 将客户端访问的补丁路径映射到配置的本地发布目录。
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(patchRoot),
    RequestPath = "/patches",
    ServeUnknownFileTypes = true,
    DefaultContentType = "application/octet-stream"
});

// 只有业务接口进入凭据检查，健康检查和补丁访问使用各自的处理路径。
app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/api/v1"))
    {
        await next();
        return;
    }

    var configuredToken = context.RequestServices.GetRequiredService<IOptions<GatewayOptions>>().Value.SharedToken; // 服务配置凭据
    if (string.IsNullOrEmpty(configuredToken))
    {
        await next();
        return;
    }

    var suppliedToken = context.Request.Headers["X-Haven-Gateway-Token"].ToString(); // 请求携带的凭据
    var valid = suppliedToken.Length == configuredToken.Length &&
                CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(suppliedToken), Encoding.UTF8.GetBytes(configuredToken));
    if (!valid)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "invalid_gateway_token" });
        return;
    }

    await next();
});

// 健康检查只报告配置是否存在，不返回实际凭据。
app.MapGet("/health", (IOptions<DeepSeekOptions> deepSeek) => Results.Ok(new
{
    status = "ok",
    deepSeekConfigured = !string.IsNullOrWhiteSpace(deepSeek.Value.ApiKey),
    patchHosting = true,
    simulatePatchDownloadFailure = patchOptions.SimulateDownloadFailure
}));

// 先检查任务上下文，再区分输入错误、生成格式异常与服务不可用。
app.MapPost("/api/v1/quests/generate", async (
    QuestGenerateRequest request,
    QuestGenerationService quests,
    CancellationToken cancellationToken) =>
{
    var validationError = QuestPolicy.ValidateRequest(request); // 校验错误
    if (validationError is not null)
        return Results.BadRequest(new { error = "invalid_request", message = validationError });

    try
    {
        var response = await quests.GenerateAsync(request, cancellationToken);
        return Results.Ok(response);
    }
    // 将无效生成结果与玩家输入错误区分处理。
    catch (InvalidDataException exception)
    {
        return Results.Json(new { error = "invalid_generated_quest", message = exception.Message }, statusCode: StatusCodes.Status502BadGateway);
    }
    // 上游服务不可用时由调用方决定如何回退。
    catch (DeepSeekUnavailableException exception)
    {
        return Results.Json(new { error = "deepseek_unavailable", message = exception.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).RequireRateLimiting("aigc");

// 委托候选必须通过目录策略，生成器只能在允许的范围内选择。
app.MapPost("/api/v1/camp-quests/propose", async (
    CampQuestRequest request, CampQuestPolicy policy, CampQuestGenerationService generator, CancellationToken cancellationToken) =>
{
    var error = policy.Validate(request);
    if (error is not null) return Results.BadRequest(new { error = "invalid_camp_request", message = error });
    try
    {
        return Results.Ok(await generator.GenerateAsync(request, cancellationToken));
    }
    // 委托响应结构不合法，不能当成有效任务。
    catch (InvalidDataException)
    {
        return Results.Json(new { error = "invalid_camp_response" }, statusCode: StatusCodes.Status502BadGateway);
    }
    // 用服务不可用状态告知游戏端启用备用方案。
    catch (DeepSeekUnavailableException)
    {
        return Results.Json(new { error = "camp_generator_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).RequireRateLimiting("aigc");

// 聊天接口只返回对白，物资交换仍需游戏端独立确认。
app.MapPost("/api/v1/camp-npc/chat", async (
    CampNpcChatRequest request, CampNpcChatPolicy policy, CampNpcChatGenerationService generator, CancellationToken cancellationToken) =>
{
    var error = policy.Validate(request);
    if (error is not null) return Results.BadRequest(new { error = "invalid_camp_chat", message = error });
    try
    {
        return Results.Ok(await generator.GenerateAsync(request, cancellationToken));
    }
    // 格式错误的模型文本不能直接展示给玩家。
    catch (InvalidDataException)
    {
        return Results.Json(new { error = "invalid_camp_chat_response" }, statusCode: StatusCodes.Status502BadGateway);
    }
    // 聊天服务不可用时交由客户端提供本地答复。
    catch (DeepSeekUnavailableException)
    {
        return Results.Json(new { error = "camp_chat_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).RequireRateLimiting("aigc");

app.Run();

// 提供网关宿主入口，便于加载应用及定位服务配置。
public partial class Program;
