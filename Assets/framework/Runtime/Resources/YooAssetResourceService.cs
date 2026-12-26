using System;
using System.Collections;
using Haven.Framework.Core;
using UnityEngine;
using YooAsset;

namespace Haven.Framework.Resources
{
    // 适配 YooAsset 和本地资源加载，统一向业务层提供租约。
    public sealed class YooAssetResourceService : IResourceService
    {
        private const string Module = "Resources"; // 模块
        private ResourcePackage _package; // 资源包

        public bool IsReady => _package != null && _package.InitializeStatus == EOperationStatus.Succeeded; // 是否就绪

        // 指定后续加载使用的资源包。
        // package 为资源包。
        internal void BindPackage(ResourcePackage package)
        {
            _package = package ?? throw new ArgumentNullException(nameof(package));
        }

        // 等待资源可用后交付租约，异常时收回加载句柄。
        // location（资源系统中的加载地址）、completed（接收处理结果的回调）。
        public IEnumerator LoadAsset<TAsset>(string location, Action<FrameworkResult<ResourceLease<TAsset>>> completed)
            where TAsset : UnityEngine.Object
        {
            if (completed == null)
                throw new ArgumentNullException(nameof(completed));
            if (string.IsNullOrWhiteSpace(location))
            {
                completed(FrameworkResult<ResourceLease<TAsset>>.Failure(
                    new FrameworkError("RES_INVALID_LOCATION", "Resource location is empty.", Module)));
                yield break;
            }

            // 编辑器直连时可能没有资源包，使用内置资源路径。
            if (_package == null)
            {
                yield return LoadFromUnityResources(location, completed);
                yield break;
            }

            AssetHandle handle = null; // 操作句柄
            try
            {
                handle = _package.LoadAssetAsync<TAsset>(location);
            }
            // 句柄创建失败时直接把异常交给回调。
            catch (Exception exception)
            {
                completed(FrameworkResult<ResourceLease<TAsset>>.Failure(
                    new FrameworkError("RES_LOAD_START_FAILED", $"Could not start loading '{location}'.", Module, false, exception)));
                yield break;
            }

            // HandleBase is IEnumerator AND IDisposable. Flattening it through SafeCoroutine
            // would release it before the caller can inspect the result or transfer the lease.
            // 只轮询完成标志，避免外层协程提前释放句柄。
            while (!handle.IsDone) yield return null;
            // 失败分支先取得错误信息再释放句柄。
            if (handle.Status != EOperationStatus.Succeeded)
            {
                var error = handle.Error;
                handle.Release();
                completed(FrameworkResult<ResourceLease<TAsset>>.Failure(
                    new FrameworkError("RES_LOAD_FAILED", $"Failed to load '{location}': {error}", Module, true)));
                yield break;
            }

            var asset = handle.GetAssetObject<TAsset>(); // 资源对象
            if (!asset)
            {
                handle.Release();
                completed(FrameworkResult<ResourceLease<TAsset>>.Failure(
                    new FrameworkError("RES_TYPE_MISMATCH", $"Resource '{location}' is not {typeof(TAsset).FullName}.", Module)));
                yield break;
            }

            completed(FrameworkResult<ResourceLease<TAsset>>.Success(
                new ResourceLease<TAsset>(asset, handle.Release)));
        }

        // 按资源类型读取原始文件或文本资源字节，复制完成后释放。
        // location（资源系统中的加载地址）、completed（接收处理结果的回调）。
        public IEnumerator LoadRawBytes(string location, Action<FrameworkResult<byte[]>> completed)
        {
            if (completed == null)
                throw new ArgumentNullException(nameof(completed));
            if (string.IsNullOrWhiteSpace(location))
            {
                completed(FrameworkResult<byte[]>.Failure(
                    new FrameworkError("RAW_INVALID_LOCATION", "Raw file location is empty.", Module)));
                yield break;
            }

            // 无包模式从内置文本资源读取二进制内容。
            if (_package == null)
            {
                ResourceRequest request = UnityEngine.Resources.LoadAsync<TextAsset>(location);
                yield return request;
                var textAsset = request.asset as TextAsset; // 文本资源
                if (!textAsset)
                {
                    completed(FrameworkResult<byte[]>.Failure(
                        new FrameworkError("RAW_EDITOR_NOT_FOUND", $"Resources TextAsset not found: '{location}'.", Module)));
                    yield break;
                }
                var copy = (byte[])textAsset.bytes.Clone();
                completed(FrameworkResult<byte[]>.Success(copy));
                yield break;
            }

            AssetHandle handle = null; // 操作句柄
            try
            {
                // LegacyBuildPipeline stores .bytes as TextAsset inside an AssetBundle,
                // even when PackRawFile gives the bundle a .rawfile extension. Raw pipelines
                // instead return RawFileObject. Support both representations without guessing from names.
                handle = _package.LoadAssetAsync<UnityEngine.Object>(location);
            }
            // 申请原始资源失败时终止读取。
            catch (Exception exception)
            {
                completed(FrameworkResult<byte[]>.Failure(
                    new FrameworkError("RAW_LOAD_START_FAILED", $"Could not start loading '{location}'.", Module, false, exception)));
                yield break;
            }

            // 等待内容就绪后再复制字节。
            while (!handle.IsDone) yield return null;
            if (handle.Status != EOperationStatus.Succeeded)
            {
                var error = handle.Error;
                handle.Release();
                completed(FrameworkResult<byte[]>.Failure(
                    new FrameworkError("RAW_LOAD_FAILED", $"Failed to load '{location}': {error}", Module, true)));
                yield break;
            }

            var rawAsset = handle.GetAssetObject<UnityEngine.Object>(); // 原始资源
            // 原始文件与文本资源的取值方式不同，统一提取为字节数组。
            var bytes = rawAsset is RawFileObject rawFile ? rawFile.GetBytes() : (rawAsset as TextAsset)?.bytes;
            if (bytes == null)
            {
                handle.Release();
                completed(FrameworkResult<byte[]>.Failure(
                    new FrameworkError("RAW_TYPE_MISMATCH", $"Resource '{location}' is neither TextAsset nor RawFileObject.", Module)));
                yield break;
            }

            // 归还句柄之前复制内容，避免调用者依赖已经释放的资源。
            var result = bytes == null ? null : (byte[])bytes.Clone();
            handle.Release();
            if (result == null || result.Length == 0)
            {
                completed(FrameworkResult<byte[]>.Failure(
                    new FrameworkError("RAW_EMPTY", $"Raw resource '{location}' is empty.", Module)));
                yield break;
            }
            completed(FrameworkResult<byte[]>.Success(result));
        }

        // 通知资源系统回收未使用对象。
        public void UnloadUnusedAssets()
        {
            _package?.UnloadUnusedAssetsAsync();
        }

        // 从 Unity 内置资源路径加载并返回统一的结果。
        // location（资源系统中的加载地址）、completed（接收处理结果的回调）。
        private static IEnumerator LoadFromUnityResources<TAsset>(string location, Action<FrameworkResult<ResourceLease<TAsset>>> completed)
            where TAsset : UnityEngine.Object
        {
            var request = UnityEngine.Resources.LoadAsync<TAsset>(location);
            yield return request;
            var asset = request.asset as TAsset; // 资源对象
            if (!asset)
            {
                completed(FrameworkResult<ResourceLease<TAsset>>.Failure(
                    new FrameworkError("RES_EDITOR_NOT_FOUND", $"Resources asset not found: '{location}'.", Module)));
                yield break;
            }
            completed(FrameworkResult<ResourceLease<TAsset>>.Success(new ResourceLease<TAsset>(asset, null)));
        }
    }
}
