namespace Haven.Gateway.Services;

// 配置网关与游戏服务之间的通信要求。
public sealed class GatewayOptions
{
    public const string SectionName = "Gateway"; // 配置节名
    public string SharedToken { get; set; } = string.Empty; // 服务间共享凭据
}

// 描述模型名称、调用地址和时间限制。
public sealed class DeepSeekOptions
{
    public const string SectionName = "DeepSeek"; // 配置节名
    public string ApiKey { get; set; } = string.Empty; // 模型访问凭据
    // 服务根地址。
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string Model { get; set; } = "deepseek-flash"; // 模型
    public int TimeoutSeconds { get; set; } = 15; // 超时时间（秒）
    public int MaximumAttempts { get; set; } = 2; // 最大尝试次数
}

// 指定补丁存放位置及演示故障选项。
public sealed class PatchStorageOptions
{
    public const string SectionName = "PatchStorage"; // 配置节名
    public string Root { get; set; } = "../../Build/LocalServer/patches"; // 补丁存储根目录
    public bool SimulateDownloadFailure { get; set; } // 是否模拟下载失败
}

// 隔离下载故障演示与正常版本查询。
public static class PatchRequestPolicy
{
    // 根据配置和访问路径判断是否模拟下载失败。
    // requestPath（请求路径）、enabled（是否启用）。
    public static bool ShouldSimulateDownloadFailure(string? requestPath, bool enabled)
    {
        // 只对满足路径和文件类型条件的下载请求启用故障模拟。
        if (!enabled || string.IsNullOrWhiteSpace(requestPath) ||
            !requestPath.StartsWith("/patches/", StringComparison.OrdinalIgnoreCase))
            return false;

        var extension = Path.GetExtension(requestPath); // 文件扩展名
        return string.Equals(extension, ".rawfile", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(extension, ".bundle", StringComparison.OrdinalIgnoreCase);
    }
}
