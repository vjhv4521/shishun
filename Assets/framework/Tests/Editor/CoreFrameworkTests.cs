using System;
using System.Collections;
using Haven.Framework.Bootstrap;
using Haven.Framework.Core;
using Haven.Framework.Demo;
using Haven.Framework.HotUpdate;
using Haven.Hotfix.Flow;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Haven.Framework.Tests
{
    // 检查核心服务的生命周期及错误路径。
    public sealed class CoreFrameworkTests
    {
        // 释放订阅后不再收到新事件。
        [Test]
        public void EventBus_SubscriptionCanBeDisposed()
        {
            var bus = new EventBus(); // 事件总线
            var received = 0; // 已接收内容
            var subscription = bus.Subscribe<int>(value => received += value); // 订阅凭据

            bus.Publish(2);
            subscription.Dispose();
            bus.Publish(3);

            Assert.AreEqual(2, received);
        }

        // 核对服务解析和销毁。
        [Test]
        public void ServiceRegistry_ResolvesAndDisposesServices()
        {
            var registry = new ServiceRegistry(); // 服务注册表
            var service = new DisposableService();
            registry.Register<IDisposable>(service);

            Assert.AreSame(service, registry.Resolve<IDisposable>());
            registry.Clear();
            Assert.IsTrue(service.Disposed);
        }

        // 归还的对象能再次借出。
        [Test]
        public void ObjectPool_ReusesReturnedInstance()
        {
            var created = 0; // 创建结果
            var pool = new ObjectPool<object>(() =>
            {
                created++;
                return new object();
            });

            var first = pool.Rent();
            pool.Return(first);
            var second = pool.Rent();

            Assert.AreSame(first, second);
            Assert.AreEqual(1, created);
        }

        // 非法跳转无效，合法跳转发出通知。
        [Test]
        public void GameFlow_RejectsInvalidAndPublishesValidTransition()
        {
            var bus = new EventBus(); // 事件总线
            GameFlowStateChanged last = default; // 上次请求
            bus.Subscribe<GameFlowStateChanged>(value => last = value);
            var flow = new GameFlowService(bus); // 流程控制

            Assert.IsFalse(flow.TryTransition(GameFlowState.InGame));
            Assert.IsTrue(flow.TryTransition(GameFlowState.MainMenu));
            Assert.AreEqual(GameFlowState.Boot, last.Previous);
            Assert.AreEqual(GameFlowState.MainMenu, last.Current);
        }

        // 覆盖进房、加载、游戏和返回大厅。
        [Test]
        public void GameFlow_SupportsRoomLoadingGameAndLobbyReturn()
        {
            var flow = new GameFlowService(new EventBus()); // 流程控制

            Assert.IsTrue(flow.TryTransition(GameFlowState.MainMenu));
            Assert.IsTrue(flow.TryTransition(GameFlowState.Lobby));
            Assert.IsTrue(flow.TryTransition(GameFlowState.Room));
            Assert.IsTrue(flow.TryTransition(GameFlowState.LoadingGame));
            Assert.IsTrue(flow.TryTransition(GameFlowState.InGame));
            Assert.IsTrue(flow.TryTransition(GameFlowState.ReturningToLobby));
            Assert.IsTrue(flow.TryTransition(GameFlowState.Lobby));
        }

        // 核对下载进度与完成提示停留时间。
        [Test]
        public void HotUpdateUiModel_TracksDownloadAndHoldsCompletion()
        {
            var model = new HotUpdateUiModel(); // 模型
            model.Observe(new HotUpdateProgress(HotUpdateStage.CreateDownloader, 1f, "found", 0, 2048, 0, 2), 10f);
            model.Observe(new HotUpdateProgress(HotUpdateStage.DownloadFiles, 0.5f, "download", 1024, 2048, 1, 2), 10.5f);
            model.Observe(new HotUpdateProgress(HotUpdateStage.Completed, 1f, "done"), 11f);

            Assert.IsTrue(model.DownloadObserved);
            Assert.AreEqual(1, model.DownloadedFiles);
            Assert.AreEqual(2, model.TotalFiles);
            Assert.AreEqual(1024, model.DownloadedBytes);
            Assert.IsTrue(model.ShouldDraw(BootstrapState.Running, 12f));
            Assert.IsFalse(model.ShouldDraw(BootstrapState.Running, 12.6f));

            model.ResetForRetry();
            Assert.IsFalse(model.DownloadObserved);
            Assert.IsTrue(model.ShouldDraw(BootstrapState.Starting, 100f));
        }

        // 可重试下载错误应显示中文说明。
        [Test]
        public void HotUpdateUi_MapsRetryableDownloadFailureToChinese()
        {
            var error = new FrameworkError("HU_DOWNLOAD_FAILED", "download failed", "HotUpdate", true);

            Assert.That(HavenDemoHud.ToChineseHotUpdateError(error), Does.Contain("重试"));
            Assert.AreEqual("2.0 KiB", HavenDemoHud.FormatBytes(2048));
        }

        // 编辑器直连能初始化业务入口。
        [UnityTest]
        public IEnumerator Bootstrap_EditorDirect_StartsHotfixRuntime()
        {
            yield return new EnterPlayMode();

            var timeout = Time.realtimeSinceStartup + 10f; // 超时限制
            // 等待框架完成启动或达到上限。
            while ((GameBootstrap.Instance == null || GameBootstrap.Instance.State == BootstrapState.Starting) &&
                   Time.realtimeSinceStartup < timeout)
            {
                yield return null;
            }

            var bootstrap = GameBootstrap.Instance; // 框架入口
            Assert.IsNotNull(bootstrap, "GameBootstrap was not created before the scene loaded.");
            Assert.AreEqual(BootstrapState.Running, bootstrap.State, bootstrap.LastError?.ToString());
            Assert.IsTrue(bootstrap.Context.Services.TryResolve<IGameFlowService>(out var flow));
            Assert.AreEqual(GameFlowState.MainMenu, flow.Current);

            yield return new ExitPlayMode();
        }

        // 嵌套协程异常应传到外层。
        [UnityTest]
        public IEnumerator SafeCoroutine_CapturesNestedExceptions()
        {
            Exception captured = null; // 捕获结果

            yield return SafeCoroutine.Run(OuterRoutine(), exception => captured = exception);

            Assert.IsInstanceOf<InvalidOperationException>(captured);
            Assert.AreEqual("nested failure", captured.Message);
        }

        // 模拟等待子协程的父过程。
        private static IEnumerator OuterRoutine()
        {
            yield return ThrowingRoutine();
        }

        // 在子过程制造可识别的异常。
        private static IEnumerator ThrowingRoutine()
        {
            yield return null;
            throw new InvalidOperationException("nested failure");
        }

        // 记录服务是否得到释放。
        private sealed class DisposableService : IDisposable
        {
            public bool Disposed { get; private set; } // 是否已释放

            // 标记释放已发生。
            public void Dispose()
            {
                Disposed = true;
            }
        }
    }
}
