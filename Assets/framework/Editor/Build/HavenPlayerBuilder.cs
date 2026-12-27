using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using HybridCLR.Editor;
using Haven.Framework.HotUpdate;
using Haven.Networking;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Haven.Framework.Editor
{
    // 管理不同运行角色的 Windows 构建选项和输出。
    public static class HavenPlayerBuilder
    {
        // 区分离线随包内容与在线托管内容。
        private enum ClientContentMode
        {
            None, // 未选择
            Offline, // 本地离线模式
            Hosted // 远程托管模式
        }

        // 生成专用服务器程序。
        [MenuItem("Haven/Build/Windows Dedicated Server")]
        public static void BuildWindowsDedicatedServer()
        {
            PrepareScene();
            BuildWindows(
                "Build/WindowsServer/HavenServer.exe",
                StandaloneBuildSubtarget.Server,
                ScriptingImplementation.Mono2x,
                BuildOptions.Development,
                ClientContentMode.None);
        }

        // 构建无图形界面的服务器版本。
        [MenuItem("Haven/Build/Windows Headless Server (module fallback)")]
        public static void BuildWindowsHeadlessServer()
        {
            PrepareScene();
            BuildWindows(
                "Build/WindowsServerFallback/HavenServer.exe",
                StandaloneBuildSubtarget.Player,
                ScriptingImplementation.Mono2x,
                BuildOptions.Development,
                ClientContentMode.None);
        }

        // 为本地演示生成离线客户端。
        [MenuItem("Haven/Build/Windows Client Offline (HybridCLR)")]
        public static void BuildWindowsOfflineClient()
        {
            BuildWindowsClient(ClientContentMode.Offline);
        }

        // 生成从补丁服务获取内容的客户端。
        [MenuItem("Haven/Build/Windows Client Hosted (HybridCLR)")]
        public static void BuildWindowsHostedClient()
        {
            ValidateHostedReleaseEnvironment();
            BuildWindowsClient(ClientContentMode.Hosted);
        }

        // 以默认设置构建 Windows 客户端。
        public static void BuildWindowsClient()
        {
            BuildWindowsOfflineClient();
        }

        // 按资源模式准备首包和运行配置。
        // mode 为工作模式。
        private static void BuildWindowsClient(ClientContentMode mode)
        {
            PrepareScene();
            HavenFrameworkSetup.GenerateAllAndPrepareAssets();
            // Keep the remote pointer unchanged until the corresponding player has
            // actually been created. A failed Hosted build must never become the
            // version advertised by the gateway.
            HavenContentBuilder.BuildBaselineForPlayer(false);
            BuildWindows(
                "Build/WindowsClient/HavenClient.exe",
                StandaloneBuildSubtarget.Player,
                ScriptingImplementation.IL2CPP,
                BuildOptions.Development | BuildOptions.AllowDebugging,
                mode);
            if (mode == ClientContentMode.Hosted)
            {
                HavenContentBuilder.PublishBuiltPackage(
                    Environment.GetEnvironmentVariable("HAVEN_CONTENT_VERSION")?.Trim());
            }
        }

        // Entry points for -executeMethod batch mode.
        // 批处理构建专用服务器。
        public static void BuildWindowsDedicatedServerBatch() => BuildWindowsDedicatedServer();
        // 批处理构建无界面服务端。
        public static void BuildWindowsHeadlessServerBatch() => BuildWindowsHeadlessServer();
        // 批处理构建默认客户端。
        public static void BuildWindowsClientBatch() => BuildWindowsOfflineClient();
        // 批处理构建托管客户端。
        public static void BuildWindowsHostedClientBatch() => BuildWindowsHostedClient();

        // 确保入口场景及依赖已准备好。
        private static void PrepareScene()
        {
            if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(HavenNetworkSetup.ScenePath))
                HavenNetworkSetup.CreateOrRefreshDemo();
            HavenNetworkSetup.ValidateDemo();
        }

        // 设置目标及构建参数，检查构建结果并恢复临时选项。
        // location（程序输出位置）、subtarget（构建子目标）、backend（脚本后端）、options（操作选项）。
        // clientMode（客户端资源模式）。
        private static void BuildWindows(
            string location,
            StandaloneBuildSubtarget subtarget,
            ScriptingImplementation backend,
            BuildOptions options,
            ClientContentMode clientMode)
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64 &&
                !EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64))
                throw new InvalidOperationException("Could not switch the active build target to Windows x64.");

            var namedTarget = NamedBuildTarget.Standalone; // 目标平台
            var previousBackend = PlayerSettings.GetScriptingBackend(namedTarget); // 原脚本后端
            var previousHybridClrEnabled = SettingsUtil.Enable; // 原热更开关
            var previousSubtarget = EditorUserBuildSettings.standaloneBuildSubtarget;
            var windowsPlatformName = BuildPipeline.GetBuildTargetName(BuildTarget.StandaloneWindows64); // Windows平台名
            var previousCreateSolution = EditorUserBuildSettings.GetPlatformSettings(windowsPlatformName, "CreateSolution"); // 原解决方案生成设置
            var hotUpdateSettings = AssetDatabase.LoadAssetAtPath<HotUpdateSettings>("Assets/Resources/HavenHotUpdateSettings.asset"); // 热更配置
            var networkSettings = AssetDatabase.LoadAssetAtPath<HavenNetworkSettings>("Assets/Resources/HavenNetworkSettings.asset"); // 网络设置
            if (clientMode != ClientContentMode.None && !hotUpdateSettings)
                throw new FileNotFoundException("Haven hot-update settings are missing.", "Assets/Resources/HavenHotUpdateSettings.asset");
            if (clientMode == ClientContentMode.Hosted && !networkSettings)
                throw new FileNotFoundException("Haven network settings are missing.", "Assets/Resources/HavenNetworkSettings.asset");
            var serializedHotUpdateSettings = hotUpdateSettings ? new SerializedObject(hotUpdateSettings) : null; // 热更序列化设置
            var serializedNetworkSettings = networkSettings ? new SerializedObject(networkSettings) : null; // 联机序列化设置
            var playModeProperty = serializedHotUpdateSettings?.FindProperty("playMode"); // 运行模式字段
            var primaryHostProperty = serializedHotUpdateSettings?.FindProperty("primaryHost"); // 主站地址字段
            var fallbackHostProperty = serializedHotUpdateSettings?.FindProperty("fallbackHost"); // 备用地址字段
            var defaultGameHostProperty = serializedNetworkSettings?.FindProperty("defaultHost"); // 默认游戏主机字段
            var previousPlayMode = playModeProperty?.enumValueIndex ?? -1; // 之前的运行模式
            var previousPrimaryHost = primaryHostProperty?.stringValue; // 原主站地址
            var previousFallbackHost = fallbackHostProperty?.stringValue; // 原备用地址
            var previousGameHost = defaultGameHostProperty?.stringValue; // 原游戏主机
            var buildPatchHost = clientMode == ClientContentMode.Hosted
                ? Environment.GetEnvironmentVariable("HAVEN_PATCH_BASE_URL")?.Trim().TrimEnd('/')
                : null;
            var buildGameHost = clientMode == ClientContentMode.Hosted
                ? Environment.GetEnvironmentVariable("HAVEN_GAME_SERVER_HOST")?.Trim()
                : null;
            try
            {
                // The authoritative server contains only AOT code and must not be
                // rewritten to IL2CPP by HybridCLR's client-side build processor.
                EditorUserBuildSettings.standaloneBuildSubtarget = subtarget;
                SettingsUtil.Enable = backend == ScriptingImplementation.IL2CPP;
                PlayerSettings.SetScriptingBackend(namedTarget, backend);
                // Unity 6 remembers "Create Visual Studio Solution" as a per-platform
                // editor preference. Batch builds must override it or BuildPlayer can
                // report success while producing a C++ solution instead of the requested
                // Windows executable.
                EditorUserBuildSettings.SetPlatformSettings(windowsPlatformName, "CreateSolution", "false");
                if (clientMode != ClientContentMode.None && playModeProperty != null)
                {
                    // 托管客户端在打包期间使用本次发布指定的地址。
                    if (clientMode == ClientContentMode.Hosted)
                    {
                        playModeProperty.enumValueIndex = (int)HotUpdatePlayMode.Host;
                        primaryHostProperty.stringValue = buildPatchHost;
                        fallbackHostProperty.stringValue = buildPatchHost;
                        defaultGameHostProperty.stringValue = buildGameHost;
                        serializedNetworkSettings.ApplyModifiedPropertiesWithoutUndo();
                        Debug.Log($"[Haven] Hosted client endpoints: patches={buildPatchHost}, game={buildGameHost}:{networkSettings.Port}");
                    }
                    else
                    {
                        playModeProperty.enumValueIndex = (int)HotUpdatePlayMode.Offline;
                        Debug.Log("[Haven] Building a self-contained Offline client from the bundled baseline.");
                    }
                    serializedHotUpdateSettings.ApplyModifiedPropertiesWithoutUndo();
                    AssetDatabase.SaveAssets();
                }
                // 服务端固定使用网络与世界场景，客户端则遵循编辑器启用的场景列表。
                var scenes = clientMode == ClientContentMode.None
                    ? new[] { HavenNetworkSetup.ScenePath, HavenNetworkSetup.WorldScenePath }
                    : EditorBuildSettings.scenes.Where(item => item.enabled).Select(item => item.path).ToArray();
                if (scenes.Length == 0)
                    throw new InvalidOperationException("No enabled build scenes were found.");

                var fullLocation = Path.GetFullPath(location); // 完整资源定位
                Directory.CreateDirectory(Path.GetDirectoryName(fullLocation) ?? throw new InvalidOperationException("Invalid build output path."));
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = scenes,
                    locationPathName = fullLocation,
                    target = BuildTarget.StandaloneWindows64,
                    targetGroup = BuildTargetGroup.Standalone,
                    subtarget = (int)subtarget,
                    // 服务端专用宏只作用于本次构建，避免影响下一轮客户端打包。
                    extraScriptingDefines = clientMode == ClientContentMode.None && subtarget == StandaloneBuildSubtarget.Player
                        ? new[] { "HAVEN_SERVER_BUILD" }
                        : Array.Empty<string>(),
                    options = options
                });

                if (report.summary.result != BuildResult.Succeeded)
                    throw new BuildFailedException($"Haven {subtarget} build failed: {report.summary.result}, errors={report.summary.totalErrors}.");
                if (!File.Exists(fullLocation))
                    throw new BuildFailedException(
                        $"Haven {subtarget} build reported success but did not create the requested executable: {fullLocation}");
                Debug.Log($"[Haven] {subtarget} build completed: {fullLocation}");
            }
            finally
            {
                // 构建结束还原编辑器原先的运行模式和地址，避免污染下一次构建。
                if (previousPlayMode >= 0 && playModeProperty != null)
                {
                    playModeProperty.enumValueIndex = previousPlayMode;
                    if (primaryHostProperty != null)
                        primaryHostProperty.stringValue = previousPrimaryHost;
                    if (fallbackHostProperty != null)
                        fallbackHostProperty.stringValue = previousFallbackHost;
                    serializedHotUpdateSettings.ApplyModifiedPropertiesWithoutUndo();
                }
                if (defaultGameHostProperty != null && previousGameHost != null)
                {
                    defaultGameHostProperty.stringValue = previousGameHost;
                    serializedNetworkSettings.ApplyModifiedPropertiesWithoutUndo();
                }
                AssetDatabase.SaveAssets();
                EditorUserBuildSettings.SetPlatformSettings(windowsPlatformName, "CreateSolution", previousCreateSolution);
                EditorUserBuildSettings.standaloneBuildSubtarget = previousSubtarget;
                PlayerSettings.SetScriptingBackend(namedTarget, previousBackend);
                SettingsUtil.Enable = previousHybridClrEnabled;
            }
        }

        // 核对发布所需的版本、补丁地址和服务主机。
        private static void ValidateHostedReleaseEnvironment()
        {
            var contentVersion = Environment.GetEnvironmentVariable("HAVEN_CONTENT_VERSION")?.Trim(); // 内容版本
            if (string.IsNullOrWhiteSpace(contentVersion))
                throw new InvalidOperationException("Hosted release builds require an explicit HAVEN_CONTENT_VERSION.");
            if (!contentVersion.StartsWith(Application.version + "-", StringComparison.Ordinal) ||
                contentVersion.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidOperationException($"HAVEN_CONTENT_VERSION must start with '{Application.version}-' and be safe as a file name.");

            var patchHost = Environment.GetEnvironmentVariable("HAVEN_PATCH_BASE_URL")?.Trim().TrimEnd('/'); // 补丁主机
            if (!Uri.TryCreate(patchHost, UriKind.Absolute, out var patchUri) ||
                (patchUri.Scheme != Uri.UriSchemeHttp && patchUri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(patchUri.Query) || !string.IsNullOrEmpty(patchUri.Fragment) ||
                patchUri.IsLoopback || !IsPrivateIpv4(patchUri.Host))
                throw new InvalidOperationException("HAVEN_PATCH_BASE_URL must use a non-loopback private IPv4 HTTP(S) endpoint without a query or fragment.");

            var gameHost = Environment.GetEnvironmentVariable("HAVEN_GAME_SERVER_HOST")?.Trim(); // 游戏主机
            if (!IsPrivateIpv4(gameHost))
                throw new InvalidOperationException("HAVEN_GAME_SERVER_HOST must be a non-loopback private IPv4 address.");
            if (!string.Equals(patchUri.Host, gameHost, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The patch and game server hosts must use the same private IPv4 address for the LAN release.");
        }

        // 按私有 IPv4 地址段判断是否适合作为局域网端点。
        // value 为候选 IPv4 地址。
        private static bool IsPrivateIpv4(string value)
        {
            if (!IPAddress.TryParse(value, out var address) || address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
                return false;
            var bytes = address.GetAddressBytes(); // 二进制数据
            return bytes[0] == 10 ||
                   bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31 ||
                   bytes[0] == 192 && bytes[1] == 168;
        }
    }
}
