using System.Collections;
using Haven.Framework.Core;
using Haven.Hotfix.Core;
using Haven.Hotfix.Modules;

namespace Haven.Hotfix
{
    // 通知框架热更入口及其所属内容版本已就绪。
    public readonly struct HotfixRuntimeReady
    {
        // 记录本次启动的资源版本。
        // contentVersion 为内容版本。
        public HotfixRuntimeReady(string contentVersion)
        {
            ContentVersion = contentVersion ?? string.Empty;
        }

        public string ContentVersion { get; } // 内容版本
    }

    // 框架进入可更新业务的统一入口。
    public sealed class HotfixEntry : IHotfixEntry
    {
        private HotfixContext _context; // 热更运行上下文
        private HotfixModuleHost _modules; // 已登记模块

        // 注册核心服务、营地与大厅模块，完成初始化后再广播就绪。
        // context 为热更运行上下文。
        public IEnumerator Initialize(HotfixContext context)
        {
            _context = context;
            _modules = new HotfixModuleHost();

            // Gameplay, Network, AIGC and UI modules are added here as the project grows.
            // Keep this entry and all business modules in Haven.Hotfix so they remain replaceable.
            _modules.Add(new CoreServicesModule());
            _modules.Add(new LobbyModule());
            _modules.Add(new CampQuestModule());

            yield return _modules.Initialize(context);
            context.Events.Publish(new HotfixRuntimeReady(context.ContentVersion));
            GameLog.Info("Hotfix", $"Hotfix runtime ready. contentVersion={context.ContentVersion}", "HOTFIX_READY", context.Framework.CorrelationId);
        }

        // 转发普通帧间隔。
        // deltaTime 为帧间隔（秒）。
        public void Tick(float deltaTime)
        {
            _modules?.Tick(deltaTime);
        }

        // 转发物理时间步。
        // fixedDeltaTime 为固定步长（秒）。
        public void FixedTick(float fixedDeltaTime)
        {
            _modules?.FixedTick(fixedDeltaTime);
        }

        // 转发后置更新。
        // deltaTime 为帧间隔（秒）。
        public void LateTick(float deltaTime)
        {
            _modules?.LateTick(deltaTime);
        }

        // 将退出请求交给模块宿主。
        public void Shutdown()
        {
            _modules?.Shutdown();
            _modules = null;
            _context = null;
        }
    }
}
