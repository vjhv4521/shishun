using System;
using System.Collections.Generic;

namespace Haven.Framework.Core
{
    // 约定实例的借出、归还和清理规则。
    public interface IObjectPool<T> where T : class
    {
        int InactiveCount { get; } // 空闲对象数
        // 取得可用对象。
        T Rent();
        // 归还不再使用的实例。
        // item 为待复用实例。
        void Return(T item);
        // 清理池中闲置实例。
        void Clear();
    }

    // 复用已归还的对象，减少反复分配。
    public sealed class ObjectPool<T> : IObjectPool<T> where T : class
    {
        private readonly Stack<T> _items; // 条目集合
        private readonly Func<T> _factory; // 实例工厂
        private readonly Action<T> _onRent; // 借出回调
        private readonly Action<T> _onReturn; // 归还回调
        private readonly Action<T> _onDestroy; // 销毁回调
        private readonly int _maxSize; // 容量上限

        // 配置实例创建、重置及清理方式。
        // factory（实例工厂）、onRent（借出回调）、onReturn（归还回调）、onDestroy（销毁回调）。
        // initialCapacity（初始容量）、maxSize（容量上限）。
        public ObjectPool(Func<T> factory, Action<T> onRent = null, Action<T> onReturn = null, Action<T> onDestroy = null, int initialCapacity = 0, int maxSize = 128)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            if (initialCapacity < 0)
                throw new ArgumentOutOfRangeException(nameof(initialCapacity));
            if (maxSize <= 0 || initialCapacity > maxSize)
                throw new ArgumentOutOfRangeException(nameof(maxSize));

            _onRent = onRent;
            _onReturn = onReturn;
            _onDestroy = onDestroy;
            _maxSize = maxSize;
            _items = new Stack<T>(initialCapacity);
            // 预先建立指定数量的空闲实例。
            for (var i = 0; i < initialCapacity; i++)
                _items.Push(_factory());
        }

        public int InactiveCount => _items.Count; // 空闲对象数

        // 优先使用池中对象，耗尽时再创建。
        public T Rent()
        {
            var item = _items.Count > 0 ? _items.Pop() : _factory(); // 待复用实例
            _onRent?.Invoke(item);
            return item;
        }

        // 重置实例并按容量决定是否保留。
        // item 为待复用实例。
        public void Return(T item)
        {
            if (item == null)
                throw new ArgumentNullException(nameof(item));
            _onReturn?.Invoke(item);
            if (_items.Count < _maxSize)
                _items.Push(item);
            else
                _onDestroy?.Invoke(item);
        }

        // 清空闲置对象并执行清理回调。
        public void Clear()
        {
            // 只有配置了销毁回调才需要逐个释放对象持有的外部资源。
            if (_onDestroy != null)
            {
                // 逐个清理仍留在池中的对象。
                foreach (var item in _items)
                    _onDestroy(item);
            }
            _items.Clear();
        }
    }
}
