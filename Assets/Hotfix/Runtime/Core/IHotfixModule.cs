using System.Collections;
using Haven.Framework.Core;

namespace Haven.Hotfix.Core
{
    // 约定可热更业务模块的名称、顺序与运行阶段。
    public interface IHotfixModule
    {
        string Name { get; } // 模块名称
        int Order { get; } // 初始化顺序
        // 在框架就绪后取得运行上下文。
        // context 为热更运行上下文。
        IEnumerator Initialize(HotfixContext context);
        // 处理每帧业务。
        // deltaTime 为帧间隔（秒）。
        void Tick(float deltaTime);
        // 按固定时间步推进模拟。
        // fixedDeltaTime 为固定步长（秒）。
        void FixedTick(float fixedDeltaTime);
        // 处理本帧末尾的状态。
        // deltaTime 为帧间隔（秒）。
        void LateTick(float deltaTime);
        // 释放模块对外部服务的依赖。
        void Shutdown();
    }

    // 为模块提供上下文管理和可选的逐帧钩子。
    public abstract class HotfixModuleBase : IHotfixModule
    {
        protected HotfixContext Context { get; private set; } // 热更运行上下文

        public abstract string Name { get; } // 模块名称
        public virtual int Order => 0; // 初始化顺序

        // 保存上下文后调用模块专属初始化。
        // context 为热更运行上下文。
        public IEnumerator Initialize(HotfixContext context)
        {
            Context = context;
            return OnInitialize();
        }

        // 派生模块按需实现普通更新。
        // deltaTime 为帧间隔（秒）。
        public virtual void Tick(float deltaTime)
        {
        }

        // 派生模块按需处理固定步长更新。
        // fixedDeltaTime 为固定步长（秒）。
        public virtual void FixedTick(float fixedDeltaTime)
        {
        }

        // 派生模块按需执行帧末逻辑。
        // deltaTime 为帧间隔（秒）。
        public virtual void LateTick(float deltaTime)
        {
        }

        // 执行退出钩子并结束上下文使用。
        public void Shutdown()
        {
            try
            {
                OnShutdown();
            }
            finally
            {
                Context = null;
            }
        }

        // 在上下文可用后建立业务依赖。
        protected virtual IEnumerator OnInitialize()
        {
            yield break;
        }

        // 在释放上下文前清理模块资源。
        protected virtual void OnShutdown()
        {
        }
    }
}
