using System;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Tracks native allocations by tag so tests and debug views can find leaks. Every owner of native memory
    /// (fields, meshers, streamers) allocates through a scope it was given, and frees through it.
    /// </summary>
    /// <remarks>
    /// There is no global scope (PK-04): a <c>WorldInstance</c> or a test owns one and passes it down.
    /// Tracking costs one dictionary operation per allocation, so allocate in bulk (one block per brick, not per voxel).
    /// Thread safe: allocations may be made from worker threads.
    /// </remarks>
    public sealed unsafe class NativeScope : IDisposable
    {
        private struct Entry
        {
            public string Tag;
            public long Bytes;
            public Allocator Allocator;
            public bool OwnedRaw;
        }

        /// <summary>Totals for one tag.</summary>
        public struct TagStats
        {
            /// <summary>The tag.</summary>
            public string Tag;

            /// <summary>Number of live allocations.</summary>
            public int Count;

            /// <summary>Live bytes.</summary>
            public long Bytes;
        }

        private readonly Dictionary<IntPtr, Entry> _live = new Dictionary<IntPtr, Entry>();
        private readonly object _lock = new object();
        private long _liveBytes;
        private long _peakBytes;
        private long _nextToken;

        /// <summary>Creates a scope.</summary>
        /// <param name="name">Owner name shown in reports, for example the world name.</param>
        public NativeScope(string name)
        {
            Name = name ?? "NativeScope";
        }

        /// <summary>Owner name shown in reports.</summary>
        public string Name { get; }

        /// <summary>Number of live tracked allocations.</summary>
        public int LiveAllocationCount
        {
            get
            {
                lock (_lock)
                {
                    return _live.Count;
                }
            }
        }

        /// <summary>Live tracked bytes.</summary>
        public long LiveBytes
        {
            get
            {
                lock (_lock)
                {
                    return _liveBytes;
                }
            }
        }

        /// <summary>Highest value <see cref="LiveBytes"/> has reached.</summary>
        public long PeakBytes
        {
            get
            {
                lock (_lock)
                {
                    return _peakBytes;
                }
            }
        }

        /// <summary>Allocates a tracked <see cref="NativeArray{T}"/>. Free it with <see cref="Free{T}(ref NativeArray{T})"/>.</summary>
        /// <param name="length">Element count, at least 1.</param>
        /// <param name="allocator">Allocator; usually <see cref="Allocator.Persistent"/>.</param>
        /// <param name="tag">Category for reports, for example <c>Field.Brick</c>.</param>
        /// <param name="options">Whether to clear the memory.</param>
        public NativeArray<T> AllocateArray<T>(int length, Allocator allocator, string tag,
            NativeArrayOptions options = NativeArrayOptions.ClearMemory) where T : unmanaged
        {
            if (length <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(length), "Tracked arrays need at least one element.");
            }

            var array = new NativeArray<T>(length, allocator, options);
            Add(NativeArrayUnsafeUtility.GetUnsafeBufferPointerWithoutChecks(array), (long)length * sizeof(T), allocator, tag, false);
            return array;
        }

        /// <summary>Disposes a tracked array and stops tracking it. The array is reset to default.</summary>
        /// <exception cref="InvalidOperationException">The array was not allocated through this scope.</exception>
        public void Free<T>(ref NativeArray<T> array) where T : unmanaged
        {
            if (!array.IsCreated)
            {
                return;
            }

            Remove(NativeArrayUnsafeUtility.GetUnsafeBufferPointerWithoutChecks(array));
            array.Dispose();
            array = default;
        }

        /// <summary>Allocates a tracked raw block. Free it with <see cref="Free(void*)"/>.</summary>
        /// <param name="bytes">Size in bytes, at least 1.</param>
        /// <param name="alignment">Alignment in bytes (power of two).</param>
        /// <param name="allocator">Allocator; usually <see cref="Allocator.Persistent"/>.</param>
        /// <param name="tag">Category for reports.</param>
        /// <param name="clear">Whether to zero the memory.</param>
        public void* Malloc(long bytes, int alignment, Allocator allocator, string tag, bool clear = false)
        {
            if (bytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(bytes));
            }

            void* ptr = UnsafeUtility.MallocTracked(bytes, alignment, allocator, 0);
            if (clear)
            {
                UnsafeUtility.MemClear(ptr, bytes);
            }

            Add(ptr, bytes, allocator, tag, true);
            return ptr;
        }

        /// <summary>Frees a block from <see cref="Malloc"/>.</summary>
        /// <exception cref="InvalidOperationException">The block was not allocated through this scope.</exception>
        public void Free(void* ptr)
        {
            if (ptr == null)
            {
                return;
            }

            Entry entry = Remove(ptr);
            UnsafeUtility.FreeTracked(ptr, entry.Allocator);
        }

        /// <summary>
        /// Starts tracking memory allocated elsewhere (for example the buffer of a hash map), keyed by any unique pointer.
        /// Call <see cref="Untrack"/> before freeing it.
        /// </summary>
        public void Track(void* key, long bytes, Allocator allocator, string tag) => Add(key, bytes, allocator, tag, false);

        /// <summary>Stops tracking memory registered with <see cref="Track"/>. Does not free it.</summary>
        public void Untrack(void* key) => Remove(key);

        /// <summary>
        /// Registers memory owned by a container that hides its pointer (hash maps, lists) for accounting.
        /// Returns a token for <see cref="UpdateContainer"/> and <see cref="UntrackContainer"/>.
        /// </summary>
        /// <param name="tag">Category for reports.</param>
        /// <param name="bytes">Current size estimate.</param>
        public IntPtr TrackContainer(string tag, long bytes)
        {
            IntPtr token;
            lock (_lock)
            {
                token = (IntPtr)(-(++_nextToken));
            }

            Add((void*)token, bytes, Allocator.Persistent, tag, false);
            return token;
        }

        /// <summary>Updates the size estimate of a container registered with <see cref="TrackContainer"/>.</summary>
        public void UpdateContainer(IntPtr token, long bytes)
        {
            lock (_lock)
            {
                if (_live.TryGetValue(token, out Entry entry))
                {
                    _liveBytes += bytes - entry.Bytes;
                    _peakBytes = Math.Max(_peakBytes, _liveBytes);
                    entry.Bytes = bytes;
                    _live[token] = entry;
                }
            }
        }

        /// <summary>Stops tracking a container registered with <see cref="TrackContainer"/>.</summary>
        public void UntrackContainer(IntPtr token) => Remove((void*)token);

        /// <summary>Live allocations grouped by tag, sorted by bytes (largest first).</summary>
        public List<TagStats> GetTagStats()
        {
            var byTag = new Dictionary<string, TagStats>();
            lock (_lock)
            {
                foreach (Entry e in _live.Values)
                {
                    byTag.TryGetValue(e.Tag, out TagStats s);
                    s.Tag = e.Tag;
                    s.Count++;
                    s.Bytes += e.Bytes;
                    byTag[e.Tag] = s;
                }
            }

            var list = new List<TagStats>(byTag.Values);
            list.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            return list;
        }

        /// <summary>Human-readable summary of live allocations by tag.</summary>
        public string Report()
        {
            var sb = new StringBuilder();
            sb.Append(Name).Append(": ").Append(LiveAllocationCount).Append(" live allocations, ")
                .Append(LiveBytes).Append(" bytes (peak ").Append(PeakBytes).Append(')');
            foreach (TagStats s in GetTagStats())
            {
                sb.Append("\n  ").Append(s.Tag).Append(": ").Append(s.Count).Append(" x, ").Append(s.Bytes).Append(" bytes");
            }

            return sb.ToString();
        }

        /// <summary>Throws if any tracked allocation is still live. Intended for tests.</summary>
        /// <exception cref="InvalidOperationException">With a report of the leaked tags.</exception>
        public void AssertNoLeaks()
        {
            if (LiveAllocationCount > 0)
            {
                throw new InvalidOperationException("Native memory leak. " + Report());
            }
        }

        /// <summary>
        /// Ends the scope. Leaked raw blocks from <see cref="Malloc"/> are freed and reported as an error;
        /// leaked arrays and externally tracked memory are only reported, because their owners must dispose them.
        /// </summary>
        public void Dispose()
        {
            List<IntPtr> raw = null;
            lock (_lock)
            {
                if (_live.Count == 0)
                {
                    return;
                }

                WorldLog.Error("Memory", "Native memory leak at scope end. " + ReportUnlocked());
                foreach (KeyValuePair<IntPtr, Entry> pair in _live)
                {
                    if (pair.Value.OwnedRaw)
                    {
                        (raw ??= new List<IntPtr>()).Add(pair.Key);
                    }
                }
            }

            if (raw != null)
            {
                foreach (IntPtr ptr in raw)
                {
                    Free((void*)ptr);
                }
            }
        }

        private string ReportUnlocked()
        {
            var sb = new StringBuilder();
            sb.Append(Name).Append(": ").Append(_live.Count).Append(" live allocations, ").Append(_liveBytes).Append(" bytes");
            return sb.ToString();
        }

        private void Add(void* ptr, long bytes, Allocator allocator, string tag, bool ownedRaw)
        {
            if (ptr == null)
            {
                throw new ArgumentNullException(nameof(ptr));
            }

            lock (_lock)
            {
                var key = (IntPtr)ptr;
                if (_live.ContainsKey(key))
                {
                    throw new InvalidOperationException("Allocation already tracked by " + Name + ".");
                }

                _live.Add(key, new Entry { Tag = tag ?? "Untagged", Bytes = bytes, Allocator = allocator, OwnedRaw = ownedRaw });
                _liveBytes += bytes;
                if (_liveBytes > _peakBytes)
                {
                    _peakBytes = _liveBytes;
                }
            }
        }

        private Entry Remove(void* ptr)
        {
            lock (_lock)
            {
                var key = (IntPtr)ptr;
                if (!_live.TryGetValue(key, out Entry entry))
                {
                    throw new InvalidOperationException("Allocation not tracked by " + Name + " (double free or wrong scope).");
                }

                _live.Remove(key);
                _liveBytes -= entry.Bytes;
                return entry;
            }
        }
    }
}
