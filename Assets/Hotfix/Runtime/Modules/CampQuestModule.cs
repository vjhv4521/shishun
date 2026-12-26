using System.Collections;
using Haven.Framework.CampQuests;
using Haven.Hotfix.CampQuests;
using Haven.Hotfix.Core;
using UnityEngine;

namespace Haven.Hotfix.Modules
{
    // 管理热更侧营地服务的安装与回收。
    public sealed class CampQuestModule : HotfixModuleBase
    {
        private bool _installed; // 是否已安装
        public override string Name => "CampQuests"; // 模块名称

        // 在世界和生成依赖可用时建立任务服务。
        protected override IEnumerator OnInitialize()
        {
            // 世界桥接和生成依赖尚未安装时跳过营地功能，避免访问空服务。
            if (!Context.Services.TryResolve<ICampQuestWorldBridge>(out var world)) yield break;
            var config = Context.Services.Resolve<CampQuestConfiguration>();
            var generator = Context.Services.Resolve<ICampQuestGenerator>(); // 生成器
            Context.Services.Register<ICampQuestService>(new CampQuestService(
                JsonUtility.FromJson<CampQuestCatalog>(config.CatalogJson), world, generator, Context.Events));
            if (Context.Services.TryResolve<ICampNpcChatGenerator>(out var chatGenerator))
                Context.Services.Register<ICampNpcChatService>(new CampNpcChatService(
                    Context.Services.Resolve<ICampQuestService>(), chatGenerator));
            _installed = true;
        }

        // 退出业务时撤销营地服务注册。
        protected override void OnShutdown()
        {
            if (_installed)
            {
                Context.Services.Remove<ICampNpcChatService>();
                Context.Services.Remove<ICampQuestService>();
            }
            _installed = false;
        }
    }
}
