using System;
using System.Collections.Generic;

namespace Haven.Framework.Core
{
    // 按事件类型隔离订阅者，订阅凭据负责解除绑定。
    public interface IEventBus
    {
        // 登记监听并返回可释放的订阅。
        // listener 为接收该类型事件的回调。
        IDisposable Subscribe<TEvent>(Action<TEvent> listener);
        // 把事件投递给同类型监听者。
        // eventData 为事件载荷。
        void Publish<TEvent>(TEvent eventData);
        // 移除全部订阅。
        void Clear();
    }

    // 按类型管理回调，锁内维护列表，锁外执行用户逻辑。
    public sealed class EventBus : IEventBus
    {
        private readonly object _gate = new object(); // 并发访问锁
        private readonly Dictionary<Type, List<Delegate>> _listeners = new Dictionary<Type, List<Delegate>>(); // 监听者集合

        // 为事件类型建立监听列表，同一委托只登记一次。
        // listener 为接收该类型事件的回调。
        public IDisposable Subscribe<TEvent>(Action<TEvent> listener)
        {
            if (listener == null)
                throw new ArgumentNullException(nameof(listener));

            lock (_gate)
            {
                var type = typeof(TEvent); // 数据类型
                // 首次订阅某个事件类型时才分配列表，避免不同类型的监听相互干扰。
                if (!_listeners.TryGetValue(type, out var list))
                {
                    list = new List<Delegate>();
                    _listeners.Add(type, list);
                }
                if (!list.Contains(listener))
                    list.Add(listener);
            }

            return new Subscription<TEvent>(this, listener);
        }

        // 复制监听快照再逐个调用，允许回调期间增删订阅。
        // eventData 为事件载荷。
        public void Publish<TEvent>(TEvent eventData)
        {
            Delegate[] snapshot;
            lock (_gate)
            {
                if (!_listeners.TryGetValue(typeof(TEvent), out var list) || list.Count == 0)
                    return;
                snapshot = list.ToArray();
            }

            // 在锁外遍历快照，回调可安全改变下一轮订阅列表。
            foreach (var callback in snapshot)
            {
                try
                {
                    ((Action<TEvent>)callback).Invoke(eventData);
                }
                // 记录监听失败后仍向剩余订阅者分发。
                catch (Exception exception)
                {
                    GameLog.Error("EventBus", $"Listener failed for event {typeof(TEvent).FullName}.", "EVENT_LISTENER_FAILED", exception);
                }
            }
        }

        // 在互斥保护下清空监听表。
        public void Clear()
        {
            lock (_gate)
                _listeners.Clear();
        }

        // 移除目标委托并清理空的类型条目。
        // listener 为接收该类型事件的回调。
        private void Unsubscribe<TEvent>(Action<TEvent> listener)
        {
            lock (_gate)
            {
                if (!_listeners.TryGetValue(typeof(TEvent), out var list))
                    return;
                list.Remove(listener);
                if (list.Count == 0)
                    _listeners.Remove(typeof(TEvent));
            }
        }

        // 持有解除一次订阅所需的总线和回调。
        private sealed class Subscription<TEvent> : IDisposable
        {
            private EventBus _owner; // 所属对象
            private Action<TEvent> _listener; // 接收该类型事件的回调

            // 记住订阅的来源和目标。
            // owner（所属对象）、listener（接收该类型事件的回调）。
            public Subscription(EventBus owner, Action<TEvent> listener)
            {
                _owner = owner;
                _listener = listener;
            }

            // 只在首次释放时解绑并清空引用。
            public void Dispose()
            {
                if (_owner == null)
                    return;
                _owner.Unsubscribe(_listener);
                _owner = null;
                _listener = null;
            }
        }
    }
}
