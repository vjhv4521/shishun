using System;
using UnityEngine;

namespace Haven.Framework.HotUpdate
{
    // 区分编辑器直连、模拟、离线和托管运行方式。
    public enum HotUpdatePlayMode
    {
        EditorDirect, // 编辑器直接加载
        EditorSimulate, // 编辑器模拟加载
        Offline, // 本地离线模式
        Host // 主机地址
    }

    // 关联程序集名称与资源系统中的加载地址。
    [Serializable]
    public sealed class HotUpdateAssemblyReference
    {
        // 保留序列化所需的默认构造入口。
        public HotUpdateAssemblyReference()
        {
        }

        // 指定运行时查找程序集的名称和资源位置。
        // assemblyName（程序集名称）、location（资源地址）。
        public HotUpdateAssemblyReference(string assemblyName, string location)
        {
            AssemblyName = assemblyName;
            Location = location;
        }

        public string AssemblyName = string.Empty; // 程序集名称
        public string Location = string.Empty; // 资源地址
    }

    // 集中配置内容包、远程路径、重试和程序集入口。
    [CreateAssetMenu(fileName = "HavenHotUpdateSettings", menuName = "Haven/Hot Update Settings")]
    public sealed class HotUpdateSettings : ScriptableObject
    {
        public const string DefaultResourceName = "HavenHotUpdateSettings"; // 默认配置资源名

        // 资源运行方式。
        [Header("Startup")]
        [SerializeField] private HotUpdatePlayMode playMode = HotUpdatePlayMode.EditorDirect;
        [SerializeField] private string packageName = "DefaultPackage"; // 资源包名称
        [SerializeField] private bool autoStart = true; // 是否自动启动

        // 首选补丁地址。
        [Header("Remote content")]
        [SerializeField] private string primaryHost = "http://127.0.0.1:8080/CDN";
        // 备用补丁地址。
        [SerializeField] private string fallbackHost = "http://127.0.0.1:8080/CDN";
        [SerializeField] private string appVersion = "v1.0"; // 应用版本
        [SerializeField] private bool appendPlatformAndVersion = true; // 是否追加平台和版本

        // 请求超时秒数。
        [Header("Download and retry")]
        [SerializeField, Min(1)] private int requestTimeoutSeconds = 60;
        [SerializeField, Min(0)] private int workflowRetryCount = 2; // 流程重试次数
        [SerializeField, Min(1)] private int downloadMaxConcurrency = 8; // 下载并发上限
        [SerializeField, Min(0)] private int downloadFileRetryCount = 3; // 单文件重试次数
        [SerializeField, Min(0f)] private float retryDelaySeconds = 1f; // 重试等待秒数

        // 业务入口类型名。
        [Header("HybridCLR")]
        [SerializeField] private string hotfixEntryType = "Haven.Hotfix.HotfixEntry";
        // 热更程序集清单。
        [SerializeField] private HotUpdateAssemblyReference[] hotUpdateAssemblies =
        {
            new HotUpdateAssemblyReference("Haven.Hotfix", "Haven.Hotfix.dll")
        };
        // 元数据资源地址。
        [SerializeField] private string[] aotMetadataLocations =
        {
            "mscorlib.dll",
            "System.dll",
            "System.Core.dll",
            "Haven.Framework.dll",
            "UnityEngine.JSONSerializeModule.dll"
        };
        [SerializeField] private bool useLoadedHotfixAssemblyInEditor = true; // 编辑器是否复用已加载程序集

        public HotUpdatePlayMode PlayMode => playMode; // 资源运行方式
        public string PackageName => packageName; // 资源包名称
        public bool AutoStart => autoStart; // 是否自动启动
        public string PrimaryHost => primaryHost; // 首选补丁地址
        public string FallbackHost => fallbackHost; // 备用补丁地址
        public string AppVersion => appVersion; // 应用版本
        public bool AppendPlatformAndVersion => appendPlatformAndVersion; // 是否追加平台和版本
        public int RequestTimeoutSeconds => requestTimeoutSeconds; // 请求超时秒数
        public int WorkflowRetryCount => workflowRetryCount; // 流程重试次数
        public int DownloadMaxConcurrency => downloadMaxConcurrency; // 下载并发上限
        public int DownloadFileRetryCount => downloadFileRetryCount; // 单文件重试次数
        public float RetryDelaySeconds => retryDelaySeconds; // 重试等待秒数
        public string HotfixEntryType => hotfixEntryType; // 业务入口类型名
        // 热更程序集清单。
        public HotUpdateAssemblyReference[] HotUpdateAssemblies => hotUpdateAssemblies ?? Array.Empty<HotUpdateAssemblyReference>();
        public string[] AotMetadataLocations => aotMetadataLocations ?? Array.Empty<string>(); // 元数据资源地址
        public bool UseLoadedHotfixAssemblyInEditor => useLoadedHotfixAssemblyInEditor; // 编辑器是否复用已加载程序集

        // 在没有现成设置资源时构造运行默认值。
        public static HotUpdateSettings CreateRuntimeDefault()
        {
            var settings = CreateInstance<HotUpdateSettings>();
            settings.hideFlags = HideFlags.DontSave;
            return settings;
        }

        // 在编辑器中修正超出允许范围的配置。
        private void OnValidate()
        {
            packageName = string.IsNullOrWhiteSpace(packageName) ? "DefaultPackage" : packageName.Trim();
            appVersion = string.IsNullOrWhiteSpace(appVersion) ? "v1.0" : appVersion.Trim();
            hotfixEntryType = string.IsNullOrWhiteSpace(hotfixEntryType) ? "Haven.Hotfix.HotfixEntry" : hotfixEntryType.Trim();
            requestTimeoutSeconds = Mathf.Max(1, requestTimeoutSeconds);
            workflowRetryCount = Mathf.Max(0, workflowRetryCount);
            downloadMaxConcurrency = Mathf.Max(1, downloadMaxConcurrency);
            downloadFileRetryCount = Mathf.Max(0, downloadFileRetryCount);
            retryDelaySeconds = Mathf.Max(0f, retryDelaySeconds);
        }
    }
}
