using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Meshing;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Zones;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>Inputs of one bake: the authoring data and the grid it is cut into.</summary>
    public sealed class BakeContext
    {
        /// <summary>Display name for logs and progress.</summary>
        public string Name = "World";

        /// <summary>The authoring field. It must not change while the bake runs.</summary>
        public TerrainField Field;

        /// <summary>The tile extent the terrain is clipped to; default means no clipping.</summary>
        public TileExtent Extent;

        /// <summary>The runtime chunk grid.</summary>
        public ChunkGrid Grid;

        /// <summary>Mesh jitter, as in the editor view.</summary>
        public float Jitter;

        /// <summary>Jitter seed, as in the editor view.</summary>
        public uint Seed;

        /// <summary>Rock facets of the Rocky style, as in the editor view (default: off).</summary>
        public RockFacets Rock;

        /// <summary>Terrain LOD levels to bake (TC-10): 1 bakes LOD0 only; clamped to the grid's coarsest LOD + 1.</summary>
        public int LodLevels = 1;

        /// <summary>Far tile edge in chunks for the distant terrain proxy (TC-13, T-20); 0 bakes no proxy.</summary>
        public int FarTileChunks;

        /// <summary>The world's foliage (T-23); null bakes no foliage. It must not change while the bake runs.</summary>
        public FoliageGrid Foliage;

        /// <summary>
        /// The world's registered foliage types (<see cref="WorldAsset.FoliageTypes"/>): baked type IDs are indices into
        /// this list. Null keeps the grid's type IDs.
        /// </summary>
        public IReadOnlyList<FoliageType> FoliageTypes;

        /// <summary>The world's zones (T-34); null or empty bakes no zone section.</summary>
        public ZoneSet Zones;

        /// <summary>The markers authored in the World Scene (T-37); null or empty bakes no marker section.</summary>
        public MapMarkerSet Markers;

        /// <summary>The world's placed objects (T-29); null bakes no objects.</summary>
        public WorldObjectRegistry Objects;
    }

    /// <summary>
    /// One stage of the bake pipeline (T-16). Each step produces one blob per chunk for its layer and registers its
    /// layer in the archive index. <see cref="TerrainBakeStep"/> is the first; foliage, objects and others add steps.
    /// </summary>
    /// <remarks>
    /// The <see cref="WorldBaker"/> calls <see cref="Prepare"/> once, schedules dirty chunks into free slots, collects
    /// finished ones with <see cref="Complete"/>, and calls <see cref="Cancel"/> or nothing at the end. Jobs run in
    /// parallel; results are written in a deterministic order regardless of completion order.
    /// </remarks>
    public interface IBakeStep : IDisposable
    {
        /// <summary>Layer identifier in the archive (<see cref="BakeLayers"/>).</summary>
        int LayerId { get; }

        /// <summary>Display name.</summary>
        string Name { get; }

        /// <summary>Number of chunks the step can bake at the same time.</summary>
        int SlotCount { get; }

        /// <summary>
        /// Computes the content hash of every chunk the step produces data for (its inputs plus its settings).
        /// A chunk whose hash matches the manifest is not baked again (BK-01).
        /// </summary>
        void Prepare(BakeContext context, Dictionary<ChunkCoord, ulong> chunkHashes);

        /// <summary>True if the slot has no job.</summary>
        bool IsFree(int slot);

        /// <summary>True if the slot's job has finished.</summary>
        bool IsCompleted(int slot);

        /// <summary>Starts baking a chunk in a free slot.</summary>
        void Schedule(int slot, ChunkCoord chunk);

        /// <summary>The chunk of a busy slot.</summary>
        ChunkCoord SlotChunk(int slot);

        /// <summary>Finishes a slot and returns the compressed blob (empty for no data), valid until the slot is reused.</summary>
        NativeArray<byte> Complete(int slot, out ChunkBakeStats stats);

        /// <summary>Waits for running jobs and discards them.</summary>
        void Cancel();
    }

    /// <summary>The terrain step: meshes each chunk's sections with <see cref="TerrainChunkBaker"/>.</summary>
    public sealed class TerrainBakeStep : IBakeStep
    {
        private readonly int _slotCount;
        private TerrainChunkBaker _baker;
        private NativeParallelHashMap<int2, ChunkSummary> _summaries;
        private BakeContext _context;

        /// <summary>Creates the step for one LOD with a number of parallel slots (default: one per worker thread plus one).</summary>
        public TerrainBakeStep(int slotCount = 0, int lod = 0)
        {
            _slotCount = slotCount > 0 ? slotCount : Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount + 1;
            Lod = Math.Max(0, lod);
        }

        /// <summary>The terrain LOD this step bakes (T-19); its archive layer is <c>BakeLayers.TerrainLod(Lod)</c>.</summary>
        public int Lod { get; }

        /// <inheritdoc/>
        public int LayerId => BakeLayers.TerrainLod(Lod);

        /// <inheritdoc/>
        public string Name => Lod == 0 ? "Terrain" : "Terrain LOD" + Lod;

        /// <inheritdoc/>
        public int SlotCount => _slotCount;

        /// <inheritdoc/>
        public void Prepare(BakeContext context, Dictionary<ChunkCoord, ulong> chunkHashes)
        {
            DisposeData();
            _context = context;
            _baker = new TerrainChunkBaker(TerrainBakeSettings.Create(context.Grid, context.Jitter, context.Seed, Lod, context.Rock), _slotCount);
            _summaries = TerrainChunkBaker.SummarizeChunks(context.Field, context.Grid, Allocator.Persistent,
                TerrainBakeSettings.PadBricksFor(_baker.Settings.Lod, context.Grid.BrickSize));
            ulong settings = _baker.SettingsHash(context.Field);
            foreach (int2 chunk in _baker.ChunksToBake(_summaries, context.Extent))
            {
                chunkHashes[new ChunkCoord(chunk)] = _baker.ChunkHash(_summaries[chunk], chunk, context.Extent, settings);
            }
        }

        /// <inheritdoc/>
        public bool IsFree(int slot) => _baker.IsFree(slot);

        /// <inheritdoc/>
        public bool IsCompleted(int slot) => _baker.IsCompleted(slot);

        /// <inheritdoc/>
        public void Schedule(int slot, ChunkCoord chunk)
        {
            _baker.Schedule(slot, _context.Field.Snapshot, _context.Extent, chunk.Value, _summaries[chunk.Value]);
        }

        /// <inheritdoc/>
        public ChunkCoord SlotChunk(int slot) => new ChunkCoord(_baker.SlotChunk(slot));

        /// <inheritdoc/>
        public NativeArray<byte> Complete(int slot, out ChunkBakeStats stats) => _baker.Complete(slot, out stats);

        /// <inheritdoc/>
        public void Cancel() => _baker?.CompleteAll();

        /// <inheritdoc/>
        public void Dispose() => DisposeData();

        private void DisposeData()
        {
            _baker?.Dispose();
            _baker = null;
            if (_summaries.IsCreated)
            {
                _summaries.Dispose();
            }
        }
    }
}
