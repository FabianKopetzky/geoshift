using System;
using System.Collections.Generic;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>What a <see cref="FieldResampler"/> run did.</summary>
    public struct ResampleStats
    {
        /// <summary>Bricks of the source field.</summary>
        public int SourceBricks;

        /// <summary>Bricks computed for the new field.</summary>
        public int NewBricks;

        /// <summary>Wall time in milliseconds.</summary>
        public double Milliseconds;

        /// <summary>
        /// True if the new voxel size does not divide the ground level of the source into whole bricks, so the implicit
        /// ground moved by up to half a new brick.
        /// </summary>
        public bool GroundShifted;
    }

    /// <summary>
    /// Changes the resolution of a field (T-39, TC-03): every voxel of the new field is read from the old one with trilinear
    /// interpolation of the distance (in metres, so the surface stays where it was) and the nearest voxel's material. Going
    /// coarser loses detail (lossy, documented); going finer cannot add detail the old field did not have. The old field is
    /// not changed; the caller swaps the stores.
    /// </summary>
    public static class FieldResampler
    {
        /// <summary>Bricks computed per batch.</summary>
        public const int BatchBricks = 8192;

        /// <summary>Estimated number of bricks of the resampled field (surface bricks scale with the square of the ratio).</summary>
        public static long EstimateBricks(TerrainField source, float newVoxelSize)
        {
            double ratio = source.VoxelSize / newVoxelSize;
            return (long)Math.Ceiling(source.BrickCount * Math.Max(ratio * ratio, 0.05));
        }

        /// <summary>Estimated bytes of the resampled field's voxel data.</summary>
        public static long EstimateBytes(TerrainField source, float newVoxelSize)
        {
            long bricks = Math.Max(source.DenseBrickCount, 1);
            double perBrick = source.DenseDataBytes / (double)bricks;
            double ratio = source.VoxelSize / newVoxelSize;
            return (long)(source.DenseBrickCount * ratio * ratio * perBrick);
        }

        /// <summary>
        /// Resamples the whole field, or only the bricks inside <paramref name="region"/> (a world box; the preview of a
        /// small area), into a new field with the given voxel size.
        /// </summary>
        /// <param name="source">The field to read.</param>
        /// <param name="newVoxelSize">New voxel edge length in metres.</param>
        /// <param name="scope">Owner of the new field's memory.</param>
        /// <param name="stats">What was done.</param>
        /// <param name="region">Limit in world space, or null for everything.</param>
        public static unsafe TerrainField Resample(TerrainField source, float newVoxelSize, NativeScope scope, out ResampleStats stats, Aabb? region = null)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (!(newVoxelSize > 0f) || !float.IsFinite(newVoxelSize))
            {
                throw new ArgumentOutOfRangeException(nameof(newVoxelSize));
            }

            var sw = Stopwatch.StartNew();
            int shift = source.BrickShift;
            float oldBrickWorld = source.BrickSize * source.VoxelSize;
            float newBrickWorld = (1 << shift) * newVoxelSize;
            int groundBrickY = FieldConstants.NoGround;
            bool groundShifted = false;
            if (source.GroundBrickY != FieldConstants.NoGround)
            {
                double groundMetres = source.GroundBrickY * (double)oldBrickWorld;
                double exact = groundMetres / newBrickWorld;
                groundBrickY = (int)Math.Round(exact);
                groundShifted = Math.Abs(exact - groundBrickY) > 1e-4;
            }

            TerrainField result = new TerrainField(scope, newVoxelSize, shift, 1024, groundBrickY, source.GroundValue.MatA);
            stats = new ResampleStats { GroundShifted = groundShifted };

            // New bricks near any stored brick of the source (one old voxel of margin for the interpolation).
            var needed = new HashSet<int3>();
            using (var coords = new NativeList<int3>(Allocator.Temp))
            {
                source.GetBrickCoords(coords);
                stats.SourceBricks = coords.Length;
                float margin = source.VoxelSize;
                for (int i = 0; i < coords.Length; i++)
                {
                    float3 lo = (float3)coords[i] * oldBrickWorld - margin;
                    float3 hi = (float3)(coords[i] + 1) * oldBrickWorld + margin;
                    if (region.HasValue && !new Aabb(lo, hi).Intersects(region.Value))
                    {
                        continue;
                    }

                    int3 b0 = (int3)math.floor(lo / newBrickWorld);
                    int3 b1 = (int3)math.floor(hi / newBrickWorld);
                    for (int z = b0.z; z <= b1.z; z++)
                    {
                        for (int y = b0.y; y <= b1.y; y++)
                        {
                            for (int x = b0.x; x <= b1.x; x++)
                            {
                                needed.Add(new int3(x, y, z));
                            }
                        }
                    }
                }
            }

            var list = new List<int3>(needed);
            list.Sort((a, b) => a.z != b.z ? a.z.CompareTo(b.z) : a.y != b.y ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));
            int volume = result.BrickVolume;
            for (int start = 0; start < list.Count; start += BatchBricks)
            {
                int count = Math.Min(BatchBricks, list.Count - start);
                var bricks = scope.AllocateArray<int3>(count, Allocator.TempJob, "Resample.Bricks", NativeArrayOptions.UninitializedMemory);
                var output = scope.AllocateArray<Voxel>(count * volume, Allocator.TempJob, "Resample.Output", NativeArrayOptions.UninitializedMemory);
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        bricks[i] = list[start + i];
                    }

                    new ResampleJob
                    {
                        Snapshot = source.Snapshot,
                        Bricks = bricks,
                        NewVoxelSize = newVoxelSize,
                        BrickShift = shift,
                        Output = output,
                    }.Schedule(count, 4).Complete();

                    var basePtr = (Voxel*)output.GetUnsafeReadOnlyPtr();
                    for (int i = 0; i < count; i++)
                    {
                        result.WriteBrick(bricks[i], basePtr + (long)i * volume);
                    }
                }
                finally
                {
                    scope.Free(ref bricks);
                    scope.Free(ref output);
                }
            }

            result.CommitEdits();
            stats.NewBricks = result.BrickCount;
            stats.Milliseconds = sw.Elapsed.TotalMilliseconds;
            return result;
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct ResampleJob : IJobParallelFor
        {
            public FieldSnapshot Snapshot;
            [ReadOnly] public NativeArray<int3> Bricks;
            public float NewVoxelSize;
            public int BrickShift;
            [NativeDisableParallelForRestriction] public NativeArray<Voxel> Output;

            public void Execute(int index)
            {
                var sampler = new FieldSampler(Snapshot);
                float oldSize = Snapshot.VoxelSize;
                int size = 1 << BrickShift;
                int volume = size * size * size;
                int3 origin = Bricks[index] << BrickShift;
                int i = index * volume;
                for (int z = 0; z < size; z++)
                {
                    for (int y = 0; y < size; y++)
                    {
                        for (int x = 0; x < size; x++, i++)
                        {
                            float3 p = (float3)(origin + new int3(x, y, z)) * NewVoxelSize / oldSize;
                            float3 cell = math.floor(p);
                            float3 f = p - cell;
                            var c = (int3)cell;
                            float x00 = math.lerp(sampler.GetVoxel(c).DistanceVoxels, sampler.GetVoxel(c + new int3(1, 0, 0)).DistanceVoxels, f.x);
                            float x10 = math.lerp(sampler.GetVoxel(c + new int3(0, 1, 0)).DistanceVoxels, sampler.GetVoxel(c + new int3(1, 1, 0)).DistanceVoxels, f.x);
                            float x01 = math.lerp(sampler.GetVoxel(c + new int3(0, 0, 1)).DistanceVoxels, sampler.GetVoxel(c + new int3(1, 0, 1)).DistanceVoxels, f.x);
                            float x11 = math.lerp(sampler.GetVoxel(c + new int3(0, 1, 1)).DistanceVoxels, sampler.GetVoxel(c + new int3(1, 1, 1)).DistanceVoxels, f.x);
                            float d = math.lerp(math.lerp(x00, x10, f.y), math.lerp(x01, x11, f.y), f.z) * oldSize / NewVoxelSize;
                            d = math.clamp(d, -FieldConstants.MaxDistance, FieldConstants.MaxDistance);
                            Voxel nearest = sampler.GetVoxel((int3)math.round(p));
                            short q = Voxel.Quantize(d);
                            Output[i] = q == FieldConstants.MaxQuantizedDistance ? FieldConstants.Air : Voxel.FromBits(q, nearest.MaterialBits);
                        }
                    }
                }
            }
        }
    }
}
