using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Haven.Framework.HotUpdate;
using HybridCLR.Editor;
using HybridCLR.Editor.Commands;
using HybridCLR.Editor.Installer;
using HybridCLR.Editor.Settings;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Player;
using UnityEditorInternal;
using UnityEngine;
using YooAsset.Editor;

namespace Haven.Framework.Editor
{
    // 统一准备框架、HybridCLR 与 YooAsset 的工程配置。
    public static class HavenFrameworkSetup
    {
        private const string HotfixAsmdefPath = "Assets/Hotfix/Haven.Hotfix.asmdef"; // 热更程序集定义路径
        private const string GeneratedPath = "Assets/Hotfix/Generated"; // 生成物目录
        private const string ContentPath = "Assets/Hotfix/Content"; // 业务资源目录
        private const string ResourcesPath = "Assets/Resources"; // 内置资源目录
        private const string SettingsAssetPath = ResourcesPath + "/HavenHotUpdateSettings.asset"; // 设置文件路径
        private const string PackageName = "DefaultPackage"; // 资源包名称

        // 建立目录并写入框架所需的项目设置。
        [MenuItem("Haven/Framework/1. Setup Project")]
        public static void SetupProject()
        {
            EnsureFolders();
            EnsureRuntimeSettings();
            ConfigureHybridClr();
            ConfigureYooAssetCollectors();
            ConfigurePlayerSettings();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[Haven] Framework project setup completed.");
        }

        // 安装当前项目所需的热更运行库。
        [MenuItem("Haven/Framework/2. Install HybridCLR Runtime")]
        public static void InstallHybridClrRuntime()
        {
            SetupProject();
            var installer = new InstallerController(); // 安装器
            if (installer.HasInstalledHybridCLR())
            {
                Debug.Log("[Haven] HybridCLR runtime is already installed.");
                return;
            }
            installer.InstallDefaultHybridCLR();
            Debug.Log("[Haven] HybridCLR runtime installation completed.");
        }

        // 生成裁剪及桥接依赖并准备加载用程序集。
        [MenuItem("Haven/Framework/3. Generate All and Prepare DLL Assets")]
        public static void GenerateAllAndPrepareAssets()
        {
            SetupProject();
            var installer = new InstallerController(); // 安装器
            if (!installer.HasInstalledHybridCLR())
                throw new InvalidOperationException("HybridCLR is not installed. Run Haven/Framework/2. Install HybridCLR Runtime first.");

            var target = EditorUserBuildSettings.activeBuildTarget;
            var isStandalone = BuildPipeline.GetBuildTargetGroup(target) == BuildTargetGroup.Standalone;
            var previousSubtarget = EditorUserBuildSettings.standaloneBuildSubtarget;
            try
            {
                // HybridCLR's stripped-AOT step internally invokes BuildPlayer and inherits
                // this global editor setting. A previous server build can leave it on Server,
                // which then incorrectly requires the optional Dedicated Server module even
                // when generating DLLs for the regular Windows Host/client build.
                if (isStandalone)
                    EditorUserBuildSettings.standaloneBuildSubtarget = StandaloneBuildSubtarget.Player;

                GenerateAllForPlayer(target);
                CopyGeneratedAssemblies(includeAotMetadata: true);
                Debug.Log("[Haven] HybridCLR generation and DLL asset preparation completed.");
            }
            finally
            {
                if (isStandalone)
                    EditorUserBuildSettings.standaloneBuildSubtarget = previousSubtarget;
            }
        }

        // 仅刷新业务程序集，适合基础层没有变化的情形。
        [MenuItem("Haven/Framework/Compile Hotfix DLL Only")]
        public static void CompileHotfixOnly()
        {
            SetupProject();
            CompilePlayerDlls(EditorUserBuildSettings.activeBuildTarget, EditorUserBuildSettings.development);
            CopyGeneratedAssemblies(includeAotMetadata: false);
            Debug.Log("[Haven] Hotfix DLL compilation completed.");
        }

        private static void GenerateAllForPlayer(BuildTarget target)
        {
            // HybridCLR 6.x compiles StripAOTDllCommand with UNITY_SERVER when the
            // currently selected Unity 6 platform profile is Server. In that case its
            // BuildPlayerOptions unconditionally requests StandaloneBuildSubtarget.Server,
            // even after EditorUserBuildSettings has been switched back to Player.
            // Run the official generation stages in the same order, replacing only the
            // two build stages that need an explicit Player subtarget.
            CompilePlayerDlls(target, EditorUserBuildSettings.development);
            Il2CppDefGeneratorCommand.GenerateIl2CppDef();
            LinkGeneratorCommand.GenerateLinkXml(target);
            GenerateStrippedAotDllsForPlayer(target);
            MethodBridgeGeneratorCommand.GenerateMethodBridgeAndReversePInvokeWrapper(target);
            AOTReferenceGeneratorCommand.GenerateAOTGenericReference(target);
        }

        private static void CompilePlayerDlls(BuildTarget target, bool developmentBuild)
        {
            var outputDirectory = SettingsUtil.GetHotUpdateDllsOutputDirByTarget(target);
            Directory.CreateDirectory(outputDirectory);
            PlayerBuildInterface.CompilePlayerScripts(
                new ScriptCompilationSettings
                {
                    group = BuildPipeline.GetBuildTargetGroup(target),
                    target = target,
                    subtarget = IsStandaloneTarget(target) ? (int)StandaloneBuildSubtarget.Player : 0,
                    options = developmentBuild
                        ? ScriptCompilationOptions.DevelopmentBuild
                        : ScriptCompilationOptions.None
                },
                outputDirectory);
            Debug.Log($"[Haven] Player hotfix DLL compilation completed: target={target}, output={outputDirectory}");
        }

        private static void GenerateStrippedAotDllsForPlayer(BuildTarget target)
        {
            var outputDirectory = $"{SettingsUtil.HybridCLRDataDir}/StrippedAOTDllsTempProj/{target}";
            BashUtil.RemoveDir(outputDirectory);

            var buildOptions = BuildOptions.CleanBuildCache;
            var development = EditorUserBuildSettings.development;
            if (development)
                buildOptions |= BuildOptions.Development;
            if (EditorUserBuildSettings.allowDebugging && development)
                buildOptions |= BuildOptions.AllowDebugging;
            if (EditorUserBuildSettings.connectProfiler && development)
                buildOptions |= BuildOptions.ConnectWithProfiler;
            if (EditorUserBuildSettings.buildWithDeepProfilingSupport && development)
                buildOptions |= BuildOptions.EnableDeepProfilingSupport;

            var previousBuildScriptsOnly = EditorUserBuildSettings.buildScriptsOnly;
            var previousBuildLocation = EditorUserBuildSettings.GetBuildLocation(target);
#if UNITY_EDITOR_WIN
            var previousCreateSolution = UnityEditor.WindowsStandalone.UserBuildSettings.createSolution;
#endif
            try
            {
                SetMethodBridgeDevelopmentCheckDisabled(true);
                EditorUserBuildSettings.buildScriptsOnly = true;
                var location = GetStrippedAotBuildLocation(outputDirectory, target);
                EditorUserBuildSettings.SetBuildLocation(target, location);
#if UNITY_EDITOR_WIN
                if (IsWindowsStandaloneTarget(target))
                    UnityEditor.WindowsStandalone.UserBuildSettings.createSolution = true;
#endif
                Debug.Log($"[Haven] Generating stripped AOT DLLs for Player: target={target}, options={buildOptions}");
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray(),
                    locationPathName = location,
                    options = buildOptions,
                    target = target,
                    targetGroup = BuildPipeline.GetBuildTargetGroup(target),
                    subtarget = IsStandaloneTarget(target) ? (int)StandaloneBuildSubtarget.Player : 0
                });
                if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
                {
                    throw new BuildFailedException(
                        $"Generate stripped AOT DLLs for Player failed: {report.summary.result}, errors={report.summary.totalErrors}.");
                }
            }
            finally
            {
                SetMethodBridgeDevelopmentCheckDisabled(false);
                EditorUserBuildSettings.buildScriptsOnly = previousBuildScriptsOnly;
                EditorUserBuildSettings.SetBuildLocation(target, previousBuildLocation);
#if UNITY_EDITOR_WIN
                if (IsWindowsStandaloneTarget(target))
                    UnityEditor.WindowsStandalone.UserBuildSettings.createSolution = previousCreateSolution;
#endif
            }

            Debug.Log($"[Haven] Stripped AOT DLL generation completed: target={target}, output={outputDirectory}");
        }

        private static string GetStrippedAotBuildLocation(string outputDirectory, BuildTarget target)
        {
            return target switch
            {
                BuildTarget.StandaloneWindows or BuildTarget.StandaloneWindows64 =>
                    $"{outputDirectory}/{PlayerSettings.productName}.exe",
                BuildTarget.StandaloneLinux64 => $"{outputDirectory}/{PlayerSettings.productName}",
                _ => outputDirectory
            };
        }

        private static bool IsWindowsStandaloneTarget(BuildTarget target)
        {
            return target == BuildTarget.StandaloneWindows || target == BuildTarget.StandaloneWindows64;
        }

        private static bool IsStandaloneTarget(BuildTarget target)
        {
            return BuildPipeline.GetBuildTargetGroup(target) == BuildTargetGroup.Standalone;
        }

        private static void SetMethodBridgeDevelopmentCheckDisabled(bool disabled)
        {
            // HybridCLR exposes this switch through an internal class, so it cannot
            // be referenced directly from the project's editor assembly.
            var checkSettingsType = typeof(PrebuildCommand).Assembly.GetType(
                "HybridCLR.Editor.BuildProcessors.CheckSettings", throwOnError: true);
            var property = checkSettingsType.GetProperty(
                "DisableMethodBridgeDevelopmentFlagChecking",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (property == null)
                throw new MissingMemberException(checkSettingsType.FullName, "DisableMethodBridgeDevelopmentFlagChecking");
            property.SetValue(null, disabled);
        }

        // 汇总配置缺口，阻止带有缺失依赖的发布。
        [MenuItem("Haven/Framework/Validate Project")]
        public static void ValidateProject()
        {
            var errors = CollectValidationErrors();
            if (errors.Count == 0)
            {
                Debug.Log("[Haven] Framework validation passed.");
                return;
            }

            // 逐条输出配置缺口，便于集中修复。
            foreach (var error in errors)
                Debug.LogError("[Haven] " + error);
            throw new InvalidOperationException($"Haven framework validation failed with {errors.Count} error(s).");
        }

        // Entry points for -executeMethod batch mode.
        // 从批处理入口初始化工程。
        public static void SetupProjectBatch()
        {
            SetupProject();
            ValidateProject();
        }

        // 按安装依赖与初始化的顺序执行配置。
        public static void InstallAndSetupBatch()
        {
            InstallHybridClrRuntime();
            ValidateProject();
        }

        // 集中创建框架约定的资源目录。
        private static void EnsureFolders()
        {
            EnsureFolder(ResourcesPath);
            EnsureFolder(GeneratedPath);
            EnsureFolder(ContentPath);
        }

        // 逐级补齐指定路径。
        // assetPath 为工程资源路径。
        private static void EnsureFolder(string assetPath)
        {
            var parts = assetPath.Split('/'); // 拆分字段
            var current = parts[0];
            // 从已有根目录向下逐层建立资源文件夹。
            for (var index = 1; index < parts.Length; index++)
            {
                var next = current + "/" + parts[index];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, parts[index]);
                current = next;
            }
        }

        // 准备启动时从资源目录读取的设置。
        private static void EnsureRuntimeSettings()
        {
            var asset = AssetDatabase.LoadAssetAtPath<HotUpdateSettings>(SettingsAssetPath); // 资源对象
            if (!asset)
            {
                asset = ScriptableObject.CreateInstance<HotUpdateSettings>();
                AssetDatabase.CreateAsset(asset, SettingsAssetPath);
            }
            var metadata = MergeDistinct(asset.AotMetadataLocations, new[] { "UnityEngine.JSONSerializeModule.dll" }); // 元数据
            var serialized = new SerializedObject(asset); // 序列化对象
            var locations = serialized.FindProperty("aotMetadataLocations"); // 资源位置列表
            locations.arraySize = metadata.Length;
            // 为每个基础程序集设置对应的元数据位置。
            for (var index = 0; index < metadata.Length; index++) locations.GetArrayElementAtIndex(index).stringValue = metadata[index];
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(asset);
        }

        // 登记可热更程序集和生成选项。
        private static void ConfigureHybridClr()
        {
            var asmdef = AssetDatabase.LoadAssetAtPath<AssemblyDefinitionAsset>(HotfixAsmdefPath); // 程序集定义
            if (!asmdef)
                throw new FileNotFoundException("Hotfix asmdef not found.", HotfixAsmdefPath);

            var settings = HybridCLRSettings.Instance;
            settings.enable = true;
            settings.hybridclrRepoURL = "https://github.com/focus-creative-games/hybridclr";
            settings.il2cppPlusRepoURL = "https://github.com/focus-creative-games/il2cpp_plus";
            settings.hotUpdateAssemblyDefinitions = new[] { asmdef };
            settings.preserveHotUpdateAssemblies = Array.Empty<string>();
            settings.patchAOTAssemblies = MergeDistinct(
                settings.patchAOTAssemblies,
                new[] { "mscorlib", "System", "System.Core", "Haven.Framework", "UnityEngine.JSONSerializeModule" });
            HybridCLRSettings.Save();
        }

        // 配置业务资源和程序集的收集路径。
        private static void ConfigureYooAssetCollectors()
        {
            var setting = BundleCollectorSettingData.Setting; // 设置项
            var package = setting.Packages.FirstOrDefault(item => item.PackageName == PackageName)
                          ?? BundleCollectorSettingData.CreatePackage(PackageName);
            package.EnableAddressable = true;
            package.SupportExtensionless = true;

            var hotfixGroup = package.Groups.FirstOrDefault(item => item.GroupName == "HotUpdate")
                              ?? BundleCollectorSettingData.CreateGroup(package, "HotUpdate");
            hotfixGroup.AssetTags = "hotupdate";
            UpsertCollector(hotfixGroup, GeneratedPath, nameof(AddressByFileName), nameof(PackRawFile), "hotupdate");

            var contentGroup = package.Groups.FirstOrDefault(item => item.GroupName == "Content")
                               ?? BundleCollectorSettingData.CreateGroup(package, "Content");
            contentGroup.AssetTags = "content";
            UpsertCollector(contentGroup, ContentPath, nameof(AddressByFileName), nameof(PackDirectory), "content");

            BundleCollectorSettingData.ModifyPackage(package);
            BundleCollectorSettingData.SaveFile();
        }

        // 按已有规则更新或新增收集器。
        // group（收集分组）、collectPath（资源收集路径）、addressRule（寻址规则）、packRule（分包规则）。
        // tags（资源标记）。
        private static void UpsertCollector(BundleCollectorGroup group, string collectPath, string addressRule, string packRule, string tags)
        {
            var collector = group.Collectors.FirstOrDefault(item => item.CollectPath == collectPath); // 资源收集器
            // 只有尚未登记的收集路径才创建新规则。
            if (collector == null)
            {
                collector = new BundleCollector();
                BundleCollectorSettingData.CreateCollector(group, collector);
            }

            collector.CollectPath = collectPath;
            collector.CollectorGUID = AssetDatabase.AssetPathToGUID(collectPath);
            collector.CollectorType = ECollectorType.MainAssetCollector;
            collector.AddressRuleName = addressRule;
            collector.PackRuleName = packRule;
            collector.FilterRuleName = nameof(CollectAll);
            collector.AssetTags = tags;
            BundleCollectorSettingData.ModifyCollector(group, collector);
        }

        // 设置目标平台所需的脚本后端等选项。
        private static void ConfigurePlayerSettings()
        {
            var group = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget); // 收集分组
            var namedTarget = NamedBuildTarget.FromBuildTargetGroup(group); // 目标平台
            PlayerSettings.SetScriptingBackend(namedTarget, ScriptingImplementation.IL2CPP);
            // HybridCLR requires the full .NET Framework profile on Unity 2021+.
            PlayerSettings.SetApiCompatibilityLevel(namedTarget, ApiCompatibilityLevel.NET_Unity_4_8);
        }

        // 分别准备热更代码与基础程序集的补充元数据。
        // includeAotMetadata 表示是否包含基础程序集元数据。
        private static void CopyGeneratedAssemblies(bool includeAotMetadata)
        {
            EnsureFolders();
            var target = EditorUserBuildSettings.activeBuildTarget;
            var hotfixSource = SettingsUtil.GetHotUpdateDllsOutputDirByTarget(target); // 热更来源
            // 复制热更程序集到业务加载目录。
            foreach (var assemblyName in SettingsUtil.HotUpdateAssemblyNamesExcludePreserved)
                CopyAssembly(hotfixSource, assemblyName, required: true);

            // 仅生成完整基础依赖时复制补充元数据，单独刷新热更代码无需重复处理。
            if (includeAotMetadata)
            {
                var aotSource = SettingsUtil.GetAssembliesPostIl2CppStripDir(target); // 基础程序集来源
                // 复制基础程序集供运行时补充元数据。
                foreach (var assemblyName in SettingsUtil.AOTAssemblyNames)
                    CopyAssembly(aotSource, assemblyName, required: true);
            }

            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
        }

        // 把程序集复制为可被资源系统收集的二进制资源。
        // sourceDirectory（来源目录）、assemblyName（程序集名称）、required（文件缺失时是否中止复制）。
        private static void CopyAssembly(string sourceDirectory, string assemblyName, bool required)
        {
            var source = Path.Combine(sourceDirectory, assemblyName + ".dll");
            if (!File.Exists(source))
            {
                if (required)
                    throw new FileNotFoundException($"Generated assembly not found: {source}", source);
                return;
            }

            var destination = Path.Combine(GeneratedPath, assemblyName + ".dll.bytes"); // 目标位置
            File.Copy(source, destination, true);
        }

        // 收集所有可定位的配置错误，便于一次修正。
        private static List<string> CollectValidationErrors()
        {
            var errors = new List<string>();
            if (!AssetDatabase.LoadAssetAtPath<AssemblyDefinitionAsset>(HotfixAsmdefPath))
                errors.Add("Missing Haven.Hotfix.asmdef.");
            if (!AssetDatabase.LoadAssetAtPath<HotUpdateSettings>(SettingsAssetPath))
                errors.Add("Missing Assets/Resources/HavenHotUpdateSettings.asset.");

            var hybridSettings = HybridCLRSettings.Instance; // 热更工具配置
            if (!hybridSettings.enable)
                errors.Add("HybridCLR is disabled.");
            if (hybridSettings.hotUpdateAssemblyDefinitions == null ||
                !hybridSettings.hotUpdateAssemblyDefinitions.Any(item => item && item.name == "Haven.Hotfix"))
                errors.Add("Haven.Hotfix is not registered as a hot update assembly.");

            var group = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget); // 收集分组
            var namedTarget = NamedBuildTarget.FromBuildTargetGroup(group); // 目标平台
            if (PlayerSettings.GetScriptingBackend(namedTarget) != ScriptingImplementation.IL2CPP)
                errors.Add("Active build target is not configured for IL2CPP.");

            try
            {
                var package = BundleCollectorSettingData.Setting.GetPackage(PackageName); // 资源包
                if (!package.EnableAddressable)
                    errors.Add("YooAsset DefaultPackage addressable locations are disabled.");
                if (!package.Groups.SelectMany(item => item.Collectors).Any(item => item.CollectPath == GeneratedPath && item.PackRuleName == nameof(PackRawFile)))
                    errors.Add("YooAsset raw-file collector for generated DLLs is missing.");
            }
            // 把读取配置的异常并入校验结果。
            catch (Exception exception)
            {
                errors.Add("YooAsset collector configuration is invalid: " + exception.Message);
            }

            return errors;
        }

        // 合并既有和必需配置项并去重。
        // current（当前值）、required（文件缺失时是否中止复制）。
        private static string[] MergeDistinct(IEnumerable<string> current, IEnumerable<string> required)
        {
            return (current ?? Array.Empty<string>())
                .Concat(required ?? Array.Empty<string>())
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
    }
}
