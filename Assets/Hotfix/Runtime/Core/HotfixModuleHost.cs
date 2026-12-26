using System;
using System.Collections;
using System.Collections.Generic;
using Haven.Framework.Core;

namespace Haven.Hotfix.Core
{
    // 统一管理热更模块的启动顺序、逐帧调用和退出。
    public sealed class HotfixModuleHost
    {
        private const string LogModule = "HotfixModules"; // 日志模块名
        private readonly List<IHotfixModule> _modules = new List<IHotfixModule>(); // 已登记模块
        private readonly List<IHotfixModule> _initialized = new List<IHotfixModule>(); // 已完成初始化的模块

        public IReadOnlyList<IHotfixModule> Modules => _modules; // 已登记模块

        // 登记模块，避免重复加入生命周期队列。
        // module 为参与生命周期调度的业务模块。
        public void Add(IHotfixModule module)
        {
            if (module == null)
                throw new ArgumentNullException(nameof(module));
            // 同类模块不能重复进入更新队列，否则同一帧会推进两次。
            if (_modules.Exists(item => item.GetType() == module.GetType()))
                throw new InvalidOperationException($"Hotfix module already exists: {module.GetType().FullName}");
            _modules.Add(module);
        }

        // 按顺序初始化并记录已经启动的模块。
        // context 为热更运行上下文。
        public IEnumerator Initialize(HotfixContext context)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));

            _modules.Sort((left, right) => left.Order.CompareTo(right.Order));
            // 按依赖顺序逐个初始化，记录成功进入运行期的模块。
            foreach (var module in _modules)
            {
                GameLog.Info(LogModule, $"Initializing module '{module.Name}'.", "MODULE_INIT", context.Framework.CorrelationId);
                var routine = module.Initialize(context); // 协程过程
                if (routine != null)
                    yield return routine;
                _initialized.Add(module);
            }
        }

        // 向已就绪模块传递普通帧时间。
        // deltaTime 为帧间隔（秒）。
        public void Tick(float deltaTime)
        {
            // 只驱动已经初始化的业务。
            foreach (var module in _initialized)
                InvokeSafely(module, item => item.Tick(deltaTime), "MODULE_TICK_FAILED");
        }

        // 将固定步长传给需要物理更新的模块。
        // fixedDeltaTime 为固定步长（秒）。
        public void FixedTick(float fixedDeltaTime)
        {
            // 将同一物理步长分发给已启动模块。
            foreach (var module in _initialized)
                InvokeSafely(module, item => item.FixedTick(fixedDeltaTime), "MODULE_FIXED_TICK_FAILED");
        }

        // 普通更新完成后驱动后置逻辑。
        // deltaTime 为帧间隔（秒）。
        public void LateTick(float deltaTime)
        {
            // 普通帧逻辑结束后逐个处理收尾。
            foreach (var module in _initialized)
                InvokeSafely(module, item => item.LateTick(deltaTime), "MODULE_LATE_TICK_FAILED");
        }

        // 按启动的逆序释放，使依赖方先退出。
        public void Shutdown()
        {
            // 从后往前释放，先退出依赖其他服务的模块。
            for (var index = _initialized.Count - 1; index >= 0; index--)
                InvokeSafely(_initialized[index], item => item.Shutdown(), "MODULE_SHUTDOWN_FAILED");
            _initialized.Clear();
            _modules.Clear();
        }

        // 隔离单个模块抛出的异常，保留模块和阶段信息。
        // module（参与生命周期调度的业务模块）、action（执行动作）、errorCode（错误码）。
        private static void InvokeSafely(IHotfixModule module, Action<IHotfixModule> action, string errorCode)
        {
            try
            {
                action(module);
            }
            // 记录出错模块，避免单个回调中断整个分发过程。
            catch (Exception exception)
            {
                GameLog.Error(LogModule, $"Module '{module.Name}' failed.", errorCode, exception);
            }
        }
    }
}
