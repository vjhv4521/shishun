using System.Collections;
using Haven.Framework.Demo;
using Haven.Framework.Services;
using Haven.Hotfix.Core;
using Haven.Hotfix.Flow;
using Haven.Hotfix.Lobby;
using UnityEngine;

namespace Haven.Hotfix.Modules
{
    // 连接热更业务与场景中稍后出现的大厅视图。
    public sealed class LobbyModule : HotfixModuleBase
    {
        private LobbyPresenter _presenter; // 大厅展示控制器

        public override string Name => "Lobby"; // 模块名称
        public override int Order => -500; // 初始化顺序

        // 启动时尝试取得大厅视图。
        protected override IEnumerator OnInitialize()
        {
#if (UNITY_SERVER || HAVEN_SERVER_BUILD) && !UNITY_EDITOR
            yield break;
#else
            if (TryBindPresenter(out var view))
                yield return _presenter.InitializeHotUpdateDemo();
#endif
        }

        // 场景对象尚未就绪时继续尝试绑定。
        // deltaTime 为帧间隔（秒）。
        public override void Tick(float deltaTime)
        {
#if !(UNITY_SERVER || HAVEN_SERVER_BUILD) || UNITY_EDITOR
            // During MainMenu -> FrameworkDemo scene transitions the hotfix entry can
            // initialize before the HUD becomes discoverable. Keep retrying until the
            // scene view and its AOT services are ready instead of leaving a dead UI.
            // 场景切换可能让界面晚于业务出现，绑定成功后停止重复查找。
            if (_presenter == null && TryBindPresenter(out var view))
                view.Run(_presenter.InitializeHotUpdateDemo());
#endif
        }

        // 依赖齐备后创建展示控制器，避免重复订阅。
        // view 为界面视图。
        private bool TryBindPresenter(out HavenDemoHud view)
        {
            view = Object.FindAnyObjectByType<HavenDemoHud>();
            if (!view ||
                !Context.Services.TryResolve<INetworkService>(out var network) ||
                !Context.Services.TryResolve<IRoomService>(out var rooms) ||
                !Context.Services.TryResolve<IGameFlowService>(out var flow))
            {
                return false;
            }

            _presenter = new LobbyPresenter(
                view,
                network,
                rooms,
                flow,
                Context.Events,
                Context.Resources,
                Context.ContentVersion);
            return true;
        }

        // 释放展示控制器及事件监听。
        protected override void OnShutdown()
        {
            _presenter?.Dispose();
            _presenter = null;
        }
    }
}
