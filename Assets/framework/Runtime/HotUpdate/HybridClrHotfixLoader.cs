using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Haven.Framework.Core;
using Haven.Framework.Resources;
using HybridCLR;

namespace Haven.Framework.HotUpdate
{
    // 按基础元数据、业务程序集、入口实例的依赖顺序启动热更代码。
    public sealed class HybridClrHotfixLoader
    {
        private const string Module = "HybridCLR"; // 模块
        private readonly FrameworkContext _context; // 运行上下文
        private readonly HotUpdateSettings _settings; // 运行设置
        private readonly IResourceService _resources; // 资源服务
        private readonly Action<HotUpdateProgress> _report; // 进度回调
        private IHotfixEntry _entry; // 热更入口

        // 保留运行环境及进度通知渠道。
        // context（运行上下文）、report（进度回调）。
        public HybridClrHotfixLoader(FrameworkContext context, Action<HotUpdateProgress> report)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _settings = context.Settings;
            _resources = context.Resources ?? throw new ArgumentNullException(nameof(context.Resources));
            _report = report;
            Result = FrameworkResult.Failure(new FrameworkError("HYBRID_NOT_STARTED", "HybridCLR loader has not started.", Module));
        }

        public FrameworkResult Result { get; private set; } // 处理结果
        public bool IsRunning => _entry != null; // 是否运行中

        // 按运行模式准备所需程序集，只有前置步骤成功才创建入口。
        public IEnumerator Run()
        {
#if !UNITY_EDITOR
            yield return LoadAotMetadata();
            if (!Result.Succeeded)
                yield break;
#else
            Report(HotUpdateStage.LoadAotMetadata, 1f, "AOT metadata loading is skipped in the Unity Editor.");
#endif

            yield return LoadHotfixAssemblies();
            if (!Result.Succeeded)
                yield break;

            yield return StartEntry();
        }

        // 驱动当前热更实例的帧更新。
        // deltaTime 为帧间隔（秒）。
        public void Tick(float deltaTime)
        {
            _entry?.Tick(deltaTime);
        }

        // 驱动物理时间步对应的业务。
        // fixedDeltaTime 为固定步长（秒）。
        public void FixedTick(float fixedDeltaTime)
        {
            _entry?.FixedTick(fixedDeltaTime);
        }

        // 转发本帧最后阶段的业务。
        // deltaTime 为帧间隔（秒）。
        public void LateTick(float deltaTime)
        {
            _entry?.LateTick(deltaTime);
        }

        // 通知入口退出，释放本轮加载持有的状态。
        public void Shutdown()
        {
            if (_entry == null)
                return;
            try
            {
                _entry.Shutdown();
            }
            // 记录业务退出异常，继续解除加载器状态。
            catch (Exception exception)
            {
                GameLog.Error(Module, "Hotfix shutdown failed.", "HOTFIX_SHUTDOWN_FAILED", exception, _context.CorrelationId);
            }
            finally
            {
                _entry = null;
            }
        }

        // 逐个补充基础程序集元数据，支持热更泛型调用。
        private IEnumerator LoadAotMetadata()
        {
            var locations = _settings.AotMetadataLocations; // 资源位置列表
            if (locations.Length == 0)
            {
                Result = FrameworkResult.Success();
                Report(HotUpdateStage.LoadAotMetadata, 1f, "No supplemental AOT metadata configured.");
                yield break;
            }

            // 逐份加载基础程序集元数据并更新进度。
            for (var index = 0; index < locations.Length; index++)
            {
                var location = locations[index]; // 资源地址
                FrameworkResult<byte[]> loadResult = default; // 加载结果
                yield return _resources.LoadRawBytes(location, value => loadResult = value);
                // 无法读取元数据时记录具体地址并终止本轮加载。
                if (!loadResult.Succeeded)
                {
                    Result = FrameworkResult.Failure(new FrameworkError(
                        "AOT_METADATA_RESOURCE_FAILED",
                        $"Failed to load supplemental metadata '{location}': {loadResult.Error}",
                        Module,
                        true,
                        loadResult.Error?.Exception));
                    yield break;
                }

                LoadImageErrorCode errorCode;
                try
                {
                    errorCode = RuntimeApi.LoadMetadataForAOTAssembly(loadResult.Value, HomologousImageMode.SuperSet);
                }
                // 把元数据加载异常关联到对应资源。
                catch (Exception exception)
                {
                    Result = FrameworkResult.Failure(new FrameworkError(
                        "AOT_METADATA_EXCEPTION",
                        $"HybridCLR rejected supplemental metadata '{location}'.",
                        Module,
                        false,
                        exception));
                    yield break;
                }

                // 区分可接受的元数据返回值和真正的加载错误，失败时保留资源位置。
                if (errorCode != LoadImageErrorCode.OK && errorCode != LoadImageErrorCode.HOMOLOGOUS_ASSEMBLY_HAS_LOADED)
                {
                    Result = FrameworkResult.Failure(new FrameworkError(
                        "AOT_METADATA_REJECTED",
                        $"HybridCLR metadata load failed for '{location}' with {errorCode}.",
                        Module));
                    yield break;
                }

                Report(HotUpdateStage.LoadAotMetadata, (index + 1f) / locations.Length, $"Loaded supplemental metadata: {location}.");
            }
            Result = FrameworkResult.Success();
        }

        // 按配置顺序读入业务字节并加载程序集。
        private IEnumerator LoadHotfixAssemblies()
        {
            var descriptors = _settings.HotUpdateAssemblies; // 程序集描述集合
            if (descriptors.Length == 0)
            {
                Result = FrameworkResult.Failure(new FrameworkError("HOTFIX_ASSEMBLY_EMPTY", "No hotfix assemblies are configured.", Module));
                yield break;
            }

#if UNITY_EDITOR
            // 编辑器可以复用当前域已加载的程序集，避免重复定义同名类型。
            if (_settings.UseLoadedHotfixAssemblyInEditor)
            {
                var missing = descriptors
                    .Where(descriptor => descriptor != null && FindLoadedAssembly(descriptor.AssemblyName) == null)
                    .Select(descriptor => descriptor.AssemblyName)
                    .ToArray();
                // 当前域已有全部目标程序集时直接复用。
                if (missing.Length == 0)
                {
                    Result = FrameworkResult.Success();
                    Report(HotUpdateStage.LoadHotfixAssemblies, 1f, "Using hotfix assemblies compiled by the Unity Editor.");
                    yield break;
                }
                Result = FrameworkResult.Failure(new FrameworkError(
                    "HOTFIX_EDITOR_ASSEMBLY_MISSING",
                    $"Unity Editor did not load: {string.Join(", ", missing)}. Reimport scripts or disable editor direct loading.",
                    Module,
                    true));
                yield break;
            }
#endif

            // 按配置顺序加载每个业务程序集。
            for (var index = 0; index < descriptors.Length; index++)
            {
                var descriptor = descriptors[index]; // 程序集描述
                if (descriptor == null || string.IsNullOrWhiteSpace(descriptor.AssemblyName) || string.IsNullOrWhiteSpace(descriptor.Location))
                {
                    Result = FrameworkResult.Failure(new FrameworkError("HOTFIX_DESCRIPTOR_INVALID", $"Hotfix assembly descriptor at index {index} is invalid.", Module));
                    yield break;
                }

                // 同名程序集已经存在时避免再次装载字节。
                if (FindLoadedAssembly(descriptor.AssemblyName) != null)
                {
                    Report(HotUpdateStage.LoadHotfixAssemblies, (index + 1f) / descriptors.Length, $"Assembly already loaded: {descriptor.AssemblyName}.");
                    continue;
                }

                FrameworkResult<byte[]> loadResult = default; // 加载结果
                yield return _resources.LoadRawBytes(descriptor.Location, value => loadResult = value);
                if (!loadResult.Succeeded)
                {
                    Result = FrameworkResult.Failure(new FrameworkError(
                        "HOTFIX_DLL_RESOURCE_FAILED",
                        $"Failed to load hotfix assembly '{descriptor.AssemblyName}': {loadResult.Error}",
                        Module,
                        true,
                        loadResult.Error?.Exception));
                    yield break;
                }

                try
                {
                    Assembly.Load(loadResult.Value);
                }
                // 记录具体装载故障并停止启动。
                catch (Exception exception)
                {
                    Result = FrameworkResult.Failure(new FrameworkError(
                        "HOTFIX_DLL_LOAD_FAILED",
                        $"Assembly.Load failed for '{descriptor.AssemblyName}'. Ensure dependencies are listed first.",
                        Module,
                        false,
                        exception));
                    yield break;
                }

                Report(HotUpdateStage.LoadHotfixAssemblies, (index + 1f) / descriptors.Length, $"Loaded hotfix assembly: {descriptor.AssemblyName}.");
            }

            Result = FrameworkResult.Success();
        }

        // 按配置的类型名创建契约实例并初始化。
        private IEnumerator StartEntry()
        {
            Report(HotUpdateStage.StartHotfix, 0f, $"Starting {_settings.HotfixEntryType}.");
            Type entryType = null; // 入口类型
            // 在当前域查找实现指定入口类型的程序集。
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                entryType = assembly.GetType(_settings.HotfixEntryType, false);
                if (entryType != null)
                    break;
            }

            if (entryType == null)
            {
                Result = FrameworkResult.Failure(new FrameworkError("HOTFIX_ENTRY_NOT_FOUND", $"Hotfix entry type not found: {_settings.HotfixEntryType}.", Module));
                yield break;
            }
            // 只有实现入口契约的类型才能接收后续生命周期调用。
            if (!typeof(IHotfixEntry).IsAssignableFrom(entryType))
            {
                Result = FrameworkResult.Failure(new FrameworkError("HOTFIX_ENTRY_CONTRACT", $"{entryType.FullName} must implement {typeof(IHotfixEntry).FullName}.", Module));
                yield break;
            }

            try
            {
                _entry = (IHotfixEntry)Activator.CreateInstance(entryType);
            }
            // 入口构造失败时无法继续驱动业务。
            catch (Exception exception)
            {
                Result = FrameworkResult.Failure(new FrameworkError("HOTFIX_ENTRY_CREATE_FAILED", $"Could not create {entryType.FullName}.", Module, false, exception));
                yield break;
            }

            IEnumerator initializer; // 初始化过程
            try
            {
                initializer = _entry.Initialize(new HotfixContext(_context));
            }
            // 初始化异常需反馈给启动界面。
            catch (Exception exception)
            {
                _entry = null;
                Result = FrameworkResult.Failure(new FrameworkError("HOTFIX_ENTRY_INIT_START_FAILED", "Hotfix entry initialization threw an exception.", Module, false, exception));
                yield break;
            }

            if (initializer != null)
                yield return initializer;

            Result = FrameworkResult.Success();
            Report(HotUpdateStage.StartHotfix, 1f, "Hotfix entry started.");
        }

        // 从当前应用域寻找已经加载的同名程序集。
        // assemblyName 为程序集名称。
        private static Assembly FindLoadedAssembly(string assemblyName)
        {
            if (string.IsNullOrWhiteSpace(assemblyName))
                return null;
            return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(
                assembly => string.Equals(assembly.GetName().Name, assemblyName, StringComparison.Ordinal));
        }

        // 将加载阶段及完成度交给框架。
        // stage（热更新阶段）、progress（当前进度）、message（消息内容）。
        private void Report(HotUpdateStage stage, float progress, string message)
        {
            _report?.Invoke(new HotUpdateProgress(stage, progress, message));
        }
    }
}
