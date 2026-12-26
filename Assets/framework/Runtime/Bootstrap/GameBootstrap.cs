using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Haven.Framework.Composition;
using Haven.Framework.Core;
using Haven.Framework.HotUpdate;
using Haven.Framework.Resources;
using UnityEngine;

namespace Haven.Framework.Bootstrap
{
    // 区分启动中、就绪与失败等框架阶段。
    public enum BootstrapState
    {
        Idle, // 空闲状态
        Starting, // 正在启动
        Running, // 运行中
        Failed, // 启动失败
        ShuttingDown // 正在关闭
    }

    // 跨场景协调服务安装、内容更新和业务入口生命周期。
    [DefaultExecutionOrder(-10000)]
    [DisallowMultipleComponent]
    public sealed class GameBootstrap : MonoBehaviour
    {
        private const string Module = "Bootstrap"; // 模块
        private static GameBootstrap _instance; // 当前框架入口

        [SerializeField] private HotUpdateSettings settings; // 运行设置
        [SerializeField] private bool persistAcrossScenes = true; // 是否跨场景保留

        private EventBus _events; // 事件总线
        private ServiceRegistry _services; // 服务容器
        private FrameworkContext _context; // 运行上下文
        private HybridClrHotfixLoader _hotfixLoader; // 热更代码加载器
        private Coroutine _startupCoroutine; // 启动协程
        private readonly List<IFrameworkServiceInstaller> _installedServices = new List<IFrameworkServiceInstaller>(); // 已安装的服务

        public static GameBootstrap Instance => _instance; // 当前框架入口
        public event Action<HotUpdateProgress> ProgressChanged; // 进度变化通知
        public BootstrapState State { get; private set; } = BootstrapState.Idle; // 当前状态
        public FrameworkError LastError { get; private set; } // 最近错误
        public HotUpdateProgress LastProgress { get; private set; } // 最近进度
        public bool CanRetry => State == BootstrapState.Failed && LastError?.Retryable == true; // 是否允许重试
        public FrameworkContext Context => _context; // 运行上下文

        // 在首个场景启动时补建框架入口。
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureBootstrapExists()
        {
            if (_instance)
                return;
            var existing = FindAnyObjectByType<GameBootstrap>(); // 已有对象
            if (existing)
            {
                _instance = existing;
                return;
            }
            var root = new GameObject("[HavenFramework]"); // 根节点
            root.AddComponent<GameBootstrap>();
        }

        // 处理重复实例并确定是否跨场景保留。
        private void Awake()
        {
            // 保留唯一入口，避免场景重复加载时启动两套服务。
            if (_instance && _instance != this)
            {
                // A scene bootstrap may share its GameObject with scene-specific installers
                // and gameplay objects. Keep that object alive when a persistent bootstrap
                // already exists; only the duplicate bootstrap component is redundant.
                Destroy(this);
                return;
            }

            _instance = this;
            if (persistAcrossScenes)
                DontDestroyOnLoad(gameObject);

            // 优先使用场景指定的配置，资源缺失时再构造默认设置。
            if (!settings)
                settings = UnityEngine.Resources.Load<HotUpdateSettings>(HotUpdateSettings.DefaultResourceName);
            if (!settings)
            {
                settings = HotUpdateSettings.CreateRuntimeDefault();
                GameLog.Warning(Module, "HavenHotUpdateSettings asset not found; using editor-direct runtime defaults.", "BOOT_DEFAULT_SETTINGS");
            }

            if (settings.AutoStart)
                StartFramework();
        }

        // 防止重复启动，发起一次完整的初始化。
        public void StartFramework()
        {
            if (State == BootstrapState.Starting || State == BootstrapState.Running)
                return;
            if (_startupCoroutine != null)
                StopCoroutine(_startupCoroutine);
            _startupCoroutine = StartCoroutine(StartupFlow());
        }

        // 仅在允许重试的失败状态重新启动。
        public void Retry()
        {
            if (!CanRetry)
                return;
            ShutdownRuntime();
            State = BootstrapState.Idle;
            LastError = null;
            StartFramework();
        }

        // 释放旧运行环境再按当前场景建立服务。
        public void RestartForCurrentScene()
        {
            PrepareForSceneTransition();
            StartFramework();
        }

        // 切换场景前停止依赖旧场景的运行逻辑。
        public void PrepareForSceneTransition()
        {
            ShutdownRuntime();
            State = BootstrapState.Idle;
            LastError = null;
        }

        // 依次准备基础服务、资源版本和业务程序集，失败时保留所在阶段。
        private IEnumerator StartupFlow()
        {
            State = BootstrapState.Starting;
            LastError = null;

            _events = new EventBus();
            _services = new ServiceRegistry();
            _context = new FrameworkContext(gameObject, settings, _services, _events);
            var resources = new YooAssetResourceService(); // 资源服务
            _context.Resources = resources;
            _services.Register<IEventBus>(_events);
            _services.Register<IServiceRegistry>(_services);
            _services.Register<IResourceService>(resources);

            Report(new HotUpdateProgress(HotUpdateStage.InitializeFramework, 1f, "Core services initialized."));

            FrameworkError installerError = null; // 安装故障
            yield return InstallAotServices(error => installerError = error);
            // 基础服务未安装完整时终止启动，后续业务不能解析半套依赖。
            if (installerError != null)
            {
                Fail(installerError);
                yield break;
            }

#if (UNITY_SERVER || HAVEN_SERVER_BUILD) && !UNITY_EDITOR
            _context.ContentVersion = Application.version;
            CompleteStartup("Dedicated Server core services are ready.");
            yield break;
#endif

            var updateService = new YooAssetUpdateService(_context, resources, Report); // 更新服务
            Exception updateException = null; // 更新异常
            yield return SafeCoroutine.Run(updateService.Run(), exception => updateException = exception);
            // 协程抛错与服务明确返回失败是两条路径，二者都必须阻断业务启动。
            if (updateException != null)
            {
                Fail(new FrameworkError(
                    "BOOT_UPDATE_EXCEPTION",
                    "The content update workflow threw an unhandled exception.",
                    Module,
                    true,
                    updateException));
                yield break;
            }
            // 资源准备失败时不得继续加载依赖该版本的业务代码。
            if (!updateService.Result.Succeeded)
            {
                Fail(updateService.Result.Error);
                yield break;
            }

            _hotfixLoader = new HybridClrHotfixLoader(_context, Report);
            Exception hotfixException = null; // 业务加载异常
            yield return SafeCoroutine.Run(_hotfixLoader.Run(), exception => hotfixException = exception);
            // 热更入口异常时保留本轮故障，不能继续广播启动成功。
            if (hotfixException != null)
            {
                Fail(new FrameworkError(
                    "BOOT_HOTFIX_EXCEPTION",
                    "The hotfix startup workflow threw an unhandled exception.",
                    Module,
                    false,
                    hotfixException));
                yield break;
            }
            if (!_hotfixLoader.Result.Succeeded)
            {
                Fail(_hotfixLoader.Result.Error);
                yield break;
            }

            CompleteStartup("Framework and hotfix runtime are ready.");
        }

        // 从场景安装基础层服务，供可更新业务解析。
        // failed 为失败回调。
        private IEnumerator InstallAotServices(Action<FrameworkError> failed)
        {
            var installers = FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include)
                .OfType<IFrameworkServiceInstaller>()
                .OrderBy(item => item.Order)
                .ToArray();

            // 依次安装场景服务，记录退出时需要释放的对象。
            foreach (var installer in installers)
            {
                Exception exception = null; // 捕获的异常
                IEnumerator routine; // 协程过程
                try
                {
                    routine = installer.Install(_context);
                }
                // 同步初始化异常也要走统一的失败路径。
                catch (Exception caught)
                {
                    routine = null;
                    exception = caught;
                }

                // 安装过程可能返回协程，必须等待完成才能登记本次安装结果。
                if (routine != null && exception == null)
                    yield return SafeCoroutine.Run(routine, caught => exception = caught);
                if (exception != null)
                {
                    failed?.Invoke(new FrameworkError(
                        "BOOT_SERVICE_INSTALL_FAILED",
                        $"AOT service installer '{installer.GetType().FullName}' failed.",
                        Module,
                        false,
                        exception));
                    yield break;
                }

                _installedServices.Add(installer);
            }
        }

        // 记录启动完成并发布可用状态。
        // message 为消息内容。
        private void CompleteStartup(string message)
        {
            State = BootstrapState.Running;
            _startupCoroutine = null;
            _events.Publish(new HotUpdateCompleted(_context.ContentVersion));
            Report(new HotUpdateProgress(HotUpdateStage.Completed, 1f, message));
            GameLog.Info(Module, $"Framework started. contentVersion={_context.ContentVersion}", "BOOT_COMPLETED", _context.CorrelationId);
        }

        // 只向已就绪入口传递普通帧。
        private void Update()
        {
            if (State == BootstrapState.Running)
                _hotfixLoader?.Tick(Time.deltaTime);
        }

        // 按物理步长推进已启动业务。
        private void FixedUpdate()
        {
            if (State == BootstrapState.Running)
                _hotfixLoader?.FixedTick(Time.fixedDeltaTime);
        }

        // 在帧末转发后置更新。
        private void LateUpdate()
        {
            if (State == BootstrapState.Running)
                _hotfixLoader?.LateTick(Time.deltaTime);
        }

        // 应用退出时停止运行环境。
        private void OnApplicationQuit()
        {
            ShutdownRuntime();
        }

        // 销毁入口时清理持有的实例和服务。
        private void OnDestroy()
        {
            if (_instance != this)
                return;
            ShutdownRuntime();
            ProgressChanged = null;
            _instance = null;
        }

        // 记录失败阶段及重试条件，供启动界面处理。
        // error 为失败原因。
        private void Fail(FrameworkError error)
        {
            _hotfixLoader?.Shutdown();
            LastError = error ?? new FrameworkError("BOOT_UNKNOWN", "Unknown startup error.", Module);
            State = BootstrapState.Failed;
            _startupCoroutine = null;
            _events?.Publish(new HotUpdateFailed(LastError));
            Report(new HotUpdateProgress(HotUpdateStage.Failed, 0f, LastError.ToString()));
            GameLog.Error(Module, LastError.Message, LastError.Code, LastError.Exception, _context?.CorrelationId);
        }

        // 将最新进度保存并通知观察者。
        // progress 为当前进度。
        private void Report(HotUpdateProgress progress)
        {
            LastProgress = progress;
            var listeners = ProgressChanged?.GetInvocationList(); // 监听者集合
            if (listeners != null)
            {
                // 分别通知每位进度监听者。
                foreach (var listener in listeners)
                {
                    try
                    {
                        ((Action<HotUpdateProgress>)listener).Invoke(progress);
                    }
                    // 单个界面的异常不能阻塞其他进度通知。
                    catch (Exception exception)
                    {
                        GameLog.Error(Module, "A hot-update progress listener failed.", "BOOT_PROGRESS_LISTENER_FAILED", exception, _context?.CorrelationId);
                    }
                }
            }
            _events?.Publish(progress);
            // 下载进度可能逐帧变化，单独处理以控制日志量。
            if (progress.Stage != HotUpdateStage.DownloadFiles || progress.NormalizedProgress >= 1f)
                GameLog.Info(Module, progress.Message, progress.Stage.ToString(), _context?.CorrelationId);
        }

        // 先停止业务，再撤销安装并释放基础资源。
        private void ShutdownRuntime()
        {
            if (State == BootstrapState.ShuttingDown)
                return;
            State = BootstrapState.ShuttingDown;
            _hotfixLoader?.Shutdown();
            _hotfixLoader = null;
            // 逆序卸载，保证退出中的模块仍能访问基础依赖。
            for (var index = _installedServices.Count - 1; index >= 0; index--)
            {
                try
                {
                    _installedServices[index].Uninstall();
                }
                // 记录清理故障并继续释放余下服务。
                catch (Exception exception)
                {
                    GameLog.Error(Module, $"AOT service uninstall failed: {_installedServices[index].GetType().FullName}", "BOOT_SERVICE_UNINSTALL_FAILED", exception);
                }
            }
            _installedServices.Clear();
            _services?.Clear();
            _events?.Clear();
            _context = null;
            _services = null;
            _events = null;
            // 关闭时停止仍在推进的启动协程，避免已释放的服务被重新访问。
            if (_startupCoroutine != null)
            {
                StopCoroutine(_startupCoroutine);
                _startupCoroutine = null;
            }
            State = BootstrapState.Idle;
        }
    }
}
