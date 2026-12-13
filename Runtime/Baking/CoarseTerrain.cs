using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Baking
{
    /// <summary>
    /// Coarse surface blob of one chunk (T-33, TC-40, layer <see cref="BakeLayers.Coarse"/>): the top surface height at
    /// every corner of a grid of cells (default 4 m, so (n + 1)² heights; NaN where a column has no surface) and the
    /// dominant material of each cell (255 for none). LZ4-compressed in the archive.
    /// </summary>
    public static class CoarseBlob
    {
        /// <summary>Format magic ("LPWC").</summary>
        public const uint Magic = 0x4357504C;

        /// <summary>Format version.</summary>
        public const int Version = 1;

        /// <summary>Header bytes: magic, version, cells per side, cell size.</summary>
        public const int HeaderBytes = 16;

        /// <summary>Material of a cell without surface.</summary>
        public const byte NoMaterial = 255;

        /// <summary>Uncompressed size for <paramref name="cells"/> cells per side.</summary>
        public static int RawSize(int cells) => HeaderBytes + (cells + 1) * (cells + 1) * 4 + cells * cells;

        /// <summary>Reads a blob's header and arrays (views of <paramref name="raw"/>).</summary>
        public static unsafe bool TryRead(NativeArray<byte> raw, out int cells, out float cellSize, out NativeArray<float> heights, out NativeArray<byte> materials)
        {
            cells = 0;
            cellSize = 0f;
            heights = default;
            materials = default;
            if (!raw.IsCreated || raw.Length < HeaderBytes)
            {
                return false;
            }

            var p = (int*)raw.GetUnsafeReadOnlyPtr();
            if ((uint)p[0] != Magic || p[1] != Version || p[2] <= 0 || p[2] > 1024 || raw.Length != RawSize(p[2]))
            {
                return false;
            }

            cells = p[2];
            cellSize = ((float*)p)[3];
            int corners = (cells + 1) * (cells + 1);
            heights = raw.GetSubArray(HeaderBytes, corners * 4).Reinterpret<float>(1);
            materials = raw.GetSubArray(HeaderBytes + corners * 4, cells * cells);
            return true;
        }
    }

    /// <summary>
    /// Bakes the coarse surface lookup (T-33, TC-40) from a terrain field: one Burst job per chunk scans each corner's
    /// column from the top of the chunk's bricks down to the first solid voxel and interpolates the crossing. Overhangs
    /// and caves therefore report the top surface only.
    /// </summary>
    public static class CoarseChunkBaker
    {
        /// <summary>Default cell size in metres.</summary>
        public const float DefaultCellSize = 4f;

        /// <summary>Format revision (part of every chunk hash).</summary>
        public const int Revision = 1;

        /// <summary>Cells per chunk side for a cell size (at least 1; the chunk size is rounded to whole cells).</summary>
        public static int CellsPerChunk(ChunkGrid grid, float cellSize) => math.max(1, (int)math.round(grid.ChunkWorldSize / math.max(0.25f, cellSize)));

        /// <summary>Content hash of a chunk: its bricks, ground, cell size and the extent tiles it covers.</summary>
        public static ulong ChunkHash(TerrainField field, ChunkGrid grid, in ChunkSummary summary, int2 chunk, in TileExtent extent, float cellSize)
        {
            ulong h = Mix(0xC0A2_5E00_0000_0001UL ^ summary.BrickHashSum, (uint)summary.BrickCount);
            h = Mix(h, Revision);
            h = Mix(h, math.asuint(cellSize));
            h = Mix(h, (uint)chunk.x);
            h = Mix(h, (uint)chunk.y);
            h = Mix(h, (uint)field.GroundBrickY);
            h = Mix(h, field.GroundValue.MaterialBits);
            h = Mix(h, math.asuint(grid.VoxelSize));
            h = Mix(h, (uint)grid.ChunkBricks);
            if (extent.IsCreated)
            {
                int b = grid.ChunkBricks;
                int2 tileMin = CoordMath.FloorDiv(chunk * b, extent.TileBricks);
                int2 tileMax = CoordMath.FloorDiv(chunk * b + b, extent.TileBricks);
                for (int z = tileMin.y; z <= tileMax.y; z++)
                {
                    for (int x = tileMin.x; x <= tileMax.x; x++)
                    {
                        h = Mix(h, extent.Tiles.Contains(new int2(x, z)) ? 1u : 0u);
                    }
                }
            }

            return h == 0UL ? 1UL : h;
        }

        /// <summary>
        /// Bakes one chunk into <paramref name="output"/> (LZ4-compressed; empty if no column of the chunk has a surface).
        /// </summary>
        public static unsafe void Bake(in FieldSnapshot snapshot, ChunkGrid grid, in TileExtent extent, int2 chunk, in ChunkSummary summary, float cellSize,
            NativeList<byte> output, out ChunkBakeStats stats)
        {
            int cells = CellsPerChunk(grid, cellSize);
            var raw = new NativeList<byte>(CoarseBlob.RawSize(cells), Allocator.TempJob);
            var found = new NativeArray<int>(1, Allocator.TempJob);
            TileExtent noExtent = extent.IsCreated ? default : TileExtent.Create(16, Allocator.TempJob, 1);
            try
            {
                int brickSize = grid.BrickSize;
                int top = (summary.MaxBrickY + 1) * brickSize + 1;
                int bottom = summary.MinBrickY * brickSize - 1;
                if (snapshot.GroundBrickY != FieldConstants.NoGround)
                {
                    bottom = math.min(bottom, snapshot.GroundBrickY * brickSize - 1);
                }

                new BakeJob
                {
                    Snapshot = snapshot, Extent = extent.IsCreated ? extent : noExtent, HasExtent = extent.IsCreated, Origin = new float2(chunk.x, chunk.y) * grid.ChunkWorldSize,
                    CellSize = grid.ChunkWorldSize / cells, Cells = cells, Top = top, Bottom = bottom, Raw = raw, Output = output, Found = found,
                }.Run();
                stats = default;
                stats.RawBytes = raw.Length;
                stats.CompressedBytes = output.Length;
                if (found[0] == 0)
                {
                    output.Clear();
                    stats = default; // an empty chunk has no blob
                }
            }
            finally
            {
                raw.Dispose();
                found.Dispose();
                if (noExtent.IsCreated)
                {
                    noExtent.Dispose();
                }
            }
        }

        /// <summary>Bakes every chunk of a field (tests and the streaming test world).</summary>
        public static void BakeAll(TerrainField field, ChunkGrid grid, in TileExtent extent, float cellSize, Action<int2, NativeArray<byte>, ChunkBakeStats> onBlob)
        {
            using (NativeParallelHashMap<int2, ChunkSummary> summaries = TerrainChunkBaker.SummarizeChunks(field, grid, Allocator.TempJob))
            using (NativeArray<int2> keys = summaries.GetKeyArray(Allocator.Temp))
            {
                var output = new NativeList<byte>(4096, Allocator.TempJob);
                try
                {
                    FieldSnapshot snapshot = field.Snapshot;
                    foreach (int2 chunk in keys)
                    {
                        Bake(snapshot, grid, extent, chunk, summaries[chunk], cellSize, output, out ChunkBakeStats stats);
                        if (output.Length > 0)
                        {
                            onBlob(chunk, output.AsArray(), stats);
                        }
                    }
                }
                finally
                {
                    output.Dispose();
                }
            }
        }

        private static ulong Mix(ulong h, uint value)
        {
            ulong z = h ^ (value + 0x9E3779B97F4A7C15UL + (h << 6) + (h >> 2));
            z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
            z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
            return z ^ (z >> 31);
        }

        [BurstCompile]
        private unsafe struct BakeJob : IJob
        {
            [ReadOnly] public FieldSnapshot Snapshot;
            [ReadOnly] public TileExtent Extent;
            public bool HasExtent;
            public float2 Origin;
            public float CellSize;
            public int Cells;
            public int Top;
            public int Bottom;
            public NativeList<byte> Raw;
            public NativeList<byte> Output;
            public NativeArray<int> Found;

            public void Execute()
            {
                int size = CoarseBlob.RawSize(Cells);
                Raw.ResizeUninitialized(size);
                var p = (int*)Raw.GetUnsafePtr();
                p[0] = (int)CoarseBlob.Magic;
                p[1] = CoarseBlob.Version;
                p[2] = Cells;
                ((float*)p)[3] = CellSize;
                var heights = (float*)((byte*)p + CoarseBlob.HeaderBytes);
                byte* materials = (byte*)(heights + (Cells + 1) * (Cells + 1));
                var sampler = new FieldSampler(Snapshot);
                float voxel = Snapshot.VoxelSize;
                int any = 0;
                for (int z = 0; z <= Cells; z++)
                {
                    for (int x = 0; x <= Cells; x++)
                    {
                        float2 world = Origin + new float2(x, z) * CellSize;
                        float h = TopSurface(ref sampler, world / voxel) * voxel;
                        heights[z * (Cells + 1) + x] = h;
                        any |= math.isnan(h) ? 0 : 1;
                    }
                }

                for (int z = 0; z < Cells; z++)
                {
                    for (int x = 0; x < Cells; x++)
                    {
                        // The material just below the surface at the cell's centre.
                        float2 world = Origin + (new float2(x, z) + 0.5f) * CellSize;
                        float h = TopSurface(ref sampler, world / voxel);
                        byte m = CoarseBlob.NoMaterial;
                        if (!math.isnan(h))
                        {
                            var v = new int3((int)math.floor(world.x / voxel), (int)math.floor(h - 0.5f), (int)math.floor(world.y / voxel));
                            m = MaterialMix.Dominant(sampler.GetVoxel(v).MaterialBits);
                        }

                        materials[z * Cells + x] = m;
                    }
                }

                Found[0] = any;
                Output.ResizeUninitialized(Lz4.MaxCompressedLength(size));
                int length = Lz4.Compress((byte*)Raw.GetUnsafeReadOnlyPtr(), size, (byte*)Output.GetUnsafePtr(), Output.Length);
                Output.ResizeUninitialized(math.max(0, length));
            }

            /// <summary>Voxel-space height of the first air-to-solid crossing from the top, or NaN.</summary>
            private float TopSurface(ref FieldSampler sampler, float2 xz)
            {
                if (HasExtent && !Extent.ContainsColumn((int2)math.floor(xz), Snapshot.BrickShift))
                {
                    return float.NaN;
                }

                float y = Top;
                float above = sampler.Sample(new float3(xz.x, y, xz.y));
                if (above <= 0f)
                {
                    return y; // solid to the top of the stored bricks
                }

                while (y > Bottom)
                {
                    // Sphere-trace through air (distances are in voxels and never overestimate), at least one voxel a step.
                    float step = math.max(1f, above * 0.9f);
                    float next = math.max(Bottom, y - step);
                    float d = sampler.Sample(new float3(xz.x, next, xz.y));
                    if (d <= 0f)
                    {
                        // Refine within the last step: walk down in whole voxels, then interpolate linearly.
                        float hiY = y, hiD = above;
                        for (float yy = y - 1f; yy > next; yy -= 1f)
                        {
                            float dd = sampler.Sample(new float3(xz.x, yy, xz.y));
                            if (dd <= 0f)
                            {
                                return yy + dd / (dd - hiD) * (hiY - yy);
                            }

                            hiY = yy;
                            hiD = dd;
                        }

                        return next + d / (d - hiD) * (hiY - next);
                    }

                    y = next;
                    above = d;
                }

                return float.NaN;
            }
        }
    }

    /// <summary>
    /// The always-resident coarse surface of a world (T-33, TC-40): every chunk's <see cref="CoarseBlob"/> read when the
    /// world loads. Answers approximate heights and surface materials anywhere, loaded or not. Read-only once built, so
    /// any thread may query it.
    /// </summary>
    public sealed class CoarseTerrainMap
    {
        private readonly Dictionary<ChunkCoord, int> _slots;
        private readonly float[] _heights;
        private readonly byte[] _materials;

        private CoarseTerrainMap(ChunkGrid grid, int cells, Dictionary<ChunkCoord, int> slots, float[] heights, byte[] materials)
        {
            Grid = grid;
            Cells = cells;
            CellSize = grid.ChunkWorldSize / cells;
            _slots = slots;
            _heights = heights;
            _materials = materials;
        }

        /// <summary>The world's chunk grid.</summary>
        public ChunkGrid Grid { get; }

        /// <summary>Cells per chunk side.</summary>
        public int Cells { get; }

        /// <summary>Cell size in metres.</summary>
        public float CellSize { get; }

        /// <summary>Chunks with coarse data.</summary>
        public int ChunkCount => _slots.Count;

        /// <summary>Managed memory held, in bytes.</summary>
        public long Bytes => _heights.LongLength * 4 + _materials.LongLength;

        /// <summary>Reads every coarse blob of an archive (null if it has none). Safe on a background thread.</summary>
        public static unsafe CoarseTerrainMap Load(ChunkArchive archive)
        {
            var entries = new List<ChunkArchiveEntry>();
            foreach (ChunkArchiveEntry e in archive.Entries)
            {
                if (e.Layer == BakeLayers.Coarse)
                {
                    entries.Add(e);
                }
            }

            if (entries.Count == 0)
            {
                return null;
            }

            var slots = new Dictionary<ChunkCoord, int>(entries.Count);
            float[] heights = null;
            byte[] materials = null;
            int cells = 0;
            using (var stream = new FileStream(archive.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var compressed = new byte[4096];
                var raw = new NativeArray<byte>(4096, Allocator.Persistent);
                try
                {
                    foreach (ChunkArchiveEntry e in entries)
                    {
                        if (compressed.Length < e.Length)
                        {
                            compressed = new byte[e.Length];
                        }

                        if (raw.Length < e.RawLength)
                        {
                            raw.Dispose();
                            raw = new NativeArray<byte>(e.RawLength, Allocator.Persistent);
                        }

                        stream.Position = e.Offset;
                        int read = 0;
                        while (read < e.Length)
                        {
                            int n = stream.Read(compressed, read, e.Length - read);
                            if (n <= 0)
                            {
                                break;
                            }

                            read += n;
                        }

                        int length;
                        fixed (byte* src = compressed)
                        {
                            length = Lz4.Decompress(src, e.Length, (byte*)raw.GetUnsafePtr(), e.RawLength);
                        }

                        if (length != e.RawLength || !CoarseBlob.TryRead(raw.GetSubArray(0, length), out int n2, out _, out NativeArray<float> h, out NativeArray<byte> m))
                        {
                            continue;
                        }

                        if (cells == 0)
                        {
                            cells = n2;
                            heights = new float[entries.Count * (cells + 1) * (cells + 1)];
                            materials = new byte[entries.Count * cells * cells];
                        }

                        if (n2 != cells)
                        {
                            continue;
                        }

                        int slot = slots.Count;
                        slots.Add(e.Chunk, slot);
                        NativeArray<float>.Copy(h, 0, heights, slot * h.Length, h.Length);
                        NativeArray<byte>.Copy(m, 0, materials, slot * m.Length, m.Length);
                    }
                }
                finally
                {
                    raw.Dispose();
                }
            }

            return cells > 0 ? new CoarseTerrainMap(archive.Grid, cells, slots, heights, materials) : null;
        }

        /// <summary>True if the chunk under a position has coarse data.</summary>
        public bool Covers(float2 xz) => _slots.ContainsKey(Grid.WorldToChunk(new float3(xz.x, 0f, xz.y)));

        /// <summary>
        /// The approximate top surface height at a position: bilinear between the four corners of its cell (corners
        /// without surface are left out). False where the coarse data has no surface.
        /// </summary>
        public bool TryGetHeight(float2 xz, out float height)
        {
            height = float.NaN;
            ChunkCoord chunk = Grid.WorldToChunk(new float3(xz.x, 0f, xz.y));
            if (!_slots.TryGetValue(chunk, out int slot))
            {
                return false;
            }

            float2 local = (xz - new float2(chunk.X, chunk.Z) * Grid.ChunkWorldSize) / CellSize;
            int2 c = math.clamp((int2)math.floor(local), 0, Cells - 1);
            float2 f = math.saturate(local - c);
            int stride = Cells + 1;
            int b = slot * stride * stride;
            float h00 = _heights[b + c.y * stride + c.x];
            float h10 = _heights[b + c.y * stride + c.x + 1];
            float h01 = _heights[b + (c.y + 1) * stride + c.x];
            float h11 = _heights[b + (c.y + 1) * stride + c.x + 1];
            float w00 = (1f - f.x) * (1f - f.y), w10 = f.x * (1f - f.y), w01 = (1f - f.x) * f.y, w11 = f.x * f.y;
            float sum = 0f, weight = 0f;
            Accumulate(h00, w00, ref sum, ref weight);
            Accumulate(h10, w10, ref sum, ref weight);
            Accumulate(h01, w01, ref sum, ref weight);
            Accumulate(h11, w11, ref sum, ref weight);
            if (weight <= 1e-6f)
            {
                // Only corners with no weight have a surface: take the highest of them.
                float best = float.NegativeInfinity;
                best = math.isnan(h00) ? best : math.max(best, h00);
                best = math.isnan(h10) ? best : math.max(best, h10);
                best = math.isnan(h01) ? best : math.max(best, h01);
                best = math.isnan(h11) ? best : math.max(best, h11);
                if (float.IsNegativeInfinity(best))
                {
                    return false;
                }

                height = best;
                return true;
            }

            height = sum / weight;
            return true;
        }

        /// <summary>The dominant palette material of the cell under a position (-1 without surface).</summary>
        public int GetMaterial(float2 xz)
        {
            ChunkCoord chunk = Grid.WorldToChunk(new float3(xz.x, 0f, xz.y));
            if (!_slots.TryGetValue(chunk, out int slot))
            {
                return -1;
            }

            float2 local = (xz - new float2(chunk.X, chunk.Z) * Grid.ChunkWorldSize) / CellSize;
            int2 c = math.clamp((int2)math.floor(local), 0, Cells - 1);
            byte m = _materials[slot * Cells * Cells + c.y * Cells + c.x];
            return m == CoarseBlob.NoMaterial ? -1 : m;
        }

        /// <summary>
        /// Intersects a ray with the coarse surface (heightfield march in half-cell steps, then bisection). Only the top
        /// surface exists here: rays from inside caves hit nothing useful.
        /// </summary>
        public bool Raycast(float3 origin, float3 direction, float maxDistance, out float3 point, out float distance)
        {
            point = default;
            distance = 0f;
            direction = math.normalizesafe(direction);
            if (math.all(direction == float3.zero))
            {
                return false;
            }

            float step = CellSize * 0.5f;
            float t0 = 0f;
            bool hadAbove = false;
            for (float t = 0f; t <= maxDistance + step; t += step)
            {
                float tc = math.min(t, maxDistance);
                float3 p = origin + direction * tc;
                if (!TryGetHeight(p.xz, out float h))
                {
                    hadAbove = false;
                    t0 = tc;
                    continue;
                }

                if (p.y > h)
                {
                    hadAbove = true;
                    t0 = tc;
                    continue;
                }

                if (!hadAbove)
                {
                    if (tc == 0f)
                    {
                        point = new float3(p.x, h, p.z);
                        return true; // starts below the surface
                    }

                    t0 = tc;
                    continue;
                }

                float lo = t0, hi = tc;
                for (int i = 0; i < 16; i++)
                {
                    float mid = (lo + hi) * 0.5f;
                    float3 q = origin + direction * mid;
                    if (TryGetHeight(q.xz, out float hq) && q.y <= hq)
                    {
                        hi = mid;
                    }
                    else
                    {
                        lo = mid;
                    }
                }

                distance = hi;
                point = origin + direction * hi;
                return true;
            }

            return false;
        }

        private static void Accumulate(float h, float w, ref float sum, ref float weight)
        {
            if (!math.isnan(h) && w > 0f)
            {
                sum += h * w;
                weight += w;
            }
        }
    }
}
