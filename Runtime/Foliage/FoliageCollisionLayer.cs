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
        private int _recordHighWater = 16;
        private NativeArray<int> _collidable;
        private readonly List<ChunkColliders> _active = new List<ChunkColliders>(64);
        private int _activeChunks;
        private bool _disposed;

        private sealed class LoadSlot
        {
            public readonly ChunkReadRequest Request = new ChunkReadRequest();
            public NativeList<Item> Items = new NativeList<Item>(64, Allocator.Persistent);
            public NativeArray<int> Ok = new NativeArray<int>(1, Allocator.Persistent);
            public NativeList<FoliageRemoval> Removals = new NativeList<FoliageRemoval>(4, Allocator.Persistent);
            public NativeList<int> Matched = new NativeList<int>(4, Allocator.Persistent);
            public NativeList<byte> Skip = new NativeList<byte>(0, Allocator.Persistent);
            public JobHandle Job;
            public bool Busy;
            public IntPtr Token;
        }

        private sealed class ChunkColliders
        {
            public readonly List<ColliderProxy> Proxies = new List<ColliderProxy>(32);
            public readonly List<int> ProxyIndices = new List<int>(32);
            public readonly List<int> ProxyTypes = new List<int>(32);
            public readonly List<float3> ProxyPivots = new List<float3>(32);
            public LoadSlot Slot;
            public ChunkCoord Chunk;
            public int ActiveIndex = -1;
            public int Next;
            public bool Counted;
        }

        private struct Item
        {
            public int Index;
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

        /// <summary>Removed instances (T-33): they get no colliders whenever a chunk loads.</summary>
        public FoliageRemovals Removals { get; set; }

        /// <summary>Enables or disables the colliders of a loaded instance (T-33).</summary>
        public void SetHidden(ChunkCoord chunk, int index, bool hidden)
        {
            for (int a = 0; a < _active.Count; a++)
            {
                ChunkColliders c = _active[a];
                if (!c.Chunk.Equals(chunk))
                {
                    continue;
                }

                for (int i = 0; i < c.ProxyIndices.Count; i++)
                {
                    if (c.ProxyIndices[i] == index)
                    {
                        c.Proxies[i].Collider.enabled = !hidden;
                    }
                }
            }
        }

        /// <summary>
        /// The instance a foliage collider belongs to (for example a raycast hit on a tree, T-33): chunk, blob index, type
        /// index and pivot position.
        /// </summary>
        public bool TryGetInstance(Collider collider, out ChunkCoord chunk, out int index, out int type, out float3 position)
        {
            for (int a = 0; a < _active.Count; a++)
            {
                ChunkColliders c = _active[a];
                for (int i = 0; i < c.Proxies.Count; i++)
                {
                    if (c.Proxies[i].Collider == collider)
                    {
                        chunk = c.Chunk;
                        index = c.ProxyIndices[i];
                        type = c.ProxyTypes[i];
                        position = c.ProxyPivots[i];
                        return true;
                    }
                }
            }

            chunk = default;
            index = -1;
            type = -1;
            position = default;
            return false;
        }

        /// <summary>Type index and pivot of a loaded collidable instance (T-33).</summary>
        public bool TryGetInstance(ChunkCoord chunk, int index, out int type, out float3 position)
        {
            for (int a = 0; a < _active.Count; a++)
            {
                ChunkColliders c = _active[a];
                if (!c.Chunk.Equals(chunk))
                {
                    continue;
                }

                for (int i = 0; i < c.ProxyIndices.Count; i++)
                {
                    if (c.ProxyIndices[i] == index)
                    {
                        type = c.ProxyTypes[i];
                        position = c.ProxyPivots[i];
                        return true;
                    }
                }
            }

            type = -1;
            position = default;
            return false;
        }

        /// <summary>
        /// Re-applies <see cref="Removals"/> to a loaded chunk's colliders (after a snapshot restore, T-33): each removal
        /// disables the instance at its index if type and pivot agree, else the nearest instance of its type within
        /// <see cref="FoliageRemovals.MatchDistance"/>.
        /// </summary>
        public void RefreshHidden(ChunkCoord chunk)
        {
            for (int a = 0; a < _active.Count; a++)
            {
                ChunkColliders c = _active[a];
                if (!c.Chunk.Equals(chunk))
                {
                    continue;
                }

                for (int i = 0; i < c.Proxies.Count; i++)
                {
                    c.Proxies[i].Collider.enabled = true;
                }

                if (Removals == null)
                {
                    return;
                }

                IReadOnlyList<FoliageRemoval> removals = Removals.Of(chunk);
                for (int k = 0; k < removals.Count; k++)
                {
                    FoliageRemoval r = removals[k];
                    int found = -1;
                    for (int i = 0; i < c.ProxyIndices.Count && found < 0; i++)
                    {
                        if (c.ProxyIndices[i] == r.Index && (r.Type < 0 ||
                            (c.ProxyTypes[i] == r.Type && math.distance(c.ProxyPivots[i], r.Position) <= FoliageRemovals.SameInstanceDistance)))
                        {
                            found = c.ProxyIndices[i];
                        }
                    }

                    if (found < 0 && r.Type >= 0)
                    {
                        float best = FoliageRemovals.MatchDistance;
                        for (int i = 0; i < c.ProxyIndices.Count; i++)
                        {
                            float d = math.distance(c.ProxyPivots[i], r.Position);
                            if (c.ProxyTypes[i] == r.Type && d <= best)
                            {
                                best = d;
                                found = c.ProxyIndices[i];
                            }
                        }
                    }

                    for (int i = 0; i < c.ProxyIndices.Count && found >= 0; i++)
                    {
                        if (c.ProxyIndices[i] == found)
                        {
                            c.Proxies[i].Collider.enabled = false;
                        }
                    }
                }

                return;
            }
        }

        /// <summary>True if a loaded instance has an enabled collider (tests).</summary>
        public bool HasEnabledCollider(ChunkCoord chunk, int index)
        {
            for (int a = 0; a < _active.Count; a++)
            {
                ChunkColliders c = _active[a];
                if (!c.Chunk.Equals(chunk))
                {
                    continue;
                }

                for (int i = 0; i < c.ProxyIndices.Count; i++)
                {
                    if (c.ProxyIndices[i] == index && c.Proxies[i].Collider.enabled)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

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
            c.Chunk = entry.Chunk;
            c.Slot = _slots.Count > 0 ? _slots.Pop() : CreateSlot();
            entry.LayerData = c;
            if (Removals != null && Removals.Has(entry.Chunk))
            {
                Removals.CopyTo(entry.Chunk, c.Slot.Removals);
            }
            else
            {
                c.Slot.Removals.Clear();
            }

            JobHandle read = _source.BeginRead(c.Slot.Request, entry.Chunk, BakeLayers.Foliage);
            c.Slot.Job = new DecodeJob
            {
                Raw = c.Slot.Request.Raw, Collidable = _collidable, Removals = c.Slot.Removals, Matched = c.Slot.Matched, Skip = c.Slot.Skip, Items = c.Slot.Items,
                Ok = c.Slot.Ok,
            }.Schedule(read);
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
                Removals?.ApplyMatches(c.Chunk, c.Slot.Removals, c.Slot.Matched);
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
                bool removed = Removals != null && Removals.Contains(c.Chunk, item.Index); // kept disabled, so a restore can enable it
                int layer = _layers[item.TypeVariant >> FoliageInstance.VariantBits];
                for (int t = 0; t < templates.Count; t++)
                {
                    ColliderProxy proxy = _pool.Acquire(templates[t], item.Matrix, layer);
                    proxy.Collider.enabled = !removed;
                    c.Proxies.Add(proxy);
                    c.ProxyIndices.Add(item.Index);
                    c.ProxyTypes.Add(item.TypeVariant >> FoliageInstance.VariantBits);
                    c.ProxyPivots.Add(item.Matrix.c3.xyz);
                    ActiveProxyCount++;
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
        private void Reserve(ChunkColliders c)
        {
            if (c.Proxies.Capacity < _recordHighWater)
            {
                c.Proxies.Capacity = _recordHighWater;
            }

            if (c.ProxyIndices.Capacity < _recordHighWater)
            {
                c.ProxyIndices.Capacity = _recordHighWater;
            }

            if (c.ProxyTypes.Capacity < _recordHighWater)
            {
                c.ProxyTypes.Capacity = _recordHighWater;
            }

            if (c.ProxyPivots.Capacity < _recordHighWater)
            {
                c.ProxyPivots.Capacity = _recordHighWater;
            }
        }

        private void RecordHighWater(ChunkColliders c)
        {
            _recordHighWater = Math.Max(_recordHighWater, Math.Max(Math.Max(c.Proxies.Count, c.ProxyIndices.Count), Math.Max(c.ProxyTypes.Count, c.ProxyPivots.Count)));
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

            c.ProxyIndices.Clear();
            c.ProxyTypes.Clear();
            c.ProxyPivots.Clear();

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
                slot.Removals.Dispose();
                slot.Matched.Dispose();
                slot.Skip.Dispose();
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
            [ReadOnly] public NativeList<FoliageRemoval> Removals;
            public NativeList<int> Matched;
            public NativeList<byte> Skip;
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
                FoliageRemovals.Match(instances, q, Removals, Matched, Skip);
                for (int i = 0; i < instances.Length; i++)
                {
                    FoliageInstance inst = instances[i];
                    int tv = inst.TypeVariant;
                    if (tv >= Collidable.Length || Collidable[tv] == 0)
                    {
                        continue;
                    }

                    Items.Add(new Item { Index = i, TypeVariant = tv, Matrix = float4x4.TRS(q.Decode(inst), inst.GetRotation(), inst.GetScale()) });
                }

                Ok[0] = 1;
            }
        }
    }
}
