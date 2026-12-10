using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// Bakes foliage into per-chunk blobs (T-23, CH-05): assigns every instance to the chunk containing its position,
    /// sorts each chunk's instances by type and variant, hashes them for incremental bakes and writes a
    /// <see cref="FoliageBlob"/>. The editor's <c>FoliageBakeStep</c> drives it; tests use it directly.
    /// </summary>
    public sealed class FoliageChunkBaker : IDisposable
    {
        /// <summary>Format revision; part of every chunk hash. Bump it when the blob changes.</summary>
        public const int Revision = 1;

        private readonly ChunkGrid _grid;
        private readonly List<ChunkCoord> _chunks = new List<ChunkCoord>();
        private readonly Dictionary<ChunkCoord, int> _chunkIndex = new Dictionary<ChunkCoord, int>();
        private NativeList<BakeItem> _items;
        private NativeList<int2> _ranges;
        private NativeList<ulong> _hashes;
        private NativeList<byte> _raw;
        private NativeList<byte> _output;
        private NativeArray<int> _stats;

        /// <summary>One instance with its world position and chunk, as sorted for the bake.</summary>
        public struct BakeItem
        {
            /// <summary>Chunk coordinate.</summary>
            public int2 Chunk;

            /// <summary>World position.</summary>
            public float3 Position;

            /// <summary>The instance (position fields still quantised for its storage tile).</summary>
            public FoliageInstance Instance;
        }

        /// <summary>Creates a baker for a chunk grid.</summary>
        public FoliageChunkBaker(ChunkGrid grid)
        {
            _grid = grid;
            _items = new NativeList<BakeItem>(1024, Allocator.Persistent);
            _ranges = new NativeList<int2>(64, Allocator.Persistent);
            _hashes = new NativeList<ulong>(64, Allocator.Persistent);
            _raw = new NativeList<byte>(1 << 16, Allocator.Persistent);
            _output = new NativeList<byte>(1 << 16, Allocator.Persistent);
            _stats = new NativeArray<int>(2, Allocator.Persistent);
        }

        /// <summary>Chunks with at least one instance, sorted by Z, then X (valid after <see cref="Prepare"/>).</summary>
        public IReadOnlyList<ChunkCoord> Chunks => _chunks;

        /// <summary>Total instances assigned to chunks.</summary>
        public int InstanceCount => _items.Length;

        /// <summary>
        /// Partitions a grid's instances into chunks and hashes each chunk. <paramref name="typeRemap"/> maps the grid's
        /// type IDs to the IDs written to the blobs (the world's registered types); a negative entry, or an ID past its
        /// end, leaves the type's instances out. Null keeps the grid's IDs.
        /// </summary>
        public void Prepare(FoliageGrid source, int[] typeRemap = null)
        {
            _items.Clear();
            _ranges.Clear();
            _hashes.Clear();
            _chunks.Clear();
            _chunkIndex.Clear();
            if (source == null)
            {
                return;
            }

            int typeCount = typeRemap?.Length ?? FoliageInstance.MaxTypes;
            var remap = new NativeArray<int>(math.max(1, typeCount), Allocator.TempJob);
            for (int i = 0; i < typeCount; i++)
            {
                remap[i] = typeRemap == null ? i : typeRemap[i] < FoliageInstance.MaxTypes ? typeRemap[i] : -1;
            }

            long total = source.Count;
            if (total > int.MaxValue / 64)
            {
                remap.Dispose();
                throw new InvalidOperationException("Too many foliage instances for one bake.");
            }

            _items.Capacity = math.max(_items.Capacity, (int)total);
            foreach (int2 t in source.SortedTiles())
            {
                FoliageTile tile = source.GetTile(t);
                new CollectJob
                {
                    Instances = tile.Instances,
                    Quantizer = tile.Quantizer,
                    ChunkSize = _grid.ChunkWorldSize,
                    Remap = remap,
                    Items = _items,
                }.Run();
            }

            remap.Dispose();
            new SortAndHashJob { Items = _items, Ranges = _ranges, Hashes = _hashes, Seed = (ulong)Revision * 0x9E3779B97F4A7C15UL ^ (ulong)_grid.GetHashCode() }.Run();
            for (int i = 0; i < _ranges.Length; i++)
            {
                var chunk = new ChunkCoord(_items[_ranges[i].x].Chunk);
                _chunkIndex[chunk] = i;
                _chunks.Add(chunk);
            }
        }

        /// <summary>Content hash of a chunk's foliage (0 if the chunk has none).</summary>
        public ulong ChunkHash(ChunkCoord chunk) => _chunkIndex.TryGetValue(chunk, out int i) ? _hashes[i] : 0UL;

        /// <summary>Number of instances in a chunk.</summary>
        public int ChunkInstanceCount(ChunkCoord chunk) => _chunkIndex.TryGetValue(chunk, out int i) ? _ranges[i].y : 0;

        /// <summary>
        /// Bakes one chunk and returns its LZ4-compressed blob (empty if the chunk has no foliage). The array is valid
        /// until the next call.
        /// </summary>
        public NativeArray<byte> Bake(ChunkCoord chunk, out ChunkBakeStats stats)
        {
            stats = default;
            if (!_chunkIndex.TryGetValue(chunk, out int i))
            {
                _output.Clear();
                return _output.AsArray();
            }

            int2 range = _ranges[i];
            new EncodeJob
            {
                Items = _items.AsArray().GetSubArray(range.x, range.y),
                ChunkOrigin = new float2(chunk.X, chunk.Z) * _grid.ChunkWorldSize,
                ChunkSize = _grid.ChunkWorldSize,
                Raw = _raw,
                Output = _output,
                Stats = _stats,
            }.Run();
            stats.RawBytes = _raw.Length;
            stats.CompressedBytes = _output.Length;
            stats.Instances = range.y;
            return _output.AsArray();
        }

        /// <summary>Uncompressed blob of the last <see cref="Bake"/> (valid until the next call).</summary>
        public NativeArray<byte> LastRawBlob => _raw.AsArray();

        /// <summary>Frees native memory.</summary>
        public void Dispose()
        {
            if (_items.IsCreated)
            {
                _items.Dispose();
                _ranges.Dispose();
                _hashes.Dispose();
                _raw.Dispose();
                _output.Dispose();
                _stats.Dispose();
            }
        }

        [BurstCompile]
        private struct CollectJob : IJob
        {
            [ReadOnly] public NativeArray<FoliageInstance> Instances;
            [ReadOnly] public NativeArray<int> Remap;
            public FoliageQuantizer Quantizer;
            public float ChunkSize;
            public NativeList<BakeItem> Items;

            public void Execute()
            {
                for (int i = 0; i < Instances.Length; i++)
                {
                    FoliageInstance inst = Instances[i];
                    int type = inst.TypeId;
                    int mapped = type < Remap.Length ? Remap[type] : -1;
                    if (mapped < 0)
                    {
                        continue;
                    }

                    inst.TypeVariant = (ushort)((mapped << FoliageInstance.VariantBits) | inst.Variant);
                    float3 p = Quantizer.Decode(inst);
                    Items.Add(new BakeItem { Chunk = (int2)math.floor(p.xz / ChunkSize), Position = p, Instance = inst });
                }
            }
        }

        private struct ItemOrder : IComparer<BakeItem>
        {
            public int Compare(BakeItem a, BakeItem b)
            {
                if (a.Chunk.y != b.Chunk.y)
                {
                    return a.Chunk.y.CompareTo(b.Chunk.y);
                }

                if (a.Chunk.x != b.Chunk.x)
                {
                    return a.Chunk.x.CompareTo(b.Chunk.x);
                }

                int c = FoliageInstance.CompareForBake(a.Instance, b.Instance);
                if (c != 0)
                {
                    return c;
                }

                // Same instance data in two storage tiles (positions quantised differently): order by world position.
                c = a.Position.x.CompareTo(b.Position.x);
                return c != 0 ? c : a.Position.z.CompareTo(b.Position.z) != 0 ? a.Position.z.CompareTo(b.Position.z) : a.Position.y.CompareTo(b.Position.y);
            }
        }

        [BurstCompile]
        private unsafe struct SortAndHashJob : IJob
        {
            public NativeList<BakeItem> Items;
            public NativeList<int2> Ranges;
            public NativeList<ulong> Hashes;
            public ulong Seed;

            public void Execute()
            {
                NativeArray<BakeItem> items = Items.AsArray();
                items.Sort(new ItemOrder());
                int start = 0;
                for (int i = 1; i <= items.Length; i++)
                {
                    if (i == items.Length || !items[i].Chunk.Equals(items[start].Chunk))
                    {
                        Ranges.Add(new int2(start, i - start));
                        var ptr = (BakeItem*)items.GetUnsafeReadOnlyPtr() + start;
                        uint2 h = xxHash3.Hash64(ptr, (long)(i - start) * UnsafeUtility.SizeOf<BakeItem>(), Seed);
                        Hashes.Add(((ulong)h.y << 32) | h.x);
                        start = i;
                    }
                }
            }
        }

        [BurstCompile]
        private unsafe struct EncodeJob : IJob
        {
            [ReadOnly] public NativeArray<BakeItem> Items;
            public float2 ChunkOrigin;
            public float ChunkSize;
            public NativeList<byte> Raw;
            public NativeList<byte> Output;
            public NativeArray<int> Stats;

            public void Execute()
            {
                int n = Items.Length;
                float3 min = new float3(float.MaxValue), max = new float3(float.MinValue);
                int runs = 0;
                for (int i = 0; i < n; i++)
                {
                    min = math.min(min, Items[i].Position);
                    max = math.max(max, Items[i].Position);
                    if (i == 0 || Items[i].Instance.TypeVariant != Items[i - 1].Instance.TypeVariant)
                    {
                        runs++;
                    }
                }

                float originY = math.floor(min.y);
                float stepY = math.max(FoliageQuantizer.DefaultStepY, (max.y - originY) / 65535f * 1.0001f);
                var header = new FoliageBlobHeader
                {
                    Magic = FoliageBlobHeader.MagicValue,
                    Version = FoliageBlobHeader.CurrentVersion,
                    InstanceCount = n,
                    RunCount = runs,
                    Origin = new float3(ChunkOrigin.x, originY, ChunkOrigin.y),
                    StepXZ = ChunkSize / 65535f,
                    StepY = stepY,
                    BoundsMin = min,
                    BoundsMax = max,
                };
                FoliageQuantizer q = header.Quantizer;

                Raw.ResizeUninitialized(FoliageBlob.RawSize(runs, n));
                byte* dst = (byte*)Raw.GetUnsafePtr();
                UnsafeUtility.MemCpy(dst, UnsafeUtility.AddressOf(ref header), FoliageBlobHeader.Size);
                var runPtr = (FoliageRun*)(dst + FoliageBlobHeader.Size);
                var instPtr = (FoliageInstance*)(dst + FoliageBlobHeader.Size + runs * FoliageRun.Size);
                int r = -1;
                for (int i = 0; i < n; i++)
                {
                    FoliageInstance inst = Items[i].Instance;
                    if (i == 0 || inst.TypeVariant != Items[i - 1].Instance.TypeVariant)
                    {
                        r++;
                        runPtr[r] = new FoliageRun { TypeVariant = inst.TypeVariant, Start = i };
                    }

                    runPtr[r].Count++;
                    inst.QuantizedPosition = q.Encode(Items[i].Position);
                    instPtr[i] = inst;
                }

                Output.ResizeUninitialized(Lz4.MaxCompressedLength(Raw.Length));
                int length = Lz4.Compress((byte*)Raw.GetUnsafeReadOnlyPtr(), Raw.Length, (byte*)Output.GetUnsafePtr(), Output.Length);
                Output.ResizeUninitialized(math.max(0, length));
                Stats[0] = Raw.Length;
                Stats[1] = Output.Length;
            }
        }
    }
}
