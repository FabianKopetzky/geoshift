using System;
using System.Collections.Generic;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Simple pool of reusable objects. <see cref="Get"/> and <see cref="Release"/> do not allocate once the pool has
    /// grown to its working size (use <see cref="Prewarm"/> to reach it up front). Not thread safe.
    /// </summary>
    /// <typeparam name="T">Pooled reference type.</typeparam>
    public sealed class ObjectPool<T> : IDisposable where T : class
    {
        private readonly Stack<T> _inactive;
        private readonly Func<T> _create;
        private readonly Action<T> _onGet;
        private readonly Action<T> _onRelease;
        private readonly Action<T> _onDestroy;
        private readonly int _maxInactive;

        /// <summary>Creates a pool.</summary>
        /// <param name="create">Creates a new item when the pool is empty.</param>
        /// <param name="onGet">Called on an item when it leaves the pool (optional).</param>
        /// <param name="onRelease">Called on an item when it returns to the pool (optional).</param>
        /// <param name="onDestroy">Called when an item is dropped because the pool is full or cleared (optional).</param>
        /// <param name="initialCapacity">Initial capacity of the inactive stack.</param>
        /// <param name="maxInactive">Most items kept inactive; extra released items are destroyed.</param>
        public ObjectPool(Func<T> create, Action<T> onGet = null, Action<T> onRelease = null, Action<T> onDestroy = null,
            int initialCapacity = 16, int maxInactive = 10000)
        {
            _create = create ?? throw new ArgumentNullException(nameof(create));
            _onGet = onGet;
            _onRelease = onRelease;
            _onDestroy = onDestroy;
            _maxInactive = Math.Max(1, maxInactive);
            _inactive = new Stack<T>(Math.Max(1, initialCapacity));
        }

        /// <summary>Items created by this pool and not destroyed, active or inactive.</summary>
        public int CountAll { get; private set; }

        /// <summary>Items waiting in the pool.</summary>
        public int CountInactive => _inactive.Count;

        /// <summary>Items currently handed out.</summary>
        public int CountActive => CountAll - _inactive.Count;

        /// <summary>Creates items until at least <paramref name="count"/> are inactive.</summary>
        public void Prewarm(int count)
        {
            while (_inactive.Count < count && _inactive.Count < _maxInactive)
            {
                T item = _create();
                CountAll++;
                _onRelease?.Invoke(item);
                _inactive.Push(item);
            }
        }

        /// <summary>Takes an item from the pool, creating one if it is empty.</summary>
        public T Get()
        {
            T item;
            if (_inactive.Count > 0)
            {
                item = _inactive.Pop();
            }
            else
            {
                item = _create();
                CountAll++;
            }

            _onGet?.Invoke(item);
            return item;
        }

        /// <summary>Returns an item to the pool. Releasing an item twice is a caller error and is not detected.</summary>
        public void Release(T item)
        {
            if (item == null)
            {
                return;
            }

            _onRelease?.Invoke(item);
            if (_inactive.Count < _maxInactive)
            {
                _inactive.Push(item);
            }
            else
            {
                CountAll--;
                _onDestroy?.Invoke(item);
            }
        }

        /// <summary>Destroys all inactive items. Active items are unaffected and may still be released later.</summary>
        public void Clear()
        {
            while (_inactive.Count > 0)
            {
                T item = _inactive.Pop();
                CountAll--;
                _onDestroy?.Invoke(item);
            }
        }

        /// <summary>Same as <see cref="Clear"/>.</summary>
        public void Dispose() => Clear();
    }
}
