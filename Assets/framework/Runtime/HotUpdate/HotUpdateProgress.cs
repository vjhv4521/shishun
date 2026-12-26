using Haven.Framework.Core;

namespace Haven.Framework.HotUpdate
{
    // 定义从资源初始化到业务就绪的进度阶段。
    public enum HotUpdateStage
    {
        None, // 未选择
        InitializeFramework, // 初始化基础服务
        InitializePackage, // 初始化资源包
        RequestVersion, // 查询内容版本
        LoadManifest, // 加载清单
        CreateDownloader, // 建立下载任务
        DownloadFiles, // 下载资源文件
        LoadAotMetadata, // 加载基础元数据
        LoadHotfixAssemblies, // 加载业务程序集
        StartHotfix, // 启动业务入口
        Completed, // 更新完成
        Failed // 失败回调
    }

    // 传递当前阶段和可量化的下载进度。
    public readonly struct HotUpdateProgress
    {
        // 汇总阶段、提示与进度数值。
        // stage（热更新阶段）、normalizedProgress（归一化进度）、message（消息内容）。
        // downloadedBytes（已下载字节数）、totalBytes（字节总量）、downloadedFiles（已下载文件数）。
        // totalFiles（文件总数）。
        public HotUpdateProgress(HotUpdateStage stage, float normalizedProgress, string message, long downloadedBytes = 0, long totalBytes = 0, int downloadedFiles = 0, int totalFiles = 0)
        {
            Stage = stage;
            NormalizedProgress = normalizedProgress < 0f ? 0f : normalizedProgress > 1f ? 1f : normalizedProgress;
            Message = message ?? string.Empty;
            DownloadedBytes = downloadedBytes;
            TotalBytes = totalBytes;
            DownloadedFiles = downloadedFiles;
            TotalFiles = totalFiles;
        }

        public HotUpdateStage Stage { get; } // 热更新阶段
        public float NormalizedProgress { get; } // 归一化进度
        public string Message { get; } // 消息内容
        public long DownloadedBytes { get; } // 已下载字节数
        public long TotalBytes { get; } // 字节总量
        public int DownloadedFiles { get; } // 已下载文件数
        public int TotalFiles { get; } // 文件总数
    }

    // 通知订阅方更新中断。
    public readonly struct HotUpdateFailed
    {
        // 保留失败上下文。
        // error 为失败原因。
        public HotUpdateFailed(FrameworkError error)
        {
            Error = error;
        }

        public FrameworkError Error { get; } // 失败原因
    }

    // 通知订阅方内容已经就绪。
    public readonly struct HotUpdateCompleted
    {
        // 记录完成时的版本信息。
        // contentVersion 为内容版本。
        public HotUpdateCompleted(string contentVersion)
        {
            ContentVersion = contentVersion ?? string.Empty;
        }

        public string ContentVersion { get; } // 内容版本
    }
}
