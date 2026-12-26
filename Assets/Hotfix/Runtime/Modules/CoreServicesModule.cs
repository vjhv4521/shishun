using System.Collections;
using Haven.Hotfix.Core;
using Haven.Hotfix.Flow;
using Haven.Hotfix.Services;
using Haven.Framework.Services;

namespace Haven.Hotfix.Modules
{
    // 只为框架未提供的外部能力补充本地实现。
    public sealed class CoreServicesModule : HotfixModuleBase
    {
        private bool _ownsNetworkService; // 网络服务是否由本模块创建
        private bool _ownsLlmService; // 生成服务是否由本模块创建
        private bool _ownsRoomService; // 房间服务是否由本模块创建

        public override string Name => "CoreServices"; // 模块名称
        public override int Order => -1000; // 初始化顺序

        // 检查容器后补齐网络、房间和任务服务，并记录所有权。
        protected override IEnumerator OnInitialize()
        {
            var flow = new GameFlowService(Context.Events); // 流程控制
            Context.Services.Register<IGameFlowService>(flow, true);

            // 保留基础层已经安装的实现，只给缺少的能力登记离线替代。
            if (!Context.Services.TryResolve<INetworkService>(out _))
            {
                Context.Services.Register<INetworkService>(new OfflineNetworkService());
                _ownsNetworkService = true;
            }
            if (!Context.Services.TryResolve<ILLMService>(out _))
            {
                Context.Services.Register<ILLMService>(new LocalFallbackLlmService());
                _ownsLlmService = true;
            }
            if (!Context.Services.TryResolve<IRoomService>(out _))
            {
                Context.Services.Register<IRoomService>(new OfflineRoomService());
                _ownsRoomService = true;
            }

            flow.TryTransition(GameFlowState.MainMenu);
            yield break;
        }

        // 只移除本模块创建的替代服务。
        protected override void OnShutdown()
        {
            if (_ownsNetworkService && Context.Services.TryResolve<INetworkService>(out var network))
                network.Disconnect();
            if (_ownsLlmService)
                Context.Services.Remove<ILLMService>();
            if (_ownsRoomService)
                Context.Services.Remove<IRoomService>();
            if (_ownsNetworkService)
                Context.Services.Remove<INetworkService>();
            _ownsLlmService = false;
            _ownsRoomService = false;
            _ownsNetworkService = false;
            Context.Services.Remove<IGameFlowService>();
        }
    }
}
