using System;
using System.Collections;
using Haven.Framework.HotUpdate;
using Haven.Framework.Resources;
using UnityEngine;

namespace Haven.Framework.Core
{
    // 保存同一轮框架运行共用的基础服务。
    public sealed class FrameworkContext
    {
        // 汇集事件、服务和运行配置。
        // root（根节点）、settings（运行设置）、services（服务容器）、events（事件总线）。
        public FrameworkContext(GameObject root, HotUpdateSettings settings, IServiceRegistry services, IEventBus events)
        {
            Root = root ? root : throw new ArgumentNullException(nameof(root));
            Settings = settings ? settings : throw new ArgumentNullException(nameof(settings));
            Services = services ?? throw new ArgumentNullException(nameof(services));
            Events = events ?? throw new ArgumentNullException(nameof(events));
            CorrelationId = Guid.NewGuid().ToString("N");
        }

        public GameObject Root { get; } // 根节点
        public HotUpdateSettings Settings { get; } // 运行设置
        public IServiceRegistry Services { get; } // 服务容器
        public IEventBus Events { get; } // 事件总线
        public string CorrelationId { get; } // 调用链标识
        public IResourceService Resources { get; internal set; } // 资源服务
        public string ContentVersion { get; internal set; } // 内容版本
    }

    // 将基础层能力传递到可替换的业务程序集。
    public sealed class HotfixContext
    {
        // 关联框架上下文与本次加载的内容。
        // framework 为框架上下文。
        public HotfixContext(FrameworkContext framework)
        {
            Framework = framework ?? throw new ArgumentNullException(nameof(framework));
        }

        public FrameworkContext Framework { get; } // 框架上下文
        public GameObject Root => Framework.Root; // 根节点
        public IServiceRegistry Services => Framework.Services; // 服务容器
        public IEventBus Events => Framework.Events; // 事件总线
        public IResourceService Resources => Framework.Resources; // 资源服务
        public string ContentVersion => Framework.ContentVersion; // 内容版本
    }

    // 基础层通过该契约驱动热更程序集。
    public interface IHotfixEntry
    {
        // 在入口就绪时取得框架能力。
        // context 为热更运行上下文。
        IEnumerator Initialize(HotfixContext context);
        // 处理普通帧。
        // deltaTime 为帧间隔（秒）。
        void Tick(float deltaTime);
        // 处理固定步长帧。
        // fixedDeltaTime 为固定步长（秒）。
        void FixedTick(float fixedDeltaTime);
        // 执行本帧收尾。
        // deltaTime 为帧间隔（秒）。
        void LateTick(float deltaTime);
        // 终止业务运行。
        void Shutdown();
    }
}
