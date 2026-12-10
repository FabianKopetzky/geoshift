using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Instancing;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// Streams baked foliage (T-24, FO-31): reads each chunk's foliage blob, converts its instances in a Burst job and
    /// writes them into an <see cref="InstanceBatchRenderer"/> allocation. Only types whose draw distance reaches the
    /// chunk are loaded; when the viewer comes closer (or moves away, or draw distances change) the chunk is reloaded
    /// with the right set in the background and swapped in.
    /// </summary>
    /// <remarks>Allocation free after warm-up: load slots and chunk records are pooled.</remarks>
    public sealed class FoliageLayer : IChunkLayer
    {
        /// <summary>Metres added to a type's draw distance when deciding whether a chunk loads it (hysteresis).</summary>
        public const float Margin = 24f;

        private readonly IChunkSource _source;
        private readonly FoliageRenderSet _set;
        private readonly NativeScope _scope;
        private readonly Stack<LoadSlot> _slots = new Stack<LoadSlot>(16);
        private readonly List<LoadSlot> _allSlots = new List<LoadSlot>(16);
        private readonly List<LoadSlot> _draining = new List<LoadSlot>(8);
        private readonly Stack<ChunkFoliage> _records = new Stack<ChunkFoliage>(256);
        private readonly List<ChunkFoliage> _active = new List<ChunkFoliage>(256);
        private int _cursor;
        private int _reloads;
        private bool _disposed;

        private sealed class LoadSlot
        {
            public readonly ChunkReadRequest Request = new ChunkReadRequest();
            public NativeList<InstanceCullData> Cull = new NativeList<InstanceCullData>(1024, Allocator.Persistent);
            public NativeList<PackedMatrix> Matrices = new NativeList<PackedMatrix>(1024, Allocator.Persistent);
            public NativeList<float4> Tints = new NativeList<float4>(1024, Allocator.Persistent);
            public NativeArray<float> Range = new NativeArray<float>(3, Allocator.Persistent);
            public JobHandle Job;
            public bool Busy;
            public int Version;
            public IntPtr Token;
        }

        private sealed class ChunkFoliage
        {
            public ChunkEntry Entry;
            public LoadSlot Slot;
            public LoadSlot Pending;
            public int Allocation = -1;
            public float ExcludedMax = -1f;
            public float IncludedMin = float.MaxValue;
            public int Version;
            public int ActiveIndex = -1;
        }

        /// <summary>Creates the layer.</summary>
        /// <param name="source">Where blobs come from.</param>
        /// <param name="set">Draw groups of the world's foliage types (built by the caller).</param>
        /// <param name="scope">Optional owner that tracks native buffers.</param>
        public FoliageLayer(IChunkSource source, FoliageRenderSet set, NativeScope scope = null)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _set = set ?? throw new ArgumentNullException(nameof(set));
            _scope = scope;
        }

        /// <inheritdoc/>
        public string Name => "Foliage";

        /// <summary>The draw groups.</summary>
        public FoliageRenderSet RenderSet => _set;

        /// <summary>The renderer.</summary>
        public InstanceBatchRenderer Renderer => _set.Renderer;

        /// <summary>Most chunk reloads (draw-distance changes) in flight at once. Default 4.</summary>
        public int MaxConcurrentReloads { get; set; } = 4;

        /// <summary>Chunks whose foliage is drawn.</summary>
        public int ActiveChunkCount => _active.Count;

        /// <summary>Instances loaded into the renderer.</summary>
        public int ResidentInstances => _set.Renderer.InstanceCount;

        /// <summary>Chunk reloads in flight.</summary>
        public int ReloadsInFlight => _reloads;

        /// <summary>Load slots created so far.</summary>
        public int LoadSlotCount => _allSlots.Count;

        /// <inheritdoc/>
        public float GetRadius(in LayerRadii radii) => math.min(radii.Foliage, _set.MaxDrawDistance + Margin);

        /// <inheritdoc/>
        public bool HasData(ChunkCoord chunk) => _source.HasChunk(chunk, BakeLayers.Foliage);

        /// <summary>
        /// Applies runtime foliage settings (density, shadow distance, draw distance multipliers). Chunks whose loaded types
        /// no longer match the new distances are reloaded in the background.
        /// </summary>
        public void ApplySettings(in FoliageSettings settings)
        {
            CompleteLoads();
            _set.Apply(settings);
        }

        /// <summary>Sets a runtime draw distance multiplier for one foliage type (FO-34).</summary>
        public void SetTypeDistanceScale(FoliageType type, float scale)
        {
            CompleteLoads();
            for (int g = 0; g < _set.GroupCount; g++)
            {
                if (_set.GetGroupType(g) == type)
                {
                    _set.SetTypeDistanceScale(_set.Info[g].TypeId, scale);
                    return;
                }
            }
        }

        /// <summary>Creates chunk records and load slots up front, so streaming creates none later.</summary>
        public void Prewarm(int chunks, int loadSlots)
        {
            while (_records.Count < chunks)
            {
                _records.Push(new ChunkFoliage());
            }

            while (_slots.Count < loadSlots)
            {
                _slots.Push(CreateSlot());
            }
        }

        /// <inheritdoc/>
        public void BeginFrame()
        {
            _set.Renderer.Update();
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
            ChunkFoliage c = _records.Count > 0 ? _records.Pop() : new ChunkFoliage();
            c.Entry = entry;
            c.Allocation = -1;
            c.ActiveIndex = -1;
            c.Slot = TakeSlot();
            entry.LayerData = c;
            StartRead(c.Slot, entry.Chunk, entry.Distance);
        }

        /// <inheritdoc/>
        public bool PollLoaded(ChunkEntry entry, out bool failed)
        {
            var c = (ChunkFoliage)entry.LayerData;
            failed = false;
            if (!c.Slot.Job.IsCompleted)
            {
                return false;
            }

            Finish(c.Slot);
            failed = c.Slot.Request.Status != ChunkReadStatus.Ready || c.Slot.Range[2] == 0f;
            return true;
        }

        /// <inheritdoc/>
        public bool Activate(ChunkEntry entry, FrameBudget budget)
        {
            var c = (ChunkFoliage)entry.LayerData;
            Apply(c, c.Slot);
            _slots.Push(c.Slot);
            c.Slot = null;
            c.ActiveIndex = _active.Count;
            _active.Add(c);
            return true;
        }

        /// <inheritdoc/>
        public void Deactivate(ChunkEntry entry)
        {
        }

        /// <inheritdoc/>
        public void Release(ChunkEntry entry)
        {
            if (!(entry.LayerData is ChunkFoliage c))
            {
                return;
            }

            entry.LayerData = null;
            if (c.ActiveIndex >= 0)
            {
                int last = _active.Count - 1;
                ChunkFoliage moved = _active[last];
                _active[c.ActiveIndex] = moved;
                moved.ActiveIndex = c.ActiveIndex;
                _active.RemoveAt(last);
                c.ActiveIndex = -1;
            }

            if (c.Allocation >= 0)
            {
                _set.Renderer.Free(c.Allocation);
                c.Allocation = -1;
            }

            if (c.Pending != null)
            {
                Recycle(c.Pending);
                c.Pending = null;
                _reloads--;
            }

            Recycle(c.Slot);
            c.Slot = null;
            c.Entry = null;
            _records.Push(c);
        }

        /// <inheritdoc/>
        public void EndFrame(FrameBudget budget)
        {
            int count = _active.Count;
            if (count == 0)
            {
                return;
            }

            if (_cursor >= count)
            {
                _cursor = 0;
            }

            for (int n = 0; n < count; n++)
            {
                ChunkFoliage c = _active[(_cursor + n) % count];
                if (c.Pending != null)
                {
                    if (!c.Pending.Job.IsCompleted || (budget.IsExhausted && n > 0))
                    {
                        continue;
                    }

                    Finish(c.Pending);
                    if (c.Pending.Request.Status == ChunkReadStatus.Ready && c.Pending.Range[2] != 0f)
                    {
                        Apply(c, c.Pending);
                    }

                    _slots.Push(c.Pending);
                    c.Pending = null;
                    _reloads--;
                    continue;
                }

                if (_reloads >= MaxConcurrentReloads || !NeedsReload(c))
                {
                    continue;
                }

                c.Pending = TakeSlot();
                StartRead(c.Pending, c.Entry.Chunk, c.Entry.Distance);
                _reloads++;
                _cursor = (_cursor + n + 1) % count;
            }
        }

        /// <summary>Waits for loads in flight and frees everything (the renderer and render set belong to the caller).</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (ChunkFoliage c in _active)
            {
                if (c.Allocation >= 0)
                {
                    _set.Renderer.Free(c.Allocation);
                }
            }

            _active.Clear();
            foreach (LoadSlot slot in _allSlots)
            {
                slot.Job.Complete();
                if (slot.Busy)
                {
                    Finish(slot);
                }

                slot.Request.Dispose();
                slot.Cull.Dispose();
                slot.Matrices.Dispose();
                slot.Tints.Dispose();
                slot.Range.Dispose();
                if (_scope != null)
                {
                    _scope.UntrackContainer(slot.Token);
                }
            }

            _allSlots.Clear();
            _slots.Clear();
            _draining.Clear();
        }

        /// <summary>
        /// True when the loaded set of types no longer matches the chunk's distance: a left-out type is now within its
        /// draw distance, every kept type is far beyond its own, or draw distances changed.
        /// </summary>
        private bool NeedsReload(ChunkFoliage c)
        {
            float d = c.Entry.Distance;
            return c.Version != _set.Version || (c.ExcludedMax >= 0f && d <= c.ExcludedMax + Margin * 0.5f) ||
                   (c.IncludedMin < float.MaxValue && d > c.IncludedMin + Margin * 3f);
        }

        private void Apply(ChunkFoliage c, LoadSlot slot)
        {
            if (c.Allocation >= 0)
            {
                _set.Renderer.Free(c.Allocation);
                c.Allocation = -1;
            }

            int count = slot.Cull.Length;
            if (count > 0)
            {
                c.Allocation = _set.Renderer.Allocate(count);
                _set.Renderer.Write(c.Allocation, slot.Cull.AsArray(), slot.Matrices.AsArray(), slot.Tints.AsArray());
            }

            c.ExcludedMax = slot.Range[0];
            c.IncludedMin = slot.Range[1];
            c.Version = slot.Version;
            if (_scope != null)
            {
                _scope.UpdateContainer(slot.Token, SlotBytes(slot));
            }
        }

        /// <summary>Waits for decode jobs in flight (they read the render set's tables).</summary>
        private void CompleteLoads()
        {
            foreach (LoadSlot slot in _allSlots)
            {
                slot.Job.Complete();
            }
        }

        private LoadSlot TakeSlot() => _slots.Count > 0 ? _slots.Pop() : CreateSlot();

        private LoadSlot CreateSlot()
        {
            var slot = new LoadSlot();
            if (_scope != null)
            {
                slot.Token = _scope.TrackContainer("Foliage.Load", SlotBytes(slot));
            }

            _allSlots.Add(slot);
            return slot;
        }

        private static long SlotBytes(LoadSlot slot) => (long)slot.Cull.Capacity * (32 + PackedMatrix.Size + 16);

        private void StartRead(LoadSlot slot, ChunkCoord chunk, float distance)
        {
            slot.Range[2] = 0f;
            slot.Version = _set.Version;
            JobHandle read = _source.BeginRead(slot.Request, chunk, BakeLayers.Foliage);
            slot.Job = new DecodeJob
            {
                Raw = slot.Request.Raw, GroupOf = _set.GroupOf, Info = _set.Info, GroupDistance = _set.GroupDrawDistance,
                Cutoff = distance - Margin, Cull = slot.Cull, Matrices = slot.Matrices, Tints = slot.Tints, Range = slot.Range,
            }.Schedule(read);
            slot.Busy = true;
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

        private void Recycle(LoadSlot slot)
        {
            if (slot == null)
            {
                return;
            }

            if (slot.Busy)
            {
                _source.Cancel(slot.Request);
                _draining.Add(slot);
                return;
            }

            _slots.Push(slot);
        }

        [BurstCompile]
        private struct DecodeJob : IJob
        {
            [ReadOnly] public NativeList<byte> Raw;
            [ReadOnly] public NativeArray<int> GroupOf;
            [ReadOnly] public NativeArray<FoliageGroupInfo> Info;
            [ReadOnly] public NativeArray<float> GroupDistance;
            public float Cutoff;
            public NativeList<InstanceCullData> Cull;
            public NativeList<PackedMatrix> Matrices;
            public NativeList<float4> Tints;
            public NativeArray<float> Range;

            public void Execute()
            {
                Cull.Clear();
                Matrices.Clear();
                Tints.Clear();
                Range[0] = -1f;
                Range[1] = float.MaxValue;
                if (Raw.Length == 0 || !FoliageBlob.TryRead(Raw.AsArray(), out FoliageBlobHeader header, out _, out NativeArray<FoliageInstance> instances))
                {
                    Range[2] = 0f;
                    return;
                }

                FoliageConvertJob.Append(instances, header.Quantizer, GroupOf, Info, GroupDistance, Cutoff, ref Cull, ref Matrices, ref Tints, out float excluded, out float included);
                Range[0] = excluded;
                Range[1] = included;
                Range[2] = 1f;
            }
        }
    }
}
