using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>
    /// Collects bricks changed by edits and distributes them to independent consumers (<see cref="DirtyChannel"/>),
    /// for example the remesher (T-04) and the data store (T-06), so each can drain changes at its own pace.
    /// </summary>
    /// <remarks>
    /// Writers (main thread or jobs) add to a pending set. <see cref="Flush"/> on the main thread copies pending
    /// bricks into every channel and increments <see cref="Revision"/>.
    /// </remarks>
    public sealed class DirtyTracker : IDisposable
    {
        private NativeParallelHashSet<int3> _pending;
        private readonly List<DirtyChannel> _channels = new List<DirtyChannel>();

        /// <summary>Creates a tracker.</summary>
        /// <param name="capacity">Initial capacity of the pending set.</param>
        public DirtyTracker(int capacity = 1024)
        {
            _pending = new NativeParallelHashSet<int3>(capacity, Allocator.Persistent);
        }

        /// <summary>Incremented by every <see cref="Flush"/> that delivered at least one brick.</summary>
        public long Revision { get; private set; }

        /// <summary>Bricks marked since the last flush.</summary>
        public int PendingCount => _pending.Count();

        /// <summary>Marks one brick as changed.</summary>
        public void MarkDirty(int3 brick) => _pending.Add(brick);

        /// <summary>Marks every brick of an inclusive brick range as changed.</summary>
        public void MarkDirty(IntAabb bricks)
        {
            for (int z = bricks.Min.z; z <= bricks.Max.z; z++)
            {
                for (int y = bricks.Min.y; y <= bricks.Max.y; y++)
                {
                    for (int x = bricks.Min.x; x <= bricks.Max.x; x++)
                    {
                        _pending.Add(new int3(x, y, z));
                    }
                }
            }
        }

        /// <summary>Makes room so a job can add <paramref name="additional"/> bricks through <see cref="AsParallelWriter"/>.</summary>
        public void EnsureCapacity(int additional)
        {
            int needed = _pending.Count() + additional;
            if (_pending.Capacity < needed)
            {
                _pending.Capacity = needed;
            }
        }

        /// <summary>Writer for jobs. Call <see cref="EnsureCapacity"/> before scheduling: the writer cannot grow.</summary>
        public NativeParallelHashSet<int3>.ParallelWriter AsParallelWriter() => _pending.AsParallelWriter();

        /// <summary>Creates a consumer that receives every brick flushed from now on.</summary>
        /// <param name="name">Name for diagnostics.</param>
        public DirtyChannel CreateChannel(string name)
        {
            var channel = new DirtyChannel(name, this);
            _channels.Add(channel);
            return channel;
        }

        internal void RemoveChannel(DirtyChannel channel) => _channels.Remove(channel);

        /// <summary>Delivers pending bricks to all channels and clears the pending set.</summary>
        public void Flush()
        {
            if (_pending.IsEmpty)
            {
                return;
            }

            foreach (DirtyChannel channel in _channels)
            {
                channel.AddAll(_pending);
            }

            _pending.Clear();
            Revision++;
        }

        /// <summary>Disposes the tracker and all its channels.</summary>
        public void Dispose()
        {
            for (int i = _channels.Count - 1; i >= 0; i--)
            {
                _channels[i].Dispose();
            }

            if (_pending.IsCreated)
            {
                _pending.Dispose();
            }
        }
    }

    /// <summary>One consumer's set of changed bricks. Created by <see cref="DirtyTracker.CreateChannel"/>.</summary>
    public sealed class DirtyChannel : IDisposable
    {
        private NativeParallelHashSet<int3> _set;
        private DirtyTracker _owner;

        internal DirtyChannel(string name, DirtyTracker owner)
        {
            Name = name;
            _owner = owner;
            _set = new NativeParallelHashSet<int3>(256, Allocator.Persistent);
        }

        /// <summary>Name for diagnostics.</summary>
        public string Name { get; }

        /// <summary>Number of changed bricks not yet drained.</summary>
        public int Count => _set.IsCreated ? _set.Count() : 0;

        /// <summary>True if the brick changed and was not drained yet.</summary>
        public bool Contains(int3 brick) => _set.Contains(brick);

        /// <summary>Moves all changed bricks into <paramref name="output"/>, sorted by Morton order (deterministic), and empties the channel.</summary>
        public void Drain(NativeList<int3> output)
        {
            int start = output.Length;
            foreach (int3 brick in _set)
            {
                output.Add(brick);
            }

            _set.Clear();
            output.AsArray().GetSubArray(start, output.Length - start).Sort(new MortonComparer());
        }

        /// <summary>Discards all changed bricks.</summary>
        public void Clear() => _set.Clear();

        internal void AddAll(NativeParallelHashSet<int3> bricks)
        {
            foreach (int3 brick in bricks)
            {
                _set.Add(brick);
            }
        }

        /// <summary>Stops receiving changes and frees the channel.</summary>
        public void Dispose()
        {
            _owner?.RemoveChannel(this);
            _owner = null;
            if (_set.IsCreated)
            {
                _set.Dispose();
            }
        }

        private struct MortonComparer : IComparer<int3>
        {
            public int Compare(int3 a, int3 b) => Morton.EncodeSigned3(a).CompareTo(Morton.EncodeSigned3(b));
        }
    }
}
