using System;
using System.Collections;
using Haven.Framework.Core;
using UnityEngine;

namespace Haven.Framework.Resources
{
    // 将资源引用与释放操作绑定，限定调用方持有资源的时间。
    public sealed class ResourceLease<TAsset> : IDisposable where TAsset : UnityEngine.Object
    {
        private Action _release; // 释放回调

        // 同时保存已取得的资源和归还方式。
        // asset（资源对象）、release（释放回调）。
        public ResourceLease(TAsset asset, Action release)
        {
            Asset = asset ? asset : throw new ArgumentNullException(nameof(asset));
            _release = release;
        }

        public TAsset Asset { get; } // 资源对象
        public bool IsReleased => _release == null; // 是否已释放

        // 释放关联句柄并阻止重复归还。
        public void Dispose()
        {
            var release = _release; // 释放回调
            _release = null;
            release?.Invoke();
        }
    }

    // 抽象资源系统的加载及清理操作。
    public interface IResourceService
    {
        bool IsReady { get; } // 是否就绪
        // 按地址异步取得带生命周期的资源。
        // location（资源系统中的加载地址）、completed（接收处理结果的回调）。
        IEnumerator LoadAsset<TAsset>(string location, Action<FrameworkResult<ResourceLease<TAsset>>> completed)
            where TAsset : UnityEngine.Object;
        // 读取二进制内容供程序集等调用方使用。
        // location（资源系统中的加载地址）、completed（接收处理结果的回调）。
        IEnumerator LoadRawBytes(string location, Action<FrameworkResult<byte[]>> completed);
        // 主动清理不再引用的资源。
        void UnloadUnusedAssets();
    }
}
