using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Baking
{
    /// <summary>Settings of the distant terrain proxy (T-20, TC-13). Part of every far tile's content hash.</summary>
    public struct FarTileSettings
    {
        /// <summary>Default far tile edge in chunks (8 × 8 chunks, 512 m with 64 m chunks).</summary>
        public const int DefaultTileChunks = 8;

        /// <summary>Default proxy LOD: cells of 16 voxels.</summary>
        public const int DefaultLod = 4;

        /// <summary>The chunk grid.</summary>
        public ChunkGrid Grid;

        /// <summary>Far tile edge length in chunks (a power of two, 1 to 32).</summary>
        public int TileChunks;

        /// <summary>LOD the proxy is meshed at (cells of 2^Lod voxels).</summary>
        public int Lod;

        /// <summary>Rock facets of the Rocky style, as in the editor view (default: off).</summary>
        public RockFacets Rock;

        /// <summary>Tile edge length in voxels.</summary>
        public int TileVoxels => TileChunks * Grid.ChunkVoxels;

        /// <summary>Tile edge length in metres.</summary>
        public float TileWorldSize => TileChunks * Grid.ChunkWorldSize;

        /// <summary>Settings for a grid: 8 × 8 chunk tiles at LOD 4 by default (clamped so a tile spans at least 4 cells).</summary>
        public static FarTileSettings Create(ChunkGrid grid, int tileChunks = DefaultTileChunks, int lod = DefaultLod, RockFacets rock = default)
        {
            tileChunks = math.clamp(math.ceilpow2(math.max(1, tileChunks)), 1, 32);
            int tileVoxels = tileChunks * grid.ChunkVoxels;
            int maxLod = math.max(0, math.floorlog2(math.max(4, tileVoxels)) - 2);
            return new FarTileSettings { Grid = grid, TileChunks = tileChunks, Lod = math.clamp(lod, 0, math.min(maxLod, 6)), Rock = rock };
        }

        /// <summary>Far tile containing a chunk.</summary>
        public int2 TileOf(ChunkCoord chunk) => CoordMath.FloorDiv(chunk.Value, TileChunks);
    }

    /// <summary>
    /// Bakes the distant terrain proxy (T-20, TC-13): one merged ultra-coarse mesh per far tile (8 × 8 chunks by
    /// default), meshed at the proxy LOD over the tile's whole height. Stored in the chunk archive under
    /// <see cref="BakeLayers.FarTerrain"/> with the tile coordinate as the key; the blob's single section stores the
    /// region origin's Y in voxels as its section index. Same slot model as <see cref="TerrainChunkBaker"/>.
    /// </summary>
    public sealed class FarTileBaker : IDisposable
    {
        private readonly Slot[] _slots;
        private bool _disposed;

        private struct Slot
        {
            public MeshBuildResult Scratch;
            public NativeList<byte> Raw;
            public NativeList<byte> Output;
            public NativeArray<int> Stats;
            public JobHandle Handle;
            public bool Busy;
            public int2 Tile;
        }

        /// <summary>Creates a baker with <paramref name="slotCount"/> parallel jobs.</summary>
        public FarTileBaker(FarTileSettings settings, int slotCount)
        {
            Settings = settings;
            _slots = new Slot[math.max(1, slotCount)];
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i] = new Slot
                {
                    Scratch = MeshBuildResult.Create(Allocator.Persistent, 8192),
                    Raw = new NativeList<byte>(1 << 16, Allocator.Persistent),
                    Output = new NativeList<byte>(1 << 16, Allocator.Persistent),
                    Stats = new NativeArray<int>(4, Allocator.Persistent),
                };
            }
        }

        /// <summary>The settings.</summary>
        public FarTileSettings Settings { get; }

        /// <summary>Number of slots.</summary>
        public int SlotCount => _slots.Length;

        /// <summary>
        /// Per far tile: the summed content hash and the brick height range of its chunks (from
        /// <see cref="TerrainChunkBaker.SummarizeChunks"/> padded for the proxy LOD).
        /// </summary>
        public Dictionary<int2, ChunkSummary> SummarizeTiles(TerrainField field, in TileExtent extent)
        {
            var tiles = new Dictionary<int2, ChunkSummary>();
            using (NativeParallelHashMap<int2, ChunkSummary> chunks = TerrainChunkBaker.SummarizeChunks(field, Settings.Grid, Allocator.TempJob,
                       TerrainBakeSettings.PadBricksFor(Settings.Lod, Settings.Grid.BrickSize)))
            {
                using (NativeArray<int2> keys = chunks.GetKeyArray(Allocator.Temp))
                {
                    for (int i = 0; i < keys.Length; i++)
                    {
                        int2 chunk = keys[i];
                        if (extent.IsCreated && !TerrainChunkBaker.OverlapsExtent(chunk, Settings.Grid.ChunkBricks, extent))
                        {
                            continue;
                        }

                        ChunkSummary c = chunks[chunk];
                        int2 tile = Settings.TileOf(new ChunkCoord(chunk));
                        if (tiles.TryGetValue(tile, out ChunkSummary t))
                        {
                            t.BrickHashSum += c.BrickHashSum * (ulong)(1 + (uint)(chunk.x * 73856093 ^ chunk.y * 19349663));
                            t.BrickCount += c.BrickCount;
                            t.MinBrickY = math.min(t.MinBrickY, c.MinBrickY);
                            t.MaxBrickY = math.max(t.MaxBrickY, c.MaxBrickY);
                            tiles[tile] = t;
                        }
                        else
                        {
                            c.BrickHashSum *= (ulong)(1 + (uint)(chunk.x * 73856093 ^ chunk.y * 19349663));
                            tiles[tile] = c;
                        }
                    }
                }
            }

            return tiles;
        }

        /// <summary>Hash of everything that shapes a far tile besides the field: format revision, grid, tile size and LOD.</summary>
        public ulong SettingsHash()
        {
            uint h = 0x9E3779B9u;
            h = Mix(h, (uint)FarRevision);
            h = Mix(h, (uint)TerrainBakeSettings.Revision);
            h = Mix(h, math.asuint(Settings.Grid.VoxelSize));
            h = Mix(h, (uint)Settings.Grid.BrickShift);
            h = Mix(h, (uint)Settings.Grid.ChunkBricks);
            h = Mix(h, (uint)Settings.TileChunks);
            h = Mix(h, (uint)Settings.Lod);
            return Settings.Rock.IsEnabled ? h ^ (uint)TerrainChunkBaker.MixRock(h, Settings.Rock) : h;
        }

        /// <summary>Format revision of the far tile bake.</summary>
        public const int FarRevision = 1;

        private static uint Mix(uint h, uint v) => math.hash(new uint2(h, v));

        /// <summary>Content hash of one far tile.</summary>
        public ulong TileHash(in ChunkSummary summary, int2 tile, ulong settingsHash) =>
            summary.BrickHashSum ^ (settingsHash * 0x9E3779B97F4A7C15ul) ^ ((ulong)math.hash(tile) << 32);

        /// <summary>True if the slot has no job or its job finished.</summary>
        public bool IsCompleted(int slot) => !_slots[slot].Busy || _slots[slot].Handle.IsCompleted;

        /// <summary>True if the slot has no job.</summary>
        public bool IsFree(int slot) => !_slots[slot].Busy;

        /// <summary>Schedules one far tile.</summary>
        public void Schedule(int slot, in FieldSnapshot snapshot, in TileExtent extent, int2 tile, in ChunkSummary summary)
        {
            ref Slot s = ref _slots[slot];
            int stride = 1 << Settings.Lod;
            int tileVoxels = Settings.TileVoxels;
            int brick = Settings.Grid.BrickSize;
            int yMin = FloorTo(summary.MinBrickY * brick - stride, stride);
            int yMax = CeilTo((summary.MaxBrickY + 1) * brick + stride, stride);
            var voxelMin = new int3(tile.x * tileVoxels, yMin, tile.y * tileVoxels);
            var voxelMax = new int3(voxelMin.x + tileVoxels, yMax, voxelMin.z + tileVoxels);
            int span = math.max(tileVoxels, yMax - yMin);
            int margin = 2 * stride;
            // No snapping in the mesher (QuantizeSteps 0): at this LOD it would leave a few steps per cell. The blob still
            // stores positions on a 16-bit grid fine enough for the whole tile.
            var mesh = new MeshSettings { Lod = Settings.Lod, QuantizeSteps = 0, Rock = Settings.Rock };
            int blobSteps = TerrainBlob.QuantizeStepsFor(span, margin);
            s.Tile = tile;
            s.Busy = true;
            s.Handle = new FarTileJob
            {
                Mesher = new SurfaceNetsJob
                {
                    Snapshot = snapshot,
                    VoxelMin = voxelMin,
                    VoxelMax = voxelMax,
                    Settings = mesh,
                    Vertices = s.Scratch.Vertices,
                    Indices = s.Scratch.Indices,
                    Bounds = s.Scratch.Bounds,
                    ExtentTiles = extent.Tiles,
                    ExtentTileBricks = extent.TileBricks,
                    ClipToExtent = extent.IsCreated,
                },
                OriginY = yMin,
                QuantizeSteps = blobSteps,
                MarginVoxels = margin,
                VoxelSize = snapshot.VoxelSize,
                Raw = s.Raw,
                Output = s.Output,
                Stats = s.Stats,
            }.Schedule();
        }

        private static int FloorTo(int v, int step) => CoordMath.FloorDiv(v, step) * step;

        private static int CeilTo(int v, int step) => -CoordMath.FloorDiv(-v, step) * step;

        /// <summary>Completes a slot's job and returns its compressed blob (empty if the tile has no surface) and statistics.</summary>
        public NativeArray<byte> Complete(int slot, out ChunkBakeStats stats)
        {
            ref Slot s = ref _slots[slot];
            s.Handle.Complete();
            s.Busy = false;
            stats = new ChunkBakeStats { RawBytes = s.Stats[0], Sections = s.Stats[1], Vertices = s.Stats[2], Triangles = s.Stats[3], CompressedBytes = s.Output.Length };
            return s.Output.AsArray();
        }

        /// <summary>The tile of a slot's last job.</summary>
        public int2 TileOfSlot(int slot) => _slots[slot].Tile;

        /// <summary>Completes running jobs.</summary>
        public void CompleteAll()
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i].Busy)
                {
                    _slots[i].Handle.Complete();
                    _slots[i].Busy = false;
                }
            }
        }

        /// <summary>Bakes every far tile synchronously (tests and tools without an editor loop).</summary>
        public void BakeAll(TerrainField field, in TileExtent extent, Action<int2, NativeArray<byte>, ChunkBakeStats> onBlob)
        {
            Dictionary<int2, ChunkSummary> tiles = SummarizeTiles(field, extent);
            var keys = new List<int2>(tiles.Keys);
            int next = 0;
            while (next < keys.Count)
            {
                int started = 0;
                for (int i = 0; i < _slots.Length && next < keys.Count; i++, next++, started++)
                {
                    Schedule(i, field.Snapshot, extent, keys[next], tiles[keys[next]]);
                }

                for (int i = 0; i < started; i++)
                {
                    NativeArray<byte> blob = Complete(i, out ChunkBakeStats stats);
                    if (blob.Length > 0)
                    {
                        onBlob(_slots[i].Tile, blob, stats);
                    }
                }
            }
        }

        /// <summary>Completes running jobs and frees native memory.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CompleteAll();
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].Scratch.Dispose();
                _slots[i].Raw.Dispose();
                _slots[i].Output.Dispose();
                _slots[i].Stats.Dispose();
            }
        }

        [BurstCompile]
        private unsafe struct FarTileJob : IJob
        {
            public SurfaceNetsJob Mesher;
            public int OriginY;
            public int QuantizeSteps;
            public int MarginVoxels;
            public float VoxelSize;
            public NativeList<byte> Raw;
            public NativeList<byte> Output;
            public NativeArray<int> Stats;

            public void Execute()
            {
                Mesher.Execute();
                Output.Clear();
                Stats[0] = 0;
                Stats[1] = 0;
                Stats[2] = Mesher.Vertices.Length;
                Stats[3] = Mesher.Indices.Length / 3;
                if (Mesher.Indices.Length == 0)
                {
                    return;
                }

                var mesh = new MeshBuildResult { Vertices = Mesher.Vertices, Indices = Mesher.Indices, Bounds = Mesher.Bounds };
                TerrainBlob.Begin(ref Raw, QuantizeSteps, VoxelSize, MarginVoxels);
                TerrainBlob.AppendSection(ref Raw, mesh, OriginY);
                Stats[0] = Raw.Length;
                Stats[1] = 1;
                Output.ResizeUninitialized(Lz4.MaxCompressedLength(Raw.Length));
                int n = Lz4.Compress(Raw.GetUnsafeReadOnlyPtr(), Raw.Length, Output.GetUnsafePtr(), Output.Length);
                Output.ResizeUninitialized(math.max(0, n));
            }
        }
    }
}
