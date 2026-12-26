using System;
using System.Collections;
using Haven.Framework.Core;
using Haven.Framework.HotUpdate;
using Haven.Framework.Resources;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Haven.Framework.Tests
{
    // 检查资源句柄与嵌套协程之间的生命周期。
    public sealed class ResourceLoadingTests
    {
        // 进入可用的资源加载环境。
        [UnitySetUp]
        public IEnumerator EnterRuntime() { yield return new EnterPlayMode(); }

        // 离开运行环境并释放依赖。
        [UnityTearDown]
        public IEnumerator LeaveRuntime() { yield return new ExitPlayMode(); }

        // 读取完成前句柄有效，归还租约后可以释放。
        [UnityTest]
        public IEnumerator SimulatedBundleBytesSurviveSafeCoroutineUntilCopiedAndLeaseDisposed()
        {
            var settings = HotUpdateSettings.CreateRuntimeDefault();
            Assert.IsNotNull(settings);
            var serialized = new SerializedObject(settings); // 序列化对象
            var playMode = serialized.FindProperty("playMode"); // 资源运行方式
            Assert.IsNotNull(playMode, "Runtime settings must expose the serialized play mode.");
            playMode.enumValueIndex = (int)HotUpdatePlayMode.EditorSimulate;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            var owner = new GameObject("Resource loading regression check"); // 所属对象
            var context = new FrameworkContext(owner, settings, new ServiceRegistry(), new EventBus());
            var resources = new YooAssetResourceService(); // 资源服务
            var update = new YooAssetUpdateService(context, resources, _ => { }); // 更新操作
            Exception caught = null; // 捕获的异常
            yield return SafeCoroutine.Run(update.Run(), exception => caught = exception);
            Assert.IsNull(caught);
            Assert.IsTrue(update.Result.Succeeded, update.Result.Error?.ToString());
            FrameworkResult<byte[]> bytes = default; // 二进制数据
            // 读取基础程序集后检查文件头，确认协程退出时字节内容仍然可用。
            yield return SafeCoroutine.Run(resources.LoadRawBytes("mscorlib.dll", result => bytes = result), exception => caught = exception);
            Assert.IsNull(caught);
            Assert.IsTrue(bytes.Succeeded, bytes.Error?.ToString());
            Assert.AreEqual((byte)'M', bytes.Value[0]);
            Assert.AreEqual((byte)'Z', bytes.Value[1]);
            FrameworkResult<ResourceLease<TextAsset>> asset = default; // 资源对象
            // 文本资源由租约管理，需在使用完目录内容后释放。
            yield return SafeCoroutine.Run(resources.LoadAsset<TextAsset>("CampQuestCatalog", result => asset = result), exception => caught = exception);
            Assert.IsNull(caught);
            Assert.IsTrue(asset.Succeeded, asset.Error?.ToString());
            Assert.That(asset.Value.Asset.text, Does.Contain("fire_preparation_small"));
            asset.Value.Dispose();

            FrameworkResult<ResourceLease<Sprite>> badge = default; // 补丁标记
            yield return SafeCoroutine.Run(resources.LoadAsset<Sprite>("HotUpdateDemoBadge", result => badge = result), exception => caught = exception);
            Assert.IsNull(caught);
            Assert.IsTrue(badge.Succeeded, badge.Error?.ToString());
            Assert.Greater(badge.Value.Asset.rect.width, 0f);
            badge.Value.Dispose();
            UnityEngine.Object.Destroy(owner);
            UnityEngine.Object.Destroy(settings);
        }
    }
}
