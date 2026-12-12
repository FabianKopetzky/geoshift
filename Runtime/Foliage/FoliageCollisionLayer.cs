using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Colliders;
using LowPolyWorldbuilder.Wind;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// Colliders of collidable foliage types (T-29, FO-12): within the collision radius
    /// (<see cref="LayerRadii.TerrainCollision"/>), every instance of a type with a <see cref="FoliageCollisionMode"/>
    /// gets pooled proxies from the <see cref="ColliderProxyPool"/> it shares with placed objects. Types with Grass wind
    /// never collide.
    /// </summary>
    public sealed class FoliageCollisionLayer : IChunkLayer
    {
        private readonly IChunkSource _source;
        private readonly ColliderProxyPool _pool;
        private readonly NativeScope _scope;
        private readonly List<List<ColliderTemplate>> _templates = new List<List<ColliderTemplate>>();
        private readonly List<int> _layers = new List<int>();
        private readonly Stack<LoadSlot> _slots = new Stack<LoadSlot>(8);
        private readonly List<LoadSlot> _allSlots = new List<LoadSlot>(8);
        private readonly List<LoadSlot> _draining = new List<LoadSlot>(4);
        private readonly Stack<ChunkColliders> _records = new Stack<ChunkColliders>(64);
        private NativeArray<int> _collidable;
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
            public readonly List<ColliderProxy> Proxies = new List<ColliderProxy>(32);
            public LoadSlot Slot;
            public int Next;
            public bool Counted;
        }

        private struct Item
        {
            public int TypeVariant;
            public float4x4 Matrix;
        }

        /// <summary>Creates the layer for a world's registered foliage types.</summary>
        /// <param name="source">Where blobs come from.</param>
        /// <param name="types">The world's foliage types (index = baked type ID).</param>
        /// <param name="pool">The proxy pool (owned by the caller, shared with placed objects).</param>
        /// <param name="scope">Optional owner that tracks native buffers.</param>
        public FoliageCollisionLayer(IChunkSource source, IReadOnlyList<FoliageType> types, ColliderProxyPool pool, NativeScope scope = null)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _pool = pool ?? throw new ArgumentNullException(nameof(pool));
            _scope = scope;
            int count = types?.Count ?? 0;
            _collidable = new NativeArray<int>(math.max(1, count) * FoliageInstance.MaxVariants, Allocator.Persistent);
            for (int i = 0; i < _collidable.Length; i++)
            {
                _templates.Add(null);
            }

            for (int t = 0; t < count; t++)
            {
                FoliageType type = types[t];
                _layers.Add(type != null ? type.Layer : 0);
                if (type == null || type.Collision == FoliageCollisionMode.None || type.WindMode == WindMode.Grass)
                {
                    continue;
                }

                for (int v = 0; v < type.Variants.Count && v < FoliageInstance.MaxVariants; v++)
                {
                    List<ColliderTemplate> list = TemplatesFor(type.Collision, type.Variants[v]);
                    if (list.Count == 0)
                    {
                        continue;
                    }

                    int tv = t * FoliageInstance.MaxVariants + v;
                    _templates[tv] = list;
                    _collidable[tv] = 1;
                    HasColliders = true;
                }
            }
        }

        /// <inheritdoc/>
        public string Name => "Foliage Collision";

        /// <summary>True if any type collides (otherwise the layer need not be added).</summary>
        public bool HasColliders { get; }

        /// <summary>Chunks whose foliage colliders are active.</summary>
        public int ActiveChunkCount => _activeChunks;

        /// <summary>Proxies held by this layer.</summary>
        public int ActiveProxyCount { get; private set; }

        /// <inheritdoc/>
        public float GetRadius(in LayerRadii radii) => radii.TerrainCollision;

        /// <inheritdoc/>
        public bool HasData(ChunkCoord chunk) => HasColliders && _source.HasChunk(chunk, BakeLayers.Foliage);

        /// <summary>
        /// The collider templates of a variant: Mesh uses the prefab's colliders; Capsule and Box use the prefab's first
        /// capsule or box collider, otherwise a trunk capsule or a box around the variant's bounds.
        /// </summary>
        public static List<ColliderTemplate> TemplatesFor(FoliageCollisionMode mode, FoliageVariant variant)
        {
            var list = new List<ColliderTemplate>(2);
            if (variant == null || mode == FoliageCollisionMode.None)
            {
                return list;
            }

            Bounds bounds = variant.Meshes != null && !variant.Meshes.IsEmpty ? variant.Meshes.Bounds : new Bounds(new Vector3(0f, 1f, 0f), new Vector3(1f, 2f, 1f));
            GameObject prefab = variant.Prefab;
            Matrix4x4 toRoot = prefab != null ? prefab.transform.worldToLocalMatrix : Matrix4x4.identity;
            switch (mode)
            {
                case FoliageCollisionMode.Mesh:
                    if (ColliderTemplate.Extract(prefab, list) == 0)
                    {
                        list.Add(ColliderTemplate.BoxAround(bounds));
                    }

                    break;
                case FoliageCollisionMode.Capsule:
                {
                    CapsuleCollider capsule = prefab != null ? prefab.GetComponentInChildren<CapsuleCollider>() : null;
                    float radius = Mathf.Clamp(0.08f * Mathf.Max(bounds.size.x, bounds.size.z), 0.1f, 1f);
                    list.Add(capsule != null ? ColliderTemplate.FromCollider(capsule, toRoot) : ColliderTemplate.Trunk(radius, bounds.min.y, bounds.max.y));
                    break;
                }

                case FoliageCollisionMode.Box:
                {
                    BoxCollider box = prefab != null ? prefab.GetComponentInChildren<BoxCollider>() : null;
                    list.Add(box != null ? ColliderTemplate.FromCollider(box, toRoot) : ColliderTemplate.BoxAround(bounds));
                    break;
                }
            }

            return list;
        }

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
            JobHandle read = _source.BeginRead(c.Slot.Request, entry.Chunk, BakeLayers.Foliage);
            c.Slot.Job = new DecodeJob { Raw = c.Slot.Request.Raw, Collidable = _collidable, Items = c.Slot.Items, Ok = c.Slot.Ok }.Schedule(read);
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
                List<ColliderTemplate> templates = _templates[item.TypeVariant];
                int layer = _layers[item.TypeVariant >> FoliageInstance.VariantBits];
                for (int t = 0; t < templates.Count; t++)
                {
                    c.Proxies.Add(_pool.Acquire(templates[t], item.Matrix, layer));
                    ActiveProxyCount++;
                }
            }

            _slots.Push(c.Slot);
            c.Slot = null;
            return true;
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

            for (int i = 0; i < c.Proxies.Count; i++)
            {
                _pool.Release(c.Proxies[i]);
            }

            ActiveProxyCount -= c.Proxies.Count;
            c.Proxies.Clear();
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

        /// <summary>Waits for loads in flight and frees native memory (proxies belong to the caller's pool).</summary>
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
            if (_collidable.IsCreated)
            {
                _collidable.Dispose();
            }
        }

        private LoadSlot CreateSlot()
        {
            var slot = new LoadSlot();
            if (_scope != null)
            {
                slot.Token = _scope.TrackContainer("Foliage.Collision", slot.Items.Capacity * 68L);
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
            [ReadOnly] public NativeArray<int> Collidable;
            public NativeList<Item> Items;
            public NativeArray<int> Ok;

            public void Execute()
            {
                Items.Clear();
                Ok[0] = 0;
                if (Raw.Length == 0 || !FoliageBlob.TryRead(Raw.AsArray(), out FoliageBlobHeader header, out _, out NativeArray<FoliageInstance> instances))
                {
                    return;
                }

                FoliageQuantizer q = header.Quantizer;
                for (int i = 0; i < instances.Length; i++)
                {
                    FoliageInstance inst = instances[i];
                    int tv = inst.TypeVariant;
                    if (tv >= Collidable.Length || Collidable[tv] == 0)
                    {
                        continue;
                    }

                    Items.Add(new Item { TypeVariant = tv, Matrix = float4x4.TRS(q.Decode(inst), inst.GetRotation(), inst.GetScale()) });
                }

                Ok[0] = 1;
            }
        }
    }
}
