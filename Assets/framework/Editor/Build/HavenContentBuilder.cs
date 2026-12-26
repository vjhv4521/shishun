using System;
using System.IO;
using System.Security.Cryptography;
using Haven.Framework.HotUpdate;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using YooAsset;
using YooAsset.Editor;

namespace Haven.Framework.Editor
{
    // 生成资源包并把可下载内容发布到补丁目录。
    public static class HavenContentBuilder
    {
        private const string PackageName = "DefaultPackage"; // 资源包名称
        private const string HotUpdateSettingsPath = "Assets/Resources/HavenHotUpdateSettings.asset"; // 热更新配置路径
        private const string HotUpdateDemoBadgePath = "Assets/Hotfix/Content/HotUpdateDemo/HotUpdateDemoBadge.png"; // 补丁演示标记路径

        // 构建并发布当前资源版本。
        [MenuItem("Haven/Content/1. Build Current Assets and Publish Locally")]
        public static void BuildCurrentAssetsAndPublish()
        {
            BuildAndPublish(EBundledCopyOption.None, ResolvePackageVersion(), true);
        }

        // 先编译热更程序集，再发布与代码对应的内容。
        [MenuItem("Haven/Content/2. Compile Hotfix and Publish Locally")]
        public static void CompileHotfixAndPublish()
        {
            EnsureWindowsTarget();
            HavenFrameworkSetup.CompileHotfixOnly();
            BuildAndPublish(EBundledCopyOption.None, ResolvePackageVersion(), true);
        }

        // 为播放器制作随安装包分发的基线资源。
        // publishRemotePointer 表示是否发布远程版本指针。
        public static void BuildBaselineForPlayer(bool publishRemotePointer)
        {
            BuildAndPublish(EBundledCopyOption.ClearAndCopyAll, ResolvePackageVersion(), publishRemotePointer);
        }

        // 发布已有构建产物，避免重新编译。
        // packageVersion 为资源包版本。
        public static void PublishBuiltPackage(string packageVersion)
        {
            if (string.IsNullOrWhiteSpace(packageVersion))
                throw new ArgumentException("A package version is required before publishing.", nameof(packageVersion));

            var projectRoot = Directory.GetParent(Application.dataPath)?.FullName
                              ?? throw new InvalidOperationException("Could not resolve the Unity project root.");
            var settings = AssetDatabase.LoadAssetAtPath<HotUpdateSettings>(HotUpdateSettingsPath)
                           ?? throw new FileNotFoundException("Haven hot-update settings are missing.", HotUpdateSettingsPath);
            var packageDirectory = Path.Combine(
                projectRoot,
                "Build",
                "YooAssetBuild",
                BuildTarget.StandaloneWindows64.ToString(),
                PackageName,
                packageVersion);
            ValidateHotUpdateDemoContent(packageDirectory, packageVersion);
            var publishDirectory = Path.Combine(projectRoot, "Build", "LocalServer", "patches", "PC", settings.AppVersion); // 发布目录
            PublishDirectory(packageDirectory, publishDirectory, projectRoot);
            Debug.Log($"[Haven] YooAsset {packageVersion} published to {publishDirectory} after the player build completed.");
        }

        // Entry point for -executeMethod batch mode. HAVEN_CONTENT_VERSION can override the generated version.
        // 从批处理入口构建当前内容。
        public static void BuildCurrentAssetsAndPublishBatch()
        {
            BuildCurrentAssetsAndPublish();
        }

        // 协调构建后端和发布过程。
        // bundledCopyOption（首包复制方式）、packageVersion（资源包版本）。
        // publishRemotePointer（是否发布远程版本指针）。
        private static void BuildAndPublish(EBundledCopyOption bundledCopyOption, string packageVersion, bool publishRemotePointer)
        {
            EnsureWindowsTarget();
            HavenFrameworkSetup.SetupProject();
            PrepareHotUpdateDemoBadge();

            // AssetBundle building does not require IL2CPP. On machines where only the
            // Windows Mono module is installed, Unity disables content compilation while
            // the project is configured for IL2CPP and reports an opaque configuration error.
            // Temporarily use Mono for content compilation, then restore the player's
            // intended backend so HybridCLR client builds remain IL2CPP builds.
            var namedTarget = NamedBuildTarget.Standalone; // 目标平台
            var previousBackend = PlayerSettings.GetScriptingBackend(namedTarget); // 原脚本后端
            try
            {
                PlayerSettings.SetScriptingBackend(namedTarget, ScriptingImplementation.Mono2x);
                BuildAndPublishWithCurrentBackend(bundledCopyOption, packageVersion, publishRemotePointer);
            }
            finally
            {
                PlayerSettings.SetScriptingBackend(namedTarget, previousBackend);
            }
        }

        // 在当前脚本后端运行打包流程，核对输出后发布。
        // bundledCopyOption（首包复制方式）、packageVersion（资源包版本）。
        // publishRemotePointer（是否发布远程版本指针）。
        private static void BuildAndPublishWithCurrentBackend(EBundledCopyOption bundledCopyOption, string packageVersion, bool publishRemotePointer)
        {

            var projectRoot = Directory.GetParent(Application.dataPath)?.FullName
                              ?? throw new InvalidOperationException("Could not resolve the Unity project root.");
            var settings = AssetDatabase.LoadAssetAtPath<HotUpdateSettings>(HotUpdateSettingsPath)
                           ?? throw new FileNotFoundException("Haven hot-update settings are missing.", HotUpdateSettingsPath);
            var outputRoot = Path.Combine(projectRoot, "Build", "YooAssetBuild").Replace('\\', '/'); // 输出根目录

            // YooAsset 3.0.5's ScriptableBuildPipeline adapter calls an obsolete SBP
            // shader task which is broken by the SBP 2.6.x version bundled with Unity
            // 6.5. The supported legacy adapter produces the same YooAsset manifests
            // and runtime protocol without relying on that incompatible editor task.
            // 将版本、平台、内置资源复制方式交给同一次构建。
            var parameters = new LegacyBuildParameters
            {
                BuildOutputRoot = outputRoot,
                BundledFileRoot = BundleBuilderHelper.GetStreamingAssetsRoot(),
                BuildPipeline = EBuildPipeline.LegacyBuildPipeline.ToString(),
                BuildBundleType = (int)EBundleType.AssetBundle,
                BuildTarget = BuildTarget.StandaloneWindows64,
                PackageName = PackageName,
                PackageVersion = packageVersion,
                PackageNote = "Haven local vertical-slice content",
                EnableSharePackRule = true,
                VerifyBuildingResult = true,
                FileNameStyle = EFileNameStyle.HashName,
                BundledCopyOption = bundledCopyOption,
                BundledCopyParams = string.Empty,
                CompressOption = ECompressOption.LZ4,
                ClearBuildCacheFiles = false,
                UseAssetDependencyDB = true,
                ReplaceAssetPathWithAddress = false
            };

            // 构建成功后才允许发布版本指针，避免客户端发现不完整的资源。
            var result = new LegacyBuildPipeline().Run(parameters, true);
            if (!result.Success)
                throw new InvalidOperationException($"YooAsset build failed in {result.FailedTask}: {result.ErrorInfo}");
            ValidateHotUpdateDemoContent(result.OutputPackageDirectory, packageVersion);

            // 远程指针决定客户端看到的最新版本，制作本地基线时无需发布指针。
            if (publishRemotePointer)
            {
                var publishDirectory = Path.Combine(projectRoot, "Build", "LocalServer", "patches", "PC", settings.AppVersion); // 发布目录
                PublishDirectory(result.OutputPackageDirectory, publishDirectory, projectRoot);
                Debug.Log($"[Haven] YooAsset {packageVersion} published to {publishDirectory}");
            }
            else
            {
                Debug.Log($"[Haven] YooAsset {packageVersion} copied into the player baseline without promoting the remote version pointer.");
            }
            AssetDatabase.Refresh();
        }

        // 准备肉眼可核对的补丁版本标识。
        [MenuItem("Haven/Content/0. Prepare Hot Update Demo Badge")]
        public static void PrepareHotUpdateDemoBadge()
        {
            if (!File.Exists(HotUpdateDemoBadgePath))
                throw new FileNotFoundException("The visible hot-update demo badge is missing.", HotUpdateDemoBadgePath);

            AssetDatabase.ImportAsset(HotUpdateDemoBadgePath, ImportAssetOptions.ForceSynchronousImport);
            // 核对图标导入设置，已有正确配置时无需重复导入。
            var importer = AssetImporter.GetAtPath(HotUpdateDemoBadgePath) as TextureImporter
                           ?? throw new InvalidOperationException("The hot-update demo badge is not a Unity texture asset.");
            var changed = importer.textureType != TextureImporterType.Sprite ||
                          importer.spriteImportMode != SpriteImportMode.Single ||
                          importer.mipmapEnabled ||
                          !importer.alphaIsTransparency ||
                          importer.maxTextureSize != 2048;
            if (!changed)
                return;

            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.mipmapEnabled = false;
            importer.alphaIsTransparency = true;
            importer.maxTextureSize = 2048;
            importer.SaveAndReimport();
        }

        // 核对演示资源与版本声明。
        // packageDirectory（资源包目录）、packageVersion（资源包版本）。
        private static void ValidateHotUpdateDemoContent(string packageDirectory, string packageVersion)
        {
            var reportPath = Path.Combine(packageDirectory, $"DefaultPackage_{packageVersion}.report"); // 报告路径
            if (!File.Exists(reportPath))
                throw new FileNotFoundException("YooAsset build report is missing.", reportPath);
            var report = File.ReadAllText(reportPath); // 构建报告文本
            if (report.IndexOf("Haven.Hotfix.dll", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidDataException("YooAsset report does not contain Haven.Hotfix.dll.");
            if (report.IndexOf("HotUpdateDemoBadge", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidDataException("YooAsset report does not contain the visible hot-update demo badge.");
        }

        // 将构建输出同步到目标目录。
        // sourceDirectory（来源目录）、destinationDirectory（目标目录）、projectRoot（工程根目录）。
        private static void PublishDirectory(string sourceDirectory, string destinationDirectory, string projectRoot)
        {
            var allowedRoot = Path.GetFullPath(Path.Combine(projectRoot, "Build", "LocalServer", "patches")); // 允许的根目录
            var destination = Path.GetFullPath(destinationDirectory); // 目标位置
            if (!destination.StartsWith(allowedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Refusing to publish outside {allowedRoot}.");
            if (!Directory.Exists(sourceDirectory))
                throw new DirectoryNotFoundException($"YooAsset output was not found: {sourceDirectory}");
            var sourceVersion = Path.Combine(sourceDirectory, "DefaultPackage.version"); // 来源版本
            if (!File.Exists(sourceVersion) || string.IsNullOrWhiteSpace(File.ReadAllText(sourceVersion)))
                throw new InvalidDataException("YooAsset did not produce a valid DefaultPackage.version file.");

            Directory.CreateDirectory(destination);
            // 保留构建目录的相对层次，逐个核对需要发布的资源。
            foreach (var sourceFile in Directory.GetFiles(sourceDirectory, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(sourceDirectory, sourceFile); // 相对路径
                if (relativePath.Equals("DefaultPackage.version", StringComparison.OrdinalIgnoreCase) ||
                    relativePath.StartsWith("OutputCache", StringComparison.OrdinalIgnoreCase))
                    continue;

                var targetFile = Path.Combine(destination, relativePath); // 目标文件
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile) ?? destination);
                // 已发布的同名文件必须核对内容，避免旧地址指向不同资源。
                if (File.Exists(targetFile))
                {
                    if (!FilesMatch(sourceFile, targetFile))
                        throw new InvalidDataException($"Refusing to overwrite a published file with different content: {relativePath}");
                    continue;
                }

                // 使用同目录临时文件完成复制，再移动到正式位置，防止下载方读取半份文件。
                var temporaryFile = targetFile + ".staging-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.Copy(sourceFile, temporaryFile);
                    File.Move(temporaryFile, targetFile);
                }
                finally
                {
                    if (File.Exists(temporaryFile))
                        File.Delete(temporaryFile);
                }
            }

            // The version pointer is promoted last; old manifests and hash-named files stay available for rollback.
            var targetVersion = Path.Combine(destination, "DefaultPackage.version"); // 目标版本
            var stagedVersion = targetVersion + ".staging-" + Guid.NewGuid().ToString("N"); // 暂存版本
            try
            {
                File.Copy(sourceVersion, stagedVersion);
                if (File.Exists(targetVersion))
                    File.Replace(stagedVersion, targetVersion, targetVersion + ".previous", true);
                else
                    File.Move(stagedVersion, targetVersion);
            }
            finally
            {
                if (File.Exists(stagedVersion))
                    File.Delete(stagedVersion);
            }
        }

        // 对比源和目标内容，判断是否需要覆盖。
        // left（来源文件路径）、right（目标文件路径）。
        private static bool FilesMatch(string left, string right)
        {
            if (new FileInfo(left).Length != new FileInfo(right).Length)
                return false;
            using var algorithm = SHA256.Create(); // 比对算法
            using var leftStream = File.OpenRead(left); // 源文件流
            var leftHash = algorithm.ComputeHash(leftStream); // 源文件摘要
            using var rightStream = File.OpenRead(right); // 目标文件流
            var rightHash = algorithm.ComputeHash(rightStream); // 目标文件摘要
            // 逐字节比较两份摘要，首次不一致即可判为不同文件。
            for (var index = 0; index < leftHash.Length; index++)
            {
                if (leftHash[index] != rightHash[index])
                    return false;
            }
            return true;
        }

        // 确定本次发布使用的包版本。
        private static string ResolvePackageVersion()
        {
            var supplied = Environment.GetEnvironmentVariable("HAVEN_CONTENT_VERSION"); // 提供的值
            return string.IsNullOrWhiteSpace(supplied)
                ? $"{Application.version}-{DateTime.UtcNow:yyyyMMddHHmmssfff}"
                : supplied.Trim();
        }

        // 拒绝为错误平台生成 Windows 补丁。
        private static void EnsureWindowsTarget()
        {
            if (EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64)
                return;
            if (!EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64))
                throw new InvalidOperationException("Could not switch the active build target to Windows x64.");
        }
    }
}
