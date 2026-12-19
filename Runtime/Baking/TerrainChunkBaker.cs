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
    /// <summary>Layer identifiers of the chunk archive index. Later bake steps add their own.</summary>
    public static class BakeLayers
    {
        /// <summary>Terrain meshes (<see cref="TerrainBlob"/>).</summary>
        public const int Terrain = 1;

        /// <summary>Foliage instances per chunk (T-23, <c>Foliage.FoliageBlob</c>).</summary>
        public const int Foliage = 2;

        /// <summary>Placed objects per chunk (T-29, <c>Objects.ObjectBlob</c>).</summary>
        public const int Objects = 3;

        /// <summary>Coarse surface lookup: top height and dominant material on a 4 m grid (T-33, TC-40).</summary>
        public const int Coarse = 4;

        /// <summary>
        /// The world's zones (T-34): one always-resident blob stored under chunk (0, 0), LZ4-compressed <c>Zones.ZoneSet</c>
        /// bytes. It is not tied to any terrain chunk and is loaded with the world.
        /// </summary>
        public const int Zones = 5;

        /// <summary>
        /// The markers authored in the World Scene (T-37): one always-resident blob stored under chunk (0, 0), LZ4-compressed
        /// <c>Maps.MapMarkerSet</c> bytes.
        /// </summary>
        public const int Markers = 6;

        /// <summary>Highest LOD index a chunk can be baked at (TC-10: up to 6 levels, 0 to 5).</summary>
        public const int MaxLod = 5;

        /// <summary>Archive layer of a terrain LOD: <see cref="Terrain"/> for LOD0, 16 + lod for coarser levels (T-19).</summary>
        public static int TerrainLod(int lod) => lod <= 0 ? Terrain : 16 + lod;

        /// <summary>First archive layer of the distant terrain proxy (T-20): 32 + log2(tile edge in chunks).</summary>
        public const int FarTerrainBase = 32;

        /// <summary>
        /// Archive layer of the distant terrain proxy for far tiles of <paramref name="tileChunks"/> × tileChunks chunks
        /// (T-20). The tile size is part of the layer, so the runtime knows it from the archive alone.
        /// </summary>
        public static int FarTerrain(int tileChunks) => FarTerrainBase + math.floorlog2(math.max(1, tileChunks));

        /// <summary>Tile edge in chunks of a far terrain layer, or 0 if the layer is not one.</summary>
        public static int FarTileChunks(int layer) => layer >= FarTerrainBase && layer <= FarTerrainBase + 5 ? 1 << (layer - FarTerrainBase) : 0;

        /// <summary>A readable name of a layer id for logs ("terrain LOD 2", "foliage", "far terrain 4×4").</summary>
        public static string Describe(int layer)
        {
            switch (layer)
            {
                case Terrain: return "terrain";
                case Foliage: return "foliage";
                case Objects: return "objects";
                case Coarse: return "coarse terrain";
                case Zones: return "zones";
                case Markers: return "markers";
            }

            if (layer > 16 && layer <= 16 + MaxLod)
            {
                return "terrain LOD " + (layer - 16);
            }

            int far = FarTileChunks(layer);
            return far > 0 ? "far terrain " + far + "×" + far : "layer " + layer;
        }
    }

    /// <summary>Settings that shape the baked terrain. Part of every chunk's content hash.</summary>
    public struct TerrainBakeSettings
    {
        /// <summary>Format revision of the terrain bake; bump it when the mesher or the blob changes output.</summary>
        public const int Revision = 5; // 2: blob v2 with triangle materials (T-18); 3: LOD, skirts, margin (T-19); 4: LOD materials from the surface (T-20); 5: LOD snapping on the LOD0 grid

        /// <summary>How far skirts reach into the solid, in cells of the LOD (DECISIONS.md T19-1).</summary>
        public const float SkirtDepthCells = 2f;

        /// <summary>How far skirts reach across the border, in cells of the LOD (default 1; 0 gives straight skirts, for tests).</summary>
        public float SkirtFlareCells;

        /// <summary>The chunk grid.</summary>
        public ChunkGrid Grid;

        /// <summary>Mesher settings (jitter and seed as in the editor view; <see cref="MeshSettings.QuantizeSteps"/> set for the grid).</summary>
        public MeshSettings Mesh;

        /// <summary>Settings for a grid, with the editor view's jitter, seed and rock facets (what the editor shows is what ships).</summary>
        public static TerrainBakeSettings Create(ChunkGrid grid, float jitter, uint seed, int lod = 0, RockFacets rock = default)
        {
            lod = math.clamp(lod, 0, MaxLodFor(grid));
            int margin = MarginVoxelsFor(lod);
            return new TerrainBakeSettings
            {
                Grid = grid,
                MarginVoxels = margin,
                SkirtFlareCells = 1f,
                Mesh = new MeshSettings { Jitter = jitter, Seed = seed, Lod = lod, QuantizeSteps = TerrainBlob.QuantizeStepsFor(grid.ChunkVoxels, margin), Rock = rock },
            };
        }

        /// <summary>Margin around a section that positions must cover: one coarse cell plus the skirt depth (the flare of one cell stays within it).</summary>
        public static int MarginVoxelsFor(int lod) => (1 << lod) * (1 + (int)math.ceil(SkirtDepthCells)) + 1;

        /// <summary>Coarsest LOD a grid supports: a section must span at least two cells (and at most LOD 5).</summary>
        public static int MaxLodFor(ChunkGrid grid) => math.clamp(math.floorlog2(math.max(2, grid.ChunkVoxels)) - 1, 0, BakeLayers.MaxLod);

        /// <summary>Bricks around a chunk whose content the mesher reads at a LOD (dirty detection padding).</summary>
        public static int PadBricksFor(int lod, int brickSize) => math.max(1, ((2 << lod) + 1 + brickSize - 1) / brickSize);

        /// <summary>LOD index of these settings.</summary>
        public int Lod => Mesh.Lod;

        /// <summary>Quantisation margin in voxels (see <see cref="TerrainBlob.QuantizeStepsFor(int, int)"/>).</summary>
        public int MarginVoxels;
    }

    /// <summary>What the bake knows about one chunk before meshing it: a content hash and the range of bricks it reads.</summary>
    public struct ChunkSummary
    {
        /// <summary>Sum of the hashes of every stored brick the chunk's meshing reads (order independent).</summary>
        public ulong BrickHashSum;

        /// <summary>Lowest stored brick Y among those bricks.</summary>
        public int MinBrickY;

        /// <summary>Highest stored brick Y among those bricks.</summary>
        public int MaxBrickY;

        /// <summary>Number of those bricks.</summary>
        public int BrickCount;
    }

    /// <summary>
    /// Bakes terrain chunks (T-16): summarises which chunks exist and what they read, then meshes, encodes and compresses
    /// one chunk per job slot in parallel Burst jobs. The editor's <c>WorldBaker</c> drives it incrementally; tests call
    /// <see cref="BakeAll"/>.
    /// </summary>
    /// <remarks>
    /// The field must not change while jobs run. A chunk reads the bricks of its own columns plus one brick around
    /// (<see cref="ChunkGrid.AffectedChunks"/>), at every height; its sections span the stored bricks' Y range plus one.
    /// </remarks>
    public sealed class TerrainChunkBaker : IDisposable
    {
        private readonly Slot[] _slots;
        private bool _disposed;

        private struct Slot
        {
            public MeshBuildResult Scratch;
            public NativeList<uint> Skirt;
            public NativeList<byte> Raw;
            public NativeList<byte> Output;
            public NativeArray<int> Stats;
            public JobHandle Handle;
            public int2 Chunk;
            public bool Busy;
        }

        /// <summary>Creates a baker with <paramref name="slotCount"/> parallel job slots.</summary>
        public TerrainChunkBaker(TerrainBakeSettings settings, int slotCount)
        {
            Settings = settings;
            _slots = new Slot[math.max(1, slotCount)];
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i] = new Slot
                {
                    Scratch = MeshBuildResult.Create(Allocator.Persistent, 8192),
                    Skirt = new NativeList<uint>(1024, Allocator.Persistent),
                    Raw = new NativeList<byte>(1 << 16, Allocator.Persistent),
                    Output = new NativeList<byte>(1 << 16, Allocator.Persistent),
                    Stats = new NativeArray<int>(5, Allocator.Persistent),
                };
            }
        }

        /// <summary>The settings.</summary>
        public TerrainBakeSettings Settings { get; }

        /// <summary>Number of job slots.</summary>
        public int SlotCount => _slots.Length;

        /// <summary>
        /// Summarises every chunk that reads at least one stored brick. Runs Burst jobs and completes them.
        /// The caller disposes the map.
        /// </summary>
        public static NativeParallelHashMap<int2, ChunkSummary> SummarizeChunks(TerrainField field, ChunkGrid grid, Allocator allocator, int padBricks = 1)
        {
            int count = field.BrickCount;
            var hashes = new NativeArray<ulong>(math.max(1, count), Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var output = new NativeParallelHashMap<int2, ChunkSummary>(math.max(64, count / 16), allocator);
            try
            {
                JobHandle hashJob = field.ScheduleBrickHashes(hashes);
                new SummarizeJob { Records = field.Snapshot.Records, Hashes = hashes, ChunkBricks = grid.ChunkBricks, Pad = math.max(1, padBricks), Output = output }
                    .Schedule(hashJob).Complete();
            }
            finally
            {
                hashes.Dispose();
            }

            return output;
        }

        /// <summary>Hash of everything outside the bricks that changes the output: format revision, grid, mesher and ground.</summary>
        public ulong SettingsHash(TerrainField field)
        {
            ulong h = Mix(0x5EED_7E44_A1B2_0001UL, TerrainBakeSettings.Revision);
            h = Mix(h, (uint)math.asint(Settings.Grid.VoxelSize));
            h = Mix(h, (uint)Settings.Grid.BrickShift);
            h = Mix(h, (uint)Settings.Grid.ChunkBricks);
            h = Mix(h, (uint)math.asint(Settings.Mesh.Jitter));
            h = Mix(h, Settings.Mesh.Seed);
            h = Mix(h, (uint)Settings.Mesh.Lod);
            h = Mix(h, (uint)Settings.Mesh.QuantizeSteps);
            h = Mix(h, (uint)Settings.MarginVoxels);
            h = Mix(h, math.asuint(Settings.SkirtFlareCells));
            h = Mix(h, (uint)field.GroundBrickY);
            h = Mix(h, field.GroundValue.MaterialBits);
            h = Mix(h, (uint)(ushort)field.GroundValue.Distance);
            return MixRock(h, Settings.Mesh.Rock);
        }

        /// <summary>Mixes the rock facets into a settings hash; off leaves the hash as before the Rocky style existed.</summary>
        internal static ulong MixRock(ulong h, in RockFacets rock)
        {
            if (!rock.IsEnabled)
            {
                return h;
            }

            h = Mix(h, math.asuint(rock.CellVoxels));
            h = Mix(h, math.asuint(rock.Relief));
            h = Mix(h, math.asuint(rock.Detail));
            h = Mix(h, math.asuint(rock.Bevel));
            return Mix(h, rock.Seed);
        }

        /// <summary>
        /// Content hash of a chunk: its bricks, the settings and the extent tiles its meshing reads (extent clipping).
        /// </summary>
        public ulong ChunkHash(in ChunkSummary summary, int2 chunk, in TileExtent extent, ulong settingsHash)
        {
            ulong h = Mix(settingsHash ^ summary.BrickHashSum, (uint)summary.BrickCount);
            if (!extent.IsCreated)
            {
                return Mix(h, 0xFFFFFFFFu);
            }

            int b = Settings.Grid.ChunkBricks;
            int2 tileMin = CoordMath.FloorDiv(chunk * b - 1, extent.TileBricks);
            int2 tileMax = CoordMath.FloorDiv(chunk * b + b, extent.TileBricks);
            for (int z = tileMin.y; z <= tileMax.y; z++)
            {
                for (int x = tileMin.x; x <= tileMax.x; x++)
                {
                    h = Mix(h, extent.Tiles.Contains(new int2(x, z)) ? 1u : 0u);
                }
            }

            return Mix(h, (uint)extent.TileBricks);
        }

        /// <summary>
        /// Chunks to bake, sorted by (z, x): every summarised chunk whose own columns overlap the extent (all of them
        /// without an extent). Chunks outside the extent mesh to nothing because the mesher clips to it.
        /// </summary>
        public List<int2> ChunksToBake(NativeParallelHashMap<int2, ChunkSummary> summaries, in TileExtent extent)
        {
            var result = new List<int2>(summaries.Count());
            int b = Settings.Grid.ChunkBricks;
            using (NativeArray<int2> keys = summaries.GetKeyArray(Allocator.Temp))
            {
                foreach (int2 chunk in keys)
                {
                    if (!extent.IsCreated || OverlapsExtent(chunk, b, extent))
                    {
                        result.Add(chunk);
                    }
                }
            }

            result.Sort((a, c) => a.y != c.y ? a.y.CompareTo(c.y) : a.x.CompareTo(c.x));
            return result;
        }

        /// <summary>True if the slot has no job.</summary>
        public bool IsFree(int slot) => !_slots[slot].Busy;

        /// <summary>True if the slot's job has finished (or the slot is free).</summary>
        public bool IsCompleted(int slot) => !_slots[slot].Busy || _slots[slot].Handle.IsCompleted;

        /// <summary>The chunk a busy slot is baking.</summary>
        public int2 SlotChunk(int slot) => _slots[slot].Chunk;

        /// <summary>Schedules baking one chunk into a free slot.</summary>
        public void Schedule(int slot, in FieldSnapshot snapshot, in TileExtent extent, int2 chunk, in ChunkSummary summary)
        {
            ref Slot s = ref _slots[slot];
            if (s.Busy)
            {
                throw new InvalidOperationException("Slot is busy.");
            }

            int b = Settings.Grid.ChunkBricks;
            int pad = TerrainBakeSettings.PadBricksFor(Settings.Lod, Settings.Grid.BrickSize);
            int stride = 1 << Settings.Lod;
            s.Chunk = chunk;
            s.Busy = true;
            s.Handle = new ChunkBakeJob
            {
                Skirt = s.Skirt,
                Sides = SkirtSidesFor(chunk, extent),
                MarginVoxels = Settings.MarginVoxels,
                SectionCells = Settings.Grid.ChunkVoxels / stride,
                CellSize = Settings.Grid.VoxelSize * stride,
                SkirtDepth = Settings.Grid.VoxelSize * stride * TerrainBakeSettings.SkirtDepthCells,
                SkirtFlare = Settings.Grid.VoxelSize * stride * math.clamp(Settings.SkirtFlareCells, 0f, 1f),
                Snapshot = snapshot,
                ExtentTiles = extent.Tiles,
                ExtentTileBricks = extent.TileBricks,
                ClipToExtent = extent.IsCreated,
                Mesh = Settings.Mesh,
                ChunkBricks = b,
                Chunk = chunk,
                SectionMin = CoordMath.FloorDiv(summary.MinBrickY - pad, b),
                SectionMax = CoordMath.FloorDiv(summary.MaxBrickY + pad, b),
                Scratch = s.Scratch,
                Raw = s.Raw,
                Output = s.Output,
                Stats = s.Stats,
            }.Schedule();
        }

        /// <summary>
        /// Completes a slot's job and returns its compressed blob (empty if the chunk has no surface). The returned
        /// array is valid until the slot is scheduled again.
        /// </summary>
        public NativeArray<byte> Complete(int slot, out ChunkBakeStats stats)
        {
            ref Slot s = ref _slots[slot];
            s.Handle.Complete();
            s.Busy = false;
            stats = new ChunkBakeStats
            {
                RawBytes = s.Stats[0],
                Sections = s.Stats[1],
                Vertices = s.Stats[2],
                Triangles = s.Stats[3],
                SkirtTriangles = s.Stats[4],
                CompressedBytes = s.Output.Length,
            };
            return s.Output.AsArray();
        }

        /// <summary>Completes every running job and discards the results (cancel).</summary>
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

        /// <summary>
        /// Bakes every chunk synchronously and passes each non-empty compressed blob to <paramref name="onBlob"/>
        /// (copy it; the array is reused). For tests and tools without an editor loop.
        /// </summary>
        public void BakeAll(TerrainField field, in TileExtent extent, Action<int2, NativeArray<byte>, ChunkBakeStats> onBlob)
        {
            using (NativeParallelHashMap<int2, ChunkSummary> summaries = SummarizeChunks(field, Settings.Grid, Allocator.TempJob,
                       TerrainBakeSettings.PadBricksFor(Settings.Lod, Settings.Grid.BrickSize)))
            {
                List<int2> chunks = ChunksToBake(summaries, extent);
                FieldSnapshot snapshot = field.Snapshot;
                int next = 0;
                while (next < chunks.Count)
                {
                    int started = 0;
                    for (int i = 0; i < _slots.Length && next < chunks.Count; i++)
                    {
                        Schedule(i, snapshot, extent, chunks[next], summaries[chunks[next]]);
                        next++;
                        started++;
                    }

                    for (int i = 0; i < started; i++)
                    {
                        NativeArray<byte> blob = Complete(i, out ChunkBakeStats stats);
                        if (blob.Length > 0)
                        {
                            onBlob(_slots[i].Chunk, blob, stats);
                        }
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
                _slots[i].Skirt.Dispose();
                _slots[i].Raw.Dispose();
                _slots[i].Output.Dispose();
                _slots[i].Stats.Dispose();
            }
        }

        /// <summary>Lateral faces with a possible neighbour: none toward chunks outside the extent (open world edge, P-6).</summary>
        private SkirtSides SkirtSidesFor(int2 chunk, in TileExtent extent)
        {
            if (!extent.IsCreated)
            {
                return SkirtSides.All;
            }

            int b = Settings.Grid.ChunkBricks;
            SkirtSides sides = SkirtSides.None;
            sides |= OverlapsExtent(chunk + new int2(-1, 0), b, extent) ? SkirtSides.NegativeX : SkirtSides.None;
            sides |= OverlapsExtent(chunk + new int2(1, 0), b, extent) ? SkirtSides.PositiveX : SkirtSides.None;
            sides |= OverlapsExtent(chunk + new int2(0, -1), b, extent) ? SkirtSides.NegativeZ : SkirtSides.None;
            sides |= OverlapsExtent(chunk + new int2(0, 1), b, extent) ? SkirtSides.PositiveZ : SkirtSides.None;
            return sides;
        }

        /// <summary>True if any tile of the extent overlaps the chunk's columns.</summary>
        internal static bool OverlapsExtent(int2 chunk, int chunkBricks, in TileExtent extent)
        {
            int2 tileMin = CoordMath.FloorDiv(chunk * chunkBricks, extent.TileBricks);
            int2 tileMax = CoordMath.FloorDiv(chunk * chunkBricks + chunkBricks - 1, extent.TileBricks);
            for (int z = tileMin.y; z <= tileMax.y; z++)
            {
                for (int x = tileMin.x; x <= tileMax.x; x++)
                {
                    if (extent.Tiles.Contains(new int2(x, z)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static ulong Mix(ulong h, uint value)
        {
            ulong z = h ^ (value + 0x9E3779B97F4A7C15UL + (h << 6) + (h >> 2));
            z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
            z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
            return z ^ (z >> 31);
        }

        [BurstCompile]
        private struct SummarizeJob : IJob
        {
            [ReadOnly] public NativeArray<BrickRecord> Records;
            [ReadOnly] public NativeArray<ulong> Hashes;
            public int ChunkBricks;
            public int Pad;
            public NativeParallelHashMap<int2, ChunkSummary> Output;

            public void Execute()
            {
                for (int i = 0; i < Records.Length; i++)
                {
                    int3 brick = Records[i].Coord;
                    ulong hash = Hashes[i];
                    int2 min = CoordMath.FloorDiv(brick.xz - Pad, ChunkBricks);
                    int2 max = CoordMath.FloorDiv(brick.xz + Pad, ChunkBricks);
                    for (int z = min.y; z <= max.y; z++)
                    {
                        for (int x = min.x; x <= max.x; x++)
                        {
                            var chunk = new int2(x, z);
                            if (Output.TryGetValue(chunk, out ChunkSummary s))
                            {
                                s.BrickHashSum += hash;
                                s.MinBrickY = math.min(s.MinBrickY, brick.y);
                                s.MaxBrickY = math.max(s.MaxBrickY, brick.y);
                                s.BrickCount++;
                                Output[chunk] = s;
                            }
                            else
                            {
                                Output.Add(chunk, new ChunkSummary { BrickHashSum = hash, MinBrickY = brick.y, MaxBrickY = brick.y, BrickCount = 1 });
                            }
                        }
                    }
                }
            }
        }

        [BurstCompile]
        private unsafe struct ChunkBakeJob : IJob
        {
            public FieldSnapshot Snapshot;

            [ReadOnly, NativeDisableContainerSafetyRestriction]
            public NativeParallelHashSet<int2> ExtentTiles;

            public int ExtentTileBricks;
            public bool ClipToExtent;
            public MeshSettings Mesh;
            public int ChunkBricks;
            public int2 Chunk;
            public int SectionMin;
            public int SectionMax;
            public MeshBuildResult Scratch;
            public NativeList<uint> Skirt;
            public SkirtSides Sides;
            public int MarginVoxels;
            public int SectionCells;
            public float CellSize;
            public float SkirtDepth;
            public float SkirtFlare;
            public NativeList<byte> Raw;
            public NativeList<byte> Output;
            public NativeArray<int> Stats;

            public void Execute()
            {
                TerrainBlob.Begin(ref Raw, Mesh.QuantizeSteps, Snapshot.VoxelSize, MarginVoxels);
                int skirtTriangles = 0;
                var extent = new TileExtent { Tiles = ExtentTiles, TileBricks = ExtentTileBricks };
                int sections = 0;
                int vertices = 0;
                int triangles = 0;
                for (int sy = SectionMin; sy <= SectionMax; sy++)
                {
                    var brickMin = new int3(Chunk.x * ChunkBricks, sy * ChunkBricks, Chunk.y * ChunkBricks);
                    SurfaceNetsJob job = SurfaceNetsMesher.CreateJob(Snapshot, brickMin, brickMin + (ChunkBricks - 1), Mesh, Scratch,
                        ClipToExtent ? extent : default);
                    job.Execute();
                    if (Scratch.Indices.Length == 0)
                    {
                        continue;
                    }

                    int surfaceVertices = Scratch.Vertices.Length;
                    SkirtBuilder.Build(Scratch.Vertices, Scratch.Indices, SectionCells, CellSize, SkirtDepth, SkirtFlare, Sides, Skirt);
                    float3 boundsMin = Scratch.Bounds[0];
                    float3 boundsMax = Scratch.Bounds[1];
                    for (int i = surfaceVertices; i < Scratch.Vertices.Length; i++)
                    {
                        boundsMin = math.min(boundsMin, Scratch.Vertices[i].Position);
                        boundsMax = math.max(boundsMax, Scratch.Vertices[i].Position);
                    }

                    Scratch.Bounds[0] = boundsMin;
                    Scratch.Bounds[1] = boundsMax;
                    TerrainBlob.AppendSection(ref Raw, Scratch, sy, Skirt);
                    skirtTriangles += Skirt.Length / 3;
                    sections++;
                    vertices += Scratch.Vertices.Length;
                    triangles += Scratch.Indices.Length / 3;
                }

                Stats[1] = sections;
                Stats[2] = vertices;
                Stats[3] = triangles;
                Stats[4] = skirtTriangles;
                if (sections == 0)
                {
                    Stats[0] = 0;
                    Output.Clear();
                    return;
                }

                Stats[0] = Raw.Length;
                Output.ResizeUninitialized(Lz4.MaxCompressedLength(Raw.Length));
                int length = Lz4.Compress(Raw.GetUnsafeReadOnlyPtr(), Raw.Length, Output.GetUnsafePtr(), Output.Length);
                Output.ResizeUninitialized(math.max(0, length));
            }
        }
    }

    /// <summary>Statistics of one baked chunk.</summary>
    public struct ChunkBakeStats
    {
        /// <summary>Uncompressed blob size in bytes (0 if the chunk has no surface).</summary>
        public int RawBytes;

        /// <summary>Compressed blob size in bytes.</summary>
        public int CompressedBytes;

        /// <summary>Non-empty sections.</summary>
        public int Sections;

        /// <summary>Vertices of all sections.</summary>
        public int Vertices;

        /// <summary>Triangles of all sections.</summary>
        public int Triangles;

        /// <summary>Skirt triangles (LOD seams, T-19), not counted in <see cref="Triangles"/>.</summary>
        public int SkirtTriangles;

        /// <summary>Foliage instances (T-23).</summary>
        public int Instances;
    }
}
