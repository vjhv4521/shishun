using System;
using System.Collections.Generic;

namespace Haven.Framework.Core
{
    // 以服务契约类型作为模块查找实现的依据。
    public interface IServiceRegistry
    {
        // 将实现登记到指定服务类型。
        // instance（对象实例）、replace（是否覆盖旧注册）。
        void Register<TService>(TService instance, bool replace = false) where TService : class;
        // 服务可选时尝试查找并输出实例。
        // service 为查找成功时输出的服务实现。
        bool TryResolve<TService>(out TService service) where TService : class;
        // 取得必需的服务依赖。
        TService Resolve<TService>() where TService : class;
        // 撤销指定类型的服务。
        // dispose 表示是否同步释放。
        bool Remove<TService>(bool dispose = true) where TService : class;
        // 清理本轮注册。
        // dispose 表示是否同步释放。
        void Clear(bool dispose = true);
    }

    // 维护类型到实例的对应关系及服务释放顺序。
    public sealed class ServiceRegistry : IServiceRegistry
    {
        private readonly Dictionary<Type, object> _services = new Dictionary<Type, object>(); // 服务容器

        // 检查实现与已有绑定，避免无意覆盖。
        // instance（对象实例）、replace（是否覆盖旧注册）。
        public void Register<TService>(TService instance, bool replace = false) where TService : class
        {
            if (instance == null)
                throw new ArgumentNullException(nameof(instance));

            var contract = typeof(TService); // 服务契约
            // 服务类型已被占用时先检查替换权限，避免覆盖其他模块的实例。
            if (_services.TryGetValue(contract, out var previous))
            {
                if (!replace)
                    throw new InvalidOperationException($"Service is already registered: {contract.FullName}");
                if (!ReferenceEquals(previous, instance) && previous is IDisposable disposable)
                    disposable.Dispose();
            }
            _services[contract] = instance;
        }

        // 查找成功时才把对象作为目标接口交给调用方。
        // service 为查找成功时输出的服务实现。
        public bool TryResolve<TService>(out TService service) where TService : class
        {
            if (_services.TryGetValue(typeof(TService), out var value))
            {
                service = value as TService;
                return service != null;
            }
            service = null;
            return false;
        }

        // 缺少必需实现时报告依赖错误。
        public TService Resolve<TService>() where TService : class
        {
            if (TryResolve<TService>(out var service))
                return service;
            throw new KeyNotFoundException($"Service is not registered: {typeof(TService).FullName}");
        }

        // 移除注册并按约定处理实例释放。
        // dispose 表示是否同步释放。
        public bool Remove<TService>(bool dispose = true) where TService : class
        {
            var contract = typeof(TService); // 服务契约
            if (!_services.TryGetValue(contract, out var value))
                return false;
            _services.Remove(contract);
            if (dispose && value is IDisposable disposable)
                disposable.Dispose();
            return true;
        }

        // 释放已注册服务并清空引用。
        // dispose 表示是否同步释放。
        public void Clear(bool dispose = true)
        {
            if (dispose)
            {
                // 逐个释放接受容器托管的服务。
                foreach (var service in _services.Values)
                {
                    if (service is IDisposable disposable)
                    {
                        try
                        {
                            disposable.Dispose();
                        }
                        // 单个服务清理失败时继续处理其他实例。
                        catch (Exception exception)
                        {
                            GameLog.Error("ServiceRegistry", $"Failed to dispose {service.GetType().FullName}.", "SERVICE_DISPOSE_FAILED", exception);
                        }
                    }
                }
            }
            _services.Clear();
        }
    }
}
