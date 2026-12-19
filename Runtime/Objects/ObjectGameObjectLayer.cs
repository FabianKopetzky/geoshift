using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Assets;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>
    /// Streams GameObject-mode objects and world elements with the With chunk rule (T-30, PO-05, WE-01): when a chunk
    /// activates, its placements are instantiated from a <see cref="PrefabInstancePool"/> (per prefab, within the frame
    /// budget) with their transform, layer, tag and active state; when it unloads they return to the pool. Objects spanning
    /// chunks are reference counted by GUID and placed once (CH-05, WE-03). Loads within the terrain's visual radius.
    /// </summary>
    public sealed class ObjectGameObjectLayer : IChunkLayer
    {
        private readonly IChunkSource _source;
        private readonly PrefabInstancePool _pool;
        private readonly NativeScope _scope;
        private readonly Dictionary<ulong, Shared> _shared = new Dictionary<ulong, Shared>(64);
        private readonly Stack<Shared> _freeShared = new Stack<Shared>(32);
        private readonly Stack<LoadSlot> _slots = new Stack<LoadSlot>(8);
        private readonly List<LoadSlot> _allSlots = new List<LoadSlot>(8);
        private readonly List<LoadSlot> _draining = new List<LoadSlot>(4);
        private readonly Stack<ChunkObjects> _records = new Stack<ChunkObjects>(64);
        private int _recordHighWater = 16;
        private readonly Dictionary<ulong, GameObject> _byKey = new Dictionary<ulong, GameObject>(64);
        private int _activeChunks;
        private bool _disposed;

        private sealed class LoadSlot
        {
            public readonly ChunkReadRequest Request = new ChunkReadRequest();
            public NativeList<Item> Items = new NativeList<Item>(32, Allocator.Persistent);
            public NativeArray<int> Ok = new NativeArray<int>(1, Allocator.Persistent);
            public JobHandle Job;
            public bool Busy;
            public IntPtr Token;
        }

        private sealed class ChunkObjects
        {
            public readonly List<GameObject> Instances = new List<GameObject>(16);
            public readonly List<int> Prefabs = new List<int>(16);
            public readonly List<ulong> Keys = new List<ulong>(16);
            public readonly List<ulong> SharedKeys = new List<ulong>(16);
            public readonly List<int> Requested = new List<int>(16);
            public LoadSlot Slot;
            public int Next;
            public bool Counted;
        }

        private sealed class Shared
        {
            public GameObject Instance;
            public int Prefab;
            public int Refs;
        }

        private struct Item
        {
            public ulong Key;
            public int Prefab;
            public int Tag;
            public int Layer;
            public int Flags;
            public float4x4 Matrix;
        }

        /// <summary>Creates the layer.</summary>
        /// <param name="source">Where blobs come from.</param>
        /// <param name="pool">The instance pool (owned by the caller, shared with the element layer).</param>
        /// <param name="scope">Optional owner that tracks native buffers.</param>
        public ObjectGameObjectLayer(IChunkSource source, PrefabInstancePool pool, NativeScope scope = null)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _pool = pool ?? throw new ArgumentNullException(nameof(pool));
            _scope = scope;
        }

        /// <inheritdoc/>
        public string Name => "Object GameObjects";

        /// <summary>Runtime enabled states (T-33): an object's instance is activated or deactivated by its override.</summary>
        public ObjectOverrides Overrides { get; set; }

        /// <summary>The live instance of a GameObject-mode object, if its chunk is loaded (T-33).</summary>
        public bool TryGetInstance(ulong key, out GameObject instance) => _byKey.TryGetValue(key, out instance) && instance != null;

        /// <summary>Activates or deactivates a loaded object's instance (T-33).</summary>
        public void SetEnabled(ulong key, bool enabled)
        {
            if (_byKey.TryGetValue(key, out GameObject go) && go != null)
            {
                go.SetActive(enabled);
            }
        }

        /// <summary>Chunks whose GameObjects are placed.</summary>
        public int ActiveChunkCount => _activeChunks;

        /// <summary>Placed instances (spanning objects count once).</summary>
        public int ActiveInstanceCount { get; private set; }

        /// <summary>References of a spanning object (0 if absent).</summary>
        public int SharedRefCount(ulong key) => _shared.TryGetValue(key, out Shared s) ? s.Refs : 0;

        /// <inheritdoc/>
        public float GetRadius(in LayerRadii radii) => radii.TerrainVisual;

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
            ChunkObjects c = _records.Count > 0 ? _records.Pop() : new ChunkObjects();
            c.Next = 0;
            c.Counted = false;
            c.Slot = _slots.Count > 0 ? _slots.Pop() : CreateSlot();
            entry.LayerData = c;
            JobHandle read = _source.BeginRead(c.Slot.Request, entry.Chunk, BakeLayers.Objects);
            c.Slot.Job = new DecodeJob { Raw = c.Slot.Request.Raw, Items = c.Slot.Items, Ok = c.Slot.Ok }.Schedule(read);
            c.Slot.Busy = true;
        }

        /// <inheritdoc/>
        public bool PollLoaded(ChunkEntry entry, out bool failed)
        {
            var c = (ChunkObjects)entry.LayerData;
            failed = false;
            if (!c.Slot.Job.IsCompleted)
            {
                return false;
            }

            Finish(c.Slot);
            failed = c.Slot.Request.Status != ChunkReadStatus.Ready || c.Slot.Ok[0] == 0;
            if (!failed)
            {
                NativeList<Item> items = c.Slot.Items;
                for (int i = 0; i < items.Length; i++)
                {
                    _pool.Provider.Request(items[i].Prefab);
                    c.Requested.Add(items[i].Prefab);
                }
            }

            return true;
        }

        /// <inheritdoc/>
        public bool Activate(ChunkEntry entry, FrameBudget budget)
        {
            var c = (ChunkObjects)entry.LayerData;
            if (!c.Counted)
            {
                c.Counted = true;
                _activeChunks++;
                Reserve(c);
            }

            NativeList<Item> items = c.Slot.Items;
            int first = c.Next;
            while (c.Next < items.Length)
            {
                Item item = items[c.Next];
                if (!_pool.Provider.IsReady(item.Prefab) && (uint)item.Prefab < (uint)_pool.Provider.PrefabCount)
                {
                    return false; // an asynchronous provider is still loading the prefab
                }

                if (c.Next > first && budget != null && budget.IsExhausted)
                {
                    return false;
                }

                c.Next++;
                bool active = (item.Flags & ObjectInstanceFlags.Inactive) == 0;
                if (Overrides != null && Overrides.Count > 0)
                {
                    active = Overrides.IsEnabled(item.Key, active);
                }

                if ((item.Flags & ObjectInstanceFlags.Shared) != 0)
                {
                    c.SharedKeys.Add(item.Key);
                    if (_shared.TryGetValue(item.Key, out Shared s))
                    {
                        s.Refs++;
                        continue;
                    }

                    s = _freeShared.Count > 0 ? _freeShared.Pop() : new Shared();
                    s.Refs = 1;
                    s.Prefab = item.Prefab;
                    s.Instance = _pool.Acquire(item.Prefab, item.Matrix, item.Layer, item.Tag, active);
                    ActiveInstanceCount += s.Instance != null ? 1 : 0;
                    _shared.Add(item.Key, s);
                    if (s.Instance != null)
                    {
                        _byKey[item.Key] = s.Instance;
                    }
                    continue;
                }

                GameObject go = _pool.Acquire(item.Prefab, item.Matrix, item.Layer, item.Tag, active);
                if (go != null)
                {
                    c.Instances.Add(go);
                    c.Prefabs.Add(item.Prefab);
                    c.Keys.Add(item.Key);
                    _byKey[item.Key] = go;
                    ActiveInstanceCount++;
                }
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
        private void Reserve(ChunkObjects c)
        {
            if (c.Instances.Capacity < _recordHighWater)
            {
                c.Instances.Capacity = _recordHighWater;
            }

            if (c.Prefabs.Capacity < _recordHighWater)
            {
                c.Prefabs.Capacity = _recordHighWater;
            }

            if (c.Keys.Capacity < _recordHighWater)
            {
                c.Keys.Capacity = _recordHighWater;
            }

            if (c.SharedKeys.Capacity < _recordHighWater)
            {
                c.SharedKeys.Capacity = _recordHighWater;
            }
        }

        private void RecordHighWater(ChunkObjects c)
        {
            _recordHighWater = Math.Max(_recordHighWater, Math.Max(Math.Max(c.Instances.Count, c.Prefabs.Count), Math.Max(c.Keys.Count, c.SharedKeys.Count)));
        }

        /// <inheritdoc/>
        public void Deactivate(ChunkEntry entry)
        {
        }

        /// <inheritdoc/>
        public void Release(ChunkEntry entry)
        {
            if (!(entry.LayerData is ChunkObjects c))
            {
                return;
            }

            entry.LayerData = null;
            if (c.Counted)
            {
                _activeChunks--;
                c.Counted = false;
            }

            for (int i = 0; i < c.Instances.Count; i++)
            {
                _byKey.Remove(c.Keys[i]);
                _pool.Release(c.Prefabs[i], c.Instances[i]);
            }

            ActiveInstanceCount -= c.Instances.Count;
            c.Instances.Clear();
            c.Prefabs.Clear();
            c.Keys.Clear();
            for (int i = 0; i < c.SharedKeys.Count; i++)
            {
                ulong key = c.SharedKeys[i];
                if (!_shared.TryGetValue(key, out Shared s) || --s.Refs > 0)
                {
                    continue;
                }

                if (s.Instance != null)
                {
                    _byKey.Remove(key);
                    _pool.Release(s.Prefab, s.Instance);
                    ActiveInstanceCount--;
                }

                s.Instance = null;
                _shared.Remove(key);
                _freeShared.Push(s);
            }

            c.SharedKeys.Clear();
            for (int i = 0; i < c.Requested.Count; i++)
            {
                _pool.Provider.Release(c.Requested[i]);
            }

            c.Requested.Clear();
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

        /// <summary>Waits for loads in flight and frees native memory (instances belong to the caller's pool).</summary>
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
            _byKey.Clear();
        }

        private LoadSlot CreateSlot()
        {
            var slot = new LoadSlot();
            if (_scope != null)
            {
                slot.Token = _scope.TrackContainer("Objects.GameObjects", slot.Items.Capacity * 96L);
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
                    if (inst.Mode != (byte)ObjectBatchMode.GameObject || inst.Prefab < 0)
                    {
                        continue;
                    }

                    Items.Add(new Item { Key = inst.Key, Prefab = inst.Prefab, Tag = inst.Tag, Layer = inst.Layer, Flags = inst.Flags, Matrix = inst.Matrix.ToFloat4x4() });
                }

                Ok[0] = 1;
            }
        }
    }
}
