using System;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Binary min-heap keyed by a float priority (lowest first), used for nearest-first work queues such as streaming
    /// requests. Push and pop are O(log n) and allocate only when the heap grows beyond its capacity. Equal priorities
    /// pop in insertion order, so results are deterministic. Not thread safe.
    /// </summary>
    /// <typeparam name="T">Item type. Prefer small structs.</typeparam>
    public sealed class MinHeap<T>
    {
        private struct Node
        {
            public T Item;
            public float Priority;
            public ulong Sequence;
        }

        private Node[] _nodes;
        private int _count;
        private ulong _nextSequence;

        /// <summary>Creates an empty heap.</summary>
        /// <param name="capacity">Initial capacity.</param>
        public MinHeap(int capacity = 64)
        {
            _nodes = new Node[Math.Max(1, capacity)];
        }

        /// <summary>Number of items.</summary>
        public int Count => _count;

        /// <summary>Current capacity before the next growth.</summary>
        public int Capacity => _nodes.Length;

        /// <summary>Adds an item.</summary>
        /// <param name="item">The item.</param>
        /// <param name="priority">Lower values pop first.</param>
        public void Push(T item, float priority)
        {
            if (_count == _nodes.Length)
            {
                Array.Resize(ref _nodes, _nodes.Length * 2);
            }

            _nodes[_count] = new Node { Item = item, Priority = priority, Sequence = _nextSequence++ };
            SiftUp(_count);
            _count++;
        }

        /// <summary>Returns the lowest-priority item without removing it.</summary>
        /// <returns>False if the heap is empty.</returns>
        public bool TryPeek(out T item, out float priority)
        {
            if (_count == 0)
            {
                item = default;
                priority = 0f;
                return false;
            }

            item = _nodes[0].Item;
            priority = _nodes[0].Priority;
            return true;
        }

        /// <summary>Removes and returns the lowest-priority item.</summary>
        /// <returns>False if the heap is empty.</returns>
        public bool TryPop(out T item, out float priority)
        {
            if (_count == 0)
            {
                item = default;
                priority = 0f;
                return false;
            }

            item = _nodes[0].Item;
            priority = _nodes[0].Priority;
            _count--;
            _nodes[0] = _nodes[_count];
            _nodes[_count] = default;
            if (_count > 0)
            {
                SiftDown(0);
            }

            return true;
        }

        /// <summary>Removes and returns the lowest-priority item.</summary>
        /// <exception cref="InvalidOperationException">The heap is empty.</exception>
        public T Pop()
        {
            if (!TryPop(out T item, out _))
            {
                throw new InvalidOperationException("MinHeap is empty.");
            }

            return item;
        }

        /// <summary>Removes all items.</summary>
        public void Clear()
        {
            Array.Clear(_nodes, 0, _count);
            _count = 0;
        }

        /// <summary>
        /// Removes every item for which <paramref name="match"/> returns true, in O(n). Use it to drop obsolete
        /// requests. Pass a cached delegate to avoid allocating.
        /// </summary>
        /// <returns>Number of removed items.</returns>
        public int RemoveAll(Predicate<T> match)
        {
            int write = 0;
            for (int read = 0; read < _count; read++)
            {
                if (!match(_nodes[read].Item))
                {
                    _nodes[write++] = _nodes[read];
                }
            }

            int removed = _count - write;
            Array.Clear(_nodes, write, removed);
            _count = write;
            Heapify();
            return removed;
        }

        /// <summary>
        /// Recomputes every priority, in O(n), for example after the camera moved. Pass a cached delegate to avoid
        /// allocating.
        /// </summary>
        public void Reprioritize(Func<T, float> priority)
        {
            for (int i = 0; i < _count; i++)
            {
                _nodes[i].Priority = priority(_nodes[i].Item);
            }

            Heapify();
        }

        private void Heapify()
        {
            for (int i = _count / 2 - 1; i >= 0; i--)
            {
                SiftDown(i);
            }
        }

        private bool Less(int a, int b)
        {
            ref Node na = ref _nodes[a];
            ref Node nb = ref _nodes[b];
            return na.Priority < nb.Priority || (na.Priority == nb.Priority && na.Sequence < nb.Sequence);
        }

        private void SiftUp(int index)
        {
            while (index > 0)
            {
                int parent = (index - 1) >> 1;
                if (!Less(index, parent))
                {
                    break;
                }

                Swap(index, parent);
                index = parent;
            }
        }

        private void SiftDown(int index)
        {
            while (true)
            {
                int left = index * 2 + 1;
                if (left >= _count)
                {
                    break;
                }

                int smallest = left;
                int right = left + 1;
                if (right < _count && Less(right, left))
                {
                    smallest = right;
                }

                if (!Less(smallest, index))
                {
                    break;
                }

                Swap(index, smallest);
                index = smallest;
            }
        }

        private void Swap(int a, int b)
        {
            Node t = _nodes[a];
            _nodes[a] = _nodes[b];
            _nodes[b] = t;
        }
    }
}
