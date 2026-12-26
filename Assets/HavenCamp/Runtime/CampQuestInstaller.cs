using System;
using System.Collections;
using Haven.Framework.CampQuests;
using Haven.Framework.Composition;
using Haven.Framework.Core;
using UnityEngine;

namespace Haven.Camp
{
    // 把原生世界、网关和营地服务接到框架容器。
    public sealed class CampQuestInstaller : MonoBehaviour, IFrameworkServiceInstaller
    {
        [SerializeField] private Transform steward; // 营地管事
        [SerializeField] private TextAsset catalog; // 委托目录
        private FrameworkContext _context; // 运行上下文
        public int Order => 50; // 初始化顺序

        // 创建桥接对象并注册委托与对话依赖。
        // context 为运行上下文。
        public IEnumerator Install(FrameworkContext context)
        {
            // 缺少管事或目录时无法提供有效交互，在注册服务前直接报告。
            if (!steward || !catalog) throw new InvalidOperationException("Camp steward or catalog is missing.");
            _context = context;
            context.Services.Register(new CampQuestConfiguration { CatalogJson = catalog.text });
            context.Services.Register<ICampQuestWorldBridge>(new CampQuestWorldBridge(steward));
            context.Services.Register<ICampQuestGenerator>(new CampQuestGatewayClient());
            context.Services.Register<ICampNpcChatGenerator>(new CampNpcChatGatewayClient());
            yield break;
        }

        // 解除服务绑定并清理本次安装持有的资源。
        public void Uninstall()
        {
            if (_context == null) return;
            _context.Services.Remove<ICampNpcChatService>();
            _context.Services.Remove<ICampQuestService>();
            _context.Services.Remove<ICampNpcChatGenerator>();
            _context.Services.Remove<ICampQuestGenerator>();
            _context.Services.Remove<ICampQuestWorldBridge>();
            _context.Services.Remove<CampQuestConfiguration>();
            _context = null;
        }

        // 场景对象销毁时收回安装期间建立的引用。
        private void OnDestroy() { Uninstall(); }
        // 设置安装所需的场景对象和配置。
        // npc（非玩家角色）、config（运行配置）。
        public void Configure(Transform npc, TextAsset config) { steward = npc; catalog = config; }
    }
}
