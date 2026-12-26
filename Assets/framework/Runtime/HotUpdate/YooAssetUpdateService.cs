using System;
using System.Collections;
using System.Collections.Generic;
using Haven.Framework.Core;
using Haven.Framework.Resources;
using UnityEngine;
using YooAsset;

namespace Haven.Framework.HotUpdate
{
    // 管理资源包初始化、清单选择和差异下载。
    public sealed class YooAssetUpdateService
    {
        private const string Module = "HotUpdate"; // 模块
        private readonly FrameworkContext _context; // 运行上下文
        private readonly HotUpdateSettings _settings; // 运行设置
        private readonly YooAssetResourceService _resources; // 资源服务
        private readonly Action<HotUpdateProgress> _report; // 进度回调

        // 取得包设置、资源服务和进度通道。
        // context（运行上下文）、resources（资源服务）、report（进度回调）。
        public YooAssetUpdateService(FrameworkContext context, YooAssetResourceService resources, Action<HotUpdateProgress> report)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _settings = context.Settings;
            _resources = resources ?? throw new ArgumentNullException(nameof(resources));
            _report = report;
            Result = FrameworkResult.Failure(new FrameworkError("UPDATE_NOT_STARTED", "Update workflow has not started.", Module));
        }

        public FrameworkResult Result { get; private set; } // 处理结果
        public ResourcePackage Package { get; private set; } // 资源包

        // 按阶段等待异步操作，任一环节失败都停止后续启动。
        public IEnumerator Run()
        {
            // 编辑器直连不需要请求发布清单，直接使用开发环境资源。
            if (_settings.PlayMode == HotUpdatePlayMode.EditorDirect)
            {
#if !UNITY_EDITOR
                Result = Fail("HU_EDITOR_DIRECT_IN_PLAYER", "EditorDirect mode cannot run in a player build. Use Offline or Host mode.", false);
                yield break;
#else
                _context.ContentVersion = "editor-direct";
                Result = FrameworkResult.Success();
                Report(HotUpdateStage.InitializePackage, 1f, "Editor direct mode: content update skipped.");
                yield break;
#endif
            }

            // 仅在尚未初始化时启动资源系统，重试时继续使用已有包。
            if (!YooAssets.IsInitialized)
                YooAssets.Initialize();

            if (!YooAssets.TryGetPackage(_settings.PackageName, out var package))
                package = YooAssets.CreatePackage(_settings.PackageName);
            Package = package;

            yield return InitializePackage();
            if (!Result.Succeeded)
                yield break;

            _resources.BindPackage(Package);
            _context.Resources = _resources;

            // 先取得版本再加载清单，任何一步失败都不能开始后续下载。
            yield return RequestVersion();
            if (!Result.Succeeded)
                yield break;

            yield return LoadManifest();
            if (!Result.Succeeded)
                yield break;

            yield return DownloadFiles();
            if (!Result.Succeeded)
                yield break;

            Result = FrameworkResult.Success();
        }

        // 根据运行模式选择资源来源并绑定当前包。
        private IEnumerator InitializePackage()
        {
            Report(HotUpdateStage.InitializePackage, 0f, $"Initializing YooAsset package '{_settings.PackageName}'.");
            // 复用已初始化的包，避免在重试流程中重复初始化。
            if (Package.InitializeStatus == EOperationStatus.Succeeded)
            {
                Result = FrameworkResult.Success();
                Report(HotUpdateStage.InitializePackage, 1f, "Reusing the initialized YooAsset package.");
                yield break;
            }

            InitializePackageOperation operation = null; // 进行中的操作

            try
            {
                // 按运行模式确定资源文件来自编辑器、本地包还是远端。
                switch (_settings.PlayMode)
                {
                    case HotUpdatePlayMode.EditorSimulate:
#if UNITY_EDITOR
                        var buildResult = EditorSimulateBuildInvoker.Build(_settings.PackageName, (int)EBundleType.VirtualAssetBundle); // 构建结果
                        var editorOptions = new EditorSimulateModeOptions
                        {
                            EditorFileSystemParameters = FileSystemParameters.CreateDefaultEditorFileSystemParameters(buildResult.PackageRootDirectory)
                        };
                        operation = Package.InitializePackageAsync(editorOptions);
#else
                        Result = Fail("HU_EDITOR_MODE_IN_PLAYER", "EditorSimulate mode cannot run in a player build.", false);
                        yield break;
#endif
                        break;

                    case HotUpdatePlayMode.Offline:
                        var offlineOptions = new OfflinePlayModeOptions
                        {
                            BuiltinFileSystemParameters = FileSystemParameters.CreateDefaultBuiltinFileSystemParameters()
                        };
                        operation = Package.InitializePackageAsync(offlineOptions);
                        break;

                    case HotUpdatePlayMode.Host:
                        var remoteService = new HavenRemoteService(BuildRemoteRoot(_settings.PrimaryHost), BuildRemoteRoot(_settings.FallbackHost));
                        var builtin = FileSystemParameters.CreateDefaultBuiltinFileSystemParameters(); // 内置资源
                        builtin.AddParameter(EFileSystemParameter.CopyBuiltinPackageManifest, true);
                        var cache = FileSystemParameters.CreateDefaultSandboxFileSystemParameters(remoteService); // 缓存
                        cache.AddParameter(EFileSystemParameter.DownloadMaxConcurrency, _settings.DownloadMaxConcurrency);
                        cache.AddParameter(EFileSystemParameter.DownloadWatchdogTimeout, _settings.RequestTimeoutSeconds);
                        var hostOptions = new HostPlayModeOptions
                        {
                            BuiltinFileSystemParameters = builtin,
                            CacheFileSystemParameters = cache
                        };
                        operation = Package.InitializePackageAsync(hostOptions);
                        break;

                    default:
                        Result = Fail("HU_MODE_UNSUPPORTED", $"Unsupported play mode: {_settings.PlayMode}.", false);
                        yield break;
                }
            }
            // 初始化异常时停止后续清单读取。
            catch (Exception exception)
            {
                Result = FrameworkResult.Failure(new FrameworkError("HU_INIT_START_FAILED", "Could not start YooAsset initialization.", Module, true, exception));
                yield break;
            }

            yield return operation;
            if (operation.Status != EOperationStatus.Succeeded)
            {
                Result = Fail("HU_INIT_FAILED", operation.Error, true);
                yield break;
            }

            Result = FrameworkResult.Success();
            Report(HotUpdateStage.InitializePackage, 1f, "YooAsset package initialized.");
        }

        // 查询本轮应使用的内容版本。
        private IEnumerator RequestVersion()
        {
            Report(HotUpdateStage.RequestVersion, 0f, "Requesting package version.");
            // 第一次请求之外只允许配置次数内的重试。
            for (var attempt = 0; attempt <= _settings.WorkflowRetryCount; attempt++)
            {
                var options = new RequestPackageVersionOptions(true, _settings.RequestTimeoutSeconds);
                var operation = Package.RequestPackageVersionAsync(options); // 进行中的操作
                yield return operation;
                if (operation.Status == EOperationStatus.Succeeded)
                {
                    _context.ContentVersion = operation.PackageVersion;
                    Result = FrameworkResult.Success();
                    Report(HotUpdateStage.RequestVersion, 1f, $"Package version: {operation.PackageVersion}.");
                    yield break;
                }

                GameLog.Warning(Module, $"Package version request attempt {attempt + 1} failed: {operation.Error}", "HU_VERSION_RETRY", _context.CorrelationId);
                if (attempt < _settings.WorkflowRetryCount && _settings.RetryDelaySeconds > 0f)
                    yield return new WaitForSecondsRealtime(_settings.RetryDelaySeconds);
            }
            Result = Fail("HU_VERSION_FAILED", "Could not request a package version after all retries.", true);
        }

        // 加载与目标版本匹配的资源清单。
        private IEnumerator LoadManifest()
        {
            Report(HotUpdateStage.LoadManifest, 0f, "Loading package manifest.");
            // 在重试预算内重新加载指定版本清单。
            for (var attempt = 0; attempt <= _settings.WorkflowRetryCount; attempt++)
            {
                var options = new LoadPackageManifestOptions(_context.ContentVersion, _settings.RequestTimeoutSeconds);
                var operation = Package.LoadPackageManifestAsync(options); // 进行中的操作
                yield return operation;
                if (operation.Status == EOperationStatus.Succeeded)
                {
                    Result = FrameworkResult.Success();
                    Report(HotUpdateStage.LoadManifest, 1f, "Package manifest loaded.");
                    yield break;
                }

                GameLog.Warning(Module, $"Manifest attempt {attempt + 1} failed: {operation.Error}", "HU_MANIFEST_RETRY", _context.CorrelationId);
                if (attempt < _settings.WorkflowRetryCount && _settings.RetryDelaySeconds > 0f)
                    yield return new WaitForSecondsRealtime(_settings.RetryDelaySeconds);
            }
            Result = Fail("HU_MANIFEST_FAILED", "Could not load the package manifest after all retries.", true);
        }

        // 依据清单下载缺失文件，已有完整资源时跳过传输。
        private IEnumerator DownloadFiles()
        {
            Report(HotUpdateStage.CreateDownloader, 0f, "Calculating content download.");
            var options = new ResourceDownloaderOptions(_settings.DownloadMaxConcurrency, _settings.DownloadFileRetryCount);
            var downloader = Package.CreateResourceDownloader(options); // 下载器
            // 本地文件已满足清单时不启动空下载任务。
            if (downloader.TotalDownloadCount == 0)
            {
                Result = FrameworkResult.Success();
                Report(HotUpdateStage.DownloadFiles, 1f, "Content is up to date.");
                yield break;
            }

            Report(HotUpdateStage.CreateDownloader, 1f, $"Downloading {downloader.TotalDownloadCount} files.", 0, downloader.TotalDownloadBytes, 0, downloader.TotalDownloadCount);
            downloader.DownloadProgressChanged += OnDownloadProgress;
            // 只在当前下载期间订阅进度和异常，结束后解除回调。
            downloader.DownloadError += OnDownloadError;
            downloader.StartDownload();
            yield return downloader;
            downloader.DownloadProgressChanged -= OnDownloadProgress;
            downloader.DownloadError -= OnDownloadError;

            if (downloader.Status != EOperationStatus.Succeeded)
            {
                Result = Fail("HU_DOWNLOAD_FAILED", downloader.Error, true);
                yield break;
            }

            Result = FrameworkResult.Success();
            Report(HotUpdateStage.DownloadFiles, 1f, "Content download completed.", downloader.TotalDownloadBytes, downloader.TotalDownloadBytes, downloader.TotalDownloadCount, downloader.TotalDownloadCount);
        }

        // 汇总文件和字节进度供界面显示。
        // args 为调用参数。
        private void OnDownloadProgress(DownloadProgressChangedEventArgs args)
        {
            Report(HotUpdateStage.DownloadFiles, args.Progress, "Downloading content.", args.CurrentDownloadBytes, args.TotalDownloadBytes, args.CurrentDownloadCount, args.TotalDownloadCount);
        }

        // 记录下载失败的文件与原因。
        // args 为调用参数。
        private void OnDownloadError(DownloadErrorEventArgs args)
        {
            GameLog.Warning(Module, $"Download failed for '{args.FileName}': {args.ErrorInfo}", "HU_FILE_DOWNLOAD_FAILED", _context.CorrelationId);
        }

        // 保存错误结果供启动流程决定是否重试。
        // code（诊断代码）、message（消息内容）、retryable（是否允许重试）。
        private FrameworkResult Fail(string code, string message, bool retryable)
        {
            return FrameworkResult.Failure(new FrameworkError(code, message, Module, retryable));
        }

        // 汇报当前资源阶段和进度。
        // stage（热更新阶段）、progress（当前进度）、message（消息内容）、downloadedBytes（已下载字节数）。
        // totalBytes（字节总量）、downloadedFiles（已下载文件数）、totalFiles（文件总数）。
        private void Report(HotUpdateStage stage, float progress, string message, long downloadedBytes = 0, long totalBytes = 0, int downloadedFiles = 0, int totalFiles = 0)
        {
            _report?.Invoke(new HotUpdateProgress(stage, progress, message, downloadedBytes, totalBytes, downloadedFiles, totalFiles));
        }

        // 组合托管地址、平台目录与应用版本。
        // host 为资源服务器地址。
        private string BuildRemoteRoot(string host)
        {
            var root = (host ?? string.Empty).Trim().TrimEnd('/'); // 补丁地址前缀
            if (!_settings.AppendPlatformAndVersion)
                return root;
            return $"{root}/{GetPlatformFolder()}/{_settings.AppVersion}";
        }

        // 将 Unity 平台映射为补丁目录名称。
        private static string GetPlatformFolder()
        {
            // 将运行平台映射到发布目录使用的名称。
            switch (Application.platform)
            {
                case RuntimePlatform.Android:
                    return "Android";
                case RuntimePlatform.IPhonePlayer:
                    return "IPhone";
                case RuntimePlatform.WebGLPlayer:
                    return "WebGL";
                case RuntimePlatform.OSXPlayer:
                    return "MacOS";
                case RuntimePlatform.LinuxPlayer:
                    return "Linux";
                default:
                    return "PC";
            }
        }

        // 为加载器提供远端资源地址。
        private sealed class HavenRemoteService : IRemoteService
        {
            private readonly string _primary; // 首选来源
            private readonly string _fallback; // 备用来源

            // 记录主站和备用站的资源根路径。
            // primary（首选来源）、fallback（备用来源）。
            public HavenRemoteService(string primary, string fallback)
            {
                _primary = primary;
                _fallback = string.IsNullOrWhiteSpace(fallback) ? primary : fallback;
            }

            // 按请求文件名拼接下载位置。
            // fileName 为文件名。
            public IReadOnlyList<string> GetRemoteUrls(string fileName)
            {
                if (string.Equals(_primary, _fallback, StringComparison.OrdinalIgnoreCase))
                    return new[] { $"{_primary}/{fileName}" };
                return new[]
                {
                    $"{_primary}/{fileName}",
                    $"{_fallback}/{fileName}"
                };
            }
        }
    }
}
