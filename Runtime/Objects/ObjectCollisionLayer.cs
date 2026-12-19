using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Colliders;
using LowPolyWorldbuilder.Streaming.Instancing;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>
    /// Collider proxies of Merged and Instanced objects (T-29, PO-06): loads within the collision radius
    /// (<see cref="LayerRadii.TerrainCollision"/>), so visual and collision distances are independent. Each object's
    /// collider templates are applied to pooled proxies from a <see cref="ColliderProxyPool"/>; objects spanning chunks
    /// are reference counted by GUID and get their proxies once.
    /// </summary>
    public sealed class ObjectCollisionLayer : IChunkLayer
    {
        private readonly IChunkSource _source;
        private readonly WorldObjectRegistry _registry;
        private readonly ColliderProxyPool _pool;
        private readonly NativeScope _scope;
        private readonly Dictionary<ulong, SharedColliders> _shared = new Dictionary<ulong, SharedColliders>(64);
        private readonly Stack<SharedColliders> _freeShared = new Stack<SharedColliders>(64);
        private readonly Stack<LoadSlot> _slots = new Stack<LoadSlot>(8);
        private readonly List<LoadSlot> _allSlots = new List<LoadSlot>(8);
        private readonly List<LoadSlot> _draining = new List<LoadSlot>(4);
        private readonly Stack<ChunkColliders> _records = new Stack<ChunkColliders>(64);
        private int _recordHighWater = 16;
        private NativeArray<int> _colliderCounts;
        private readonly List<ChunkColliders> _active = new List<ChunkColliders>(64);
        private int _activeChunks;
        private bool _disposed;

        private sealed class LoadSlot
        {
            public readonly ChunkReadRequest Request = new ChunkReadRequest();
            public NativeList<Item> Items = new NativeList<Item>(64, Allocator.Persistent);
            public NativeArray<int> Ok = new NativeArray<int>(1, Allocator.Persistent);
            public JobHandle Job;
            public bool Busy;
            public IntPtr Token;
        }

        private sealed class ChunkColliders
        {
            public readonly List<ColliderProxy> Proxies = new List<ColliderProxy>(16);
            public readonly List<ulong> ProxyKeys = new List<ulong>(16);
            public readonly List<ulong> SharedKeys = new List<ulong>(16);
            public LoadSlot Slot;
            public int ActiveIndex = -1;
            public int Next;
            public bool Counted;
        }

        private sealed class SharedColliders
        {
            public readonly List<ColliderProxy> Proxies = new List<ColliderProxy>(4);
            public int Refs;
        }

        private struct Item
        {
            public ulong Key;
            public int Prototype;
            public int Shared;
            public PackedMatrix Matrix;
        }

        /// <summary>Creates the layer.</summary>
        /// <param name="source">Where blobs come from.</param>
        /// <param name="registry">The world's object registry (prototypes and their collider templates).</param>
        /// <param name="pool">The proxy pool (owned by the caller, shared with foliage).</param>
        /// <param name="scope">Optional owner that tracks native buffers.</param>
        public ObjectCollisionLayer(IChunkSource source, WorldObjectRegistry registry, ColliderProxyPool pool, NativeScope scope = null)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _pool = pool ?? throw new ArgumentNullException(nameof(pool));
            _scope = scope;
            int count = registry.Prototypes.Count;
            _colliderCounts = new NativeArray<int>(math.max(1, count), Allocator.Persistent);
            for (int p = 0; p < count; p++)
            {
                _colliderCounts[p] = registry.Prototypes[p].Colliders?.Count ?? 0;
            }
        }

        /// <inheritdoc/>
        public string Name => "Object Collision";

        /// <summary>True if any prototype has a collider (otherwise the layer need not be added).</summary>
        public bool HasColliders
        {
            get
            {
                for (int i = 0; i < _colliderCounts.Length; i++)
                {
                    if (_colliderCounts[i] > 0)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>Chunks whose colliders are active.</summary>
        public int ActiveChunkCount => _activeChunks;

        /// <summary>Runtime enabled states (T-33): a hidden object's colliders are disabled whenever its chunk loads.</summary>
        public ObjectOverrides Overrides { get; set; }

        /// <summary>Enables or disables an object's colliders in every loaded chunk (T-33).</summary>
        public void SetHidden(ulong key, bool hidden)
        {
            if (_shared.TryGetValue(key, out SharedColliders s))
            {
                Enable(s.Proxies, 0, s.Proxies.Count, !hidden);
            }

            for (int a = 0; a < _active.Count; a++)
            {
                ChunkColliders c = _active[a];
                for (int i = 0; i < c.ProxyKeys.Count; i++)
                {
                    if (c.ProxyKeys[i] == key)
                    {
                        c.Proxies[i].Collider.enabled = !hidden;
                    }
                }
            }
        }

        /// <summary>True if any enabled collider of the object is loaded (tests and queries).</summary>
        public bool HasEnabledColliders(ulong key)
        {
            if (_shared.TryGetValue(key, out SharedColliders s))
            {
                for (int i = 0; i < s.Proxies.Count; i++)
                {
                    if (s.Proxies[i].Collider.enabled)
                    {
                        return true;
                    }
                }
            }

            for (int a = 0; a < _active.Count; a++)
            {
                ChunkColliders c = _active[a];
                for (int i = 0; i < c.ProxyKeys.Count; i++)
                {
                    if (c.ProxyKeys[i] == key && c.Proxies[i].Collider.enabled)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Objects spanning chunks whose colliders are active.</summary>
        public int SharedObjectCount => _shared.Count;

        /// <summary>The reference count of a spanning object's colliders (0 if absent).</summary>
        public int SharedRefCount(ulong key) => _shared.TryGetValue(key, out SharedColliders s) ? s.Refs : 0;

        /// <inheritdoc/>
        public float GetRadius(in LayerRadii radii) => radii.TerrainCollision;

        /// <inheritdoc/>
        public bool HasData(ChunkCoord chunk) => _source.HasChunk(chunk, BakeLayers.Objects);

        /// <inheritdoc/>
        public void BeginFrame()
        {
            for (int i = _draining.Count - 1; i >= 0; i--)
            {
                LoadSlot slot = _draining[i];
                if (!slot.Job.IsCompleted)
                {
                    continue;
                }

                Finish(slot);
                _draining.RemoveAt(i);
                _slots.Push(slot);
            }
        }

        /// <inheritdoc/>
        public void Load(ChunkEntry entry)
        {
            ChunkColliders c = _records.Count > 0 ? _records.Pop() : new ChunkColliders();
            c.Next = 0;
            c.Counted = false;
            c.Slot = _slots.Count > 0 ? _slots.Pop() : CreateSlot();
            entry.LayerData = c;
            JobHandle read = _source.BeginRead(c.Slot.Request, entry.Chunk, BakeLayers.Objects);
            c.Slot.Job = new DecodeJob { Raw = c.Slot.Request.Raw, ColliderCounts = _colliderCounts, Items = c.Slot.Items, Ok = c.Slot.Ok }.Schedule(read);
            c.Slot.Busy = true;
        }

        /// <inheritdoc/>
        public bool PollLoaded(ChunkEntry entry, out bool failed)
        {
            var c = (ChunkColliders)entry.LayerData;
            failed = false;
            if (!c.Slot.Job.IsCompleted)
            {
                return false;
            }

            Finish(c.Slot);
            failed = c.Slot.Request.Status != ChunkReadStatus.Ready || c.Slot.Ok[0] == 0;
            return true;
        }

        /// <inheritdoc/>
        public bool Activate(ChunkEntry entry, FrameBudget budget)
        {
            var c = (ChunkColliders)entry.LayerData;
            if (!c.Counted)
            {
                c.Counted = true;
                _activeChunks++;
                c.ActiveIndex = _active.Count;
                _active.Add(c);
                Reserve(c);
            }

            NativeList<Item> items = c.Slot.Items;
            int first = c.Next;
            while (c.Next < items.Length)
            {
                if (c.Next > first && budget != null && budget.IsExhausted)
                {
                    return false;
                }

                Item item = items[c.Next++];
                ObjectPrototype proto = _registry.Prototypes[item.Prototype];
                float4x4 m = item.Matrix.ToFloat4x4();
                bool hidden = Overrides != null && Overrides.IsHidden(item.Key);
                if (item.Shared == 0)
                {
                    int start = c.Proxies.Count;
                    AddProxies(proto, m, c.Proxies);
                    while (c.ProxyKeys.Count < c.Proxies.Count)
                    {
                        c.ProxyKeys.Add(item.Key);
                    }

                    if (hidden)
                    {
                        Enable(c.Proxies, start, c.Proxies.Count, false);
                    }

                    continue;
                }

                c.SharedKeys.Add(item.Key);
                if (_shared.TryGetValue(item.Key, out SharedColliders s))
                {
                    s.Refs++;
                    continue;
                }

                s = _freeShared.Count > 0 ? _freeShared.Pop() : new SharedColliders();
                s.Refs = 1;
                AddProxies(proto, m, s.Proxies);
                if (hidden)
                {
                    Enable(s.Proxies, 0, s.Proxies.Count, false);
                }

                _shared.Add(item.Key, s);
            }

            RecordHighWater(c);
            _slots.Push(c.Slot);
            c.Slot = null;
            return true;
        }

        /// <summary>
        /// Grows a pooled chunk record's lists to the largest size any record has needed, in one step (T-43): records are
        /// reused in any order, so growing each list on demand would keep allocating long after warm-up.
        /// </summary>
        private void Reserve(ChunkColliders c)
        {
            if (c.Proxies.Capacity < _recordHighWater)
            {
                c.Proxies.Capacity = _recordHighWater;
            }

            if (c.ProxyKeys.Capacity < _recordHighWater)
            {
                c.ProxyKeys.Capacity = _recordHighWater;
            }

            if (c.SharedKeys.Capacity < _recordHighWater)
            {
                c.SharedKeys.Capacity = _recordHighWater;
            }
        }

        private void RecordHighWater(ChunkColliders c)
        {
            _recordHighWater = Math.Max(_recordHighWater, Math.Max(Math.Max(c.Proxies.Count, c.ProxyKeys.Count), c.SharedKeys.Count));
        }

        /// <inheritdoc/>
        public void Deactivate(ChunkEntry entry)
        {
        }

        /// <inheritdoc/>
        public void Release(ChunkEntry entry)
        {
            if (!(entry.LayerData is ChunkColliders c))
            {
                return;
            }

            entry.LayerData = null;
            if (c.Counted)
            {
                _activeChunks--;
                c.Counted = false;
            }

            if (c.ActiveIndex >= 0)
            {
                int last = _active.Count - 1;
                ChunkColliders moved = _active[last];
                _active[c.ActiveIndex] = moved;
                moved.ActiveIndex = c.ActiveIndex;
                _active.RemoveAt(last);
                c.ActiveIndex = -1;
            }

            for (int i = 0; i < c.Proxies.Count; i++)
            {
                _pool.Release(c.Proxies[i]);
            }

            c.Proxies.Clear();
            c.ProxyKeys.Clear();
            for (int i = 0; i < c.SharedKeys.Count; i++)
            {
                ulong key = c.SharedKeys[i];
                if (!_shared.TryGetValue(key, out SharedColliders s) || --s.Refs > 0)
                {
                    continue;
                }

                for (int p = 0; p < s.Proxies.Count; p++)
                {
                    _pool.Release(s.Proxies[p]);
                }

                s.Proxies.Clear();
                _shared.Remove(key);
                _freeShared.Push(s);
            }

            c.SharedKeys.Clear();
            if (c.Slot != null)
            {
                if (c.Slot.Busy)
                {
                    _source.Cancel(c.Slot.Request);
                    _draining.Add(c.Slot);
                }
                else
                {
                    _slots.Push(c.Slot);
                }

                c.Slot = null;
            }

            _records.Push(c);
        }

        /// <inheritdoc/>
        public void EndFrame(FrameBudget budget)
        {
        }

        /// <summary>Waits for loads in flight and frees native memory (proxies go back to the caller's pool).</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (LoadSlot slot in _allSlots)
            {
                slot.Job.Complete();
                if (slot.Busy)
                {
                    Finish(slot);
                }

                slot.Request.Dispose();
                slot.Items.Dispose();
                slot.Ok.Dispose();
                if (_scope != null)
                {
                    _scope.UntrackContainer(slot.Token);
                }
            }

            _allSlots.Clear();
            _slots.Clear();
            _draining.Clear();
            _shared.Clear();
            if (_colliderCounts.IsCreated)
            {
                _colliderCounts.Dispose();
            }
        }

        private static void Enable(List<ColliderProxy> proxies, int start, int end, bool enabled)
        {
            for (int i = start; i < end; i++)
            {
                proxies[i].Collider.enabled = enabled;
            }
        }

        private void AddProxies(ObjectPrototype proto, in float4x4 rootToWorld, List<ColliderProxy> output)
        {
            List<ColliderTemplate> templates = proto.Colliders;
            for (int t = 0; t < templates.Count; t++)
            {
                if (templates[t] != null)
                {
                    output.Add(_pool.Acquire(templates[t], rootToWorld, proto.Layer));
                }
            }
        }

        private LoadSlot CreateSlot()
        {
            var slot = new LoadSlot();
            if (_scope != null)
            {
                slot.Token = _scope.TrackContainer("Objects.Collision", slot.Items.Capacity * 72L);
            }

            _allSlots.Add(slot);
            return slot;
        }

        private void Finish(LoadSlot slot)
        {
            slot.Job.Complete();
            if (slot.Busy)
            {
                _source.EndRead(slot.Request);
                slot.Busy = false;
            }
        }

        [BurstCompile]
        private struct DecodeJob : IJob
        {
            [ReadOnly] public NativeList<byte> Raw;
            [ReadOnly] public NativeArray<int> ColliderCounts;
            public NativeList<Item> Items;
            public NativeArray<int> Ok;

            public void Execute()
            {
                Items.Clear();
                Ok[0] = 0;
                if (Raw.Length == 0 || !ObjectBlob.TryRead(Raw.AsArray(), out _, out NativeArray<ObjectInstanceData> instances, out _, out _, out _))
                {
                    return;
                }

                for (int i = 0; i < instances.Length; i++)
                {
                    ObjectInstanceData inst = instances[i];
                    if (inst.Mode == (byte)ObjectBatchMode.GameObject || (uint)inst.Prototype >= (uint)ColliderCounts.Length || ColliderCounts[inst.Prototype] == 0)
                    {
                        continue;
                    }

                    Items.Add(new Item { Key = inst.Key, Prototype = inst.Prototype, Shared = inst.IsShared ? 1 : 0, Matrix = inst.Matrix });
                }

                Ok[0] = 1;
            }
        }
    }
}
