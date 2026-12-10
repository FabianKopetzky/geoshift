using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Foliage;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// Test utility (T-23): fills a <see cref="FoliageGrid"/> with random instances, by default 1,000,000 over a
    /// 2 × 2 km area on rolling hills, in a Burst job. Deterministic for a seed; seeds are unique per instance.
    /// </summary>
    public static class FoliageTestData
    {
        /// <summary>Height of the synthetic hills at a position (0 to about 60 m).</summary>
        public static float Height(float2 xz) => 30f + 18f * math.sin(xz.x * 0.011f) + 12f * math.cos(xz.y * 0.017f);

        /// <summary>Generates <paramref name="count"/> instances spread over [min, max) with <paramref name="typeCount"/> type IDs.</summary>
        /// <returns>Seconds spent.</returns>
        public static double Generate(FoliageGrid grid, int count, float2 min, float2 max, int typeCount, uint seed = 1u, int variants = 4)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var positions = new NativeArray<float3>(count, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            var instances = new NativeArray<FoliageInstance>(count, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            var tiles = new NativeArray<int2>(count, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            try
            {
                new GenerateJob
                {
                    Min = min, Max = max, TypeCount = typeCount, Variants = variants, Seed = seed, TileSize = grid.TileSize,
                    Positions = positions, Instances = instances, Tiles = tiles,
                }.Schedule(count, 4096).Complete();

                // Group by tile, then quantise each group with its tile's quantiser and add in bulk.
                var groups = new Dictionary<int2, List<int>>();
                for (int i = 0; i < count; i++)
                {
                    if (!groups.TryGetValue(tiles[i], out List<int> list))
                    {
                        groups.Add(tiles[i], list = new List<int>(count / 64 + 16));
                    }

                    list.Add(i);
                }

                foreach (KeyValuePair<int2, List<int>> g in groups)
                {
                    FoliageTile tile = grid.GetOrCreateTile(g.Key, g.Value.Count);
                    if (tile.Count == 0)
                    {
                        tile.SetBaseHeight(-512f);
                    }

                    FoliageQuantizer q = tile.Quantizer;
                    var batch = new NativeArray<FoliageInstance>(g.Value.Count, Allocator.Persistent);
                    for (int k = 0; k < g.Value.Count; k++)
                    {
                        int i = g.Value[k];
                        FoliageInstance inst = instances[i];
                        inst.QuantizedPosition = q.Encode(positions[i]);
                        batch[k] = inst;
                    }

                    tile.AddQuantized(batch);
                    batch.Dispose();
                    grid.MarkDirty(g.Key);
                }
            }
            finally
            {
                positions.Dispose();
                instances.Dispose();
                tiles.Dispose();
            }

            return clock.Elapsed.TotalSeconds;
        }

        [BurstCompile]
        private struct GenerateJob : IJobParallelFor
        {
            public float2 Min, Max;
            public int TypeCount, Variants;
            public uint Seed;
            public float TileSize;
            [WriteOnly] public NativeArray<float3> Positions;
            [WriteOnly] public NativeArray<FoliageInstance> Instances;
            [WriteOnly] public NativeArray<int2> Tiles;

            public void Execute(int i)
            {
                var rng = new Rng((ulong)i, Seed);
                float2 xz = math.lerp(Min, Max, rng.NextFloat2());
                var p = new float3(xz.x, Height(xz), xz.y);
                float3 normal = math.normalize(new float3(rng.NextFloat(-0.3f, 0.3f), 1f, rng.NextFloat(-0.3f, 0.3f)));
                quaternion rot = quaternion.RotateY(rng.NextFloat(0f, 2f * math.PI));
                var inst = new FoliageInstance
                {
                    Rotation = FoliagePacking.PackRotation(rot),
                    Seed = Hash.Hash32((uint)i ^ Seed * 0x9E3779B9u), // a bijection of i: unique seeds
                    PackedNormal = FoliagePacking.PackNormal(normal),
                    TypeVariant = (ushort)((rng.NextInt(0, TypeCount) << FoliageInstance.VariantBits) | rng.NextInt(0, Variants)),
                    Flags = (byte)rng.NextInt(0, 8),
                };
                inst.SetScale(new float3(rng.NextFloat(0.7f, 1.3f)));
                Positions[i] = p;
                Instances[i] = inst;
                Tiles[i] = (int2)math.floor(xz / TileSize);
            }
        }
    }
}
