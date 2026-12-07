using System;
using System.Diagnostics;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using LowPolyWorldbuilder.Core;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>Conservative classification of a brick by an <see cref="IFieldSource"/>.</summary>
    public enum BrickClass : byte
    {
        /// <summary>Every voxel is certainly air at maximum distance.</summary>
        Air = 0,

        /// <summary>Every voxel is certainly the same solid value.</summary>
        Solid = 1,

        /// <summary>The brick may contain surface; its voxels must be evaluated.</summary>
        Surface = 2,
    }

    /// <summary>
    /// A procedural description of terrain that can fill the field brick by brick (start states, benchmarks, tests).
    /// Implementations are blittable structs so the generator runs them in Burst jobs. Register every implementation
    /// with <c>[assembly: RegisterGenericJobType(typeof(FieldGenerator.ClassifyJob&lt;T&gt;))]</c> and
    /// <c>FieldGenerator.FillJob&lt;T&gt;</c>.
    /// </summary>
    public unsafe interface IFieldSource
    {
        /// <summary>
        /// Classifies the brick whose first voxel is <paramref name="voxelMin"/>. Must be conservative: answer
        /// <see cref="BrickClass.Surface"/> when unsure.
        /// </summary>
        /// <param name="voxelMin">First voxel of the brick.</param>
        /// <param name="size">Brick edge length in voxels.</param>
        /// <param name="voxelSize">Voxel edge length in metres.</param>
        /// <param name="solidValue">Value of every voxel when the answer is <see cref="BrickClass.Solid"/>.</param>
        BrickClass Classify(int3 voxelMin, int size, float voxelSize, out Voxel solidValue);

        /// <summary>Writes size³ voxels of the brick (x fastest, then y, then z) to <paramref name="output"/>.</summary>
        void Fill(int3 voxelMin, int size, float voxelSize, Voxel* output);
    }

    /// <summary>Statistics of one <see cref="FieldGenerator.Generate{T}"/> run.</summary>
    public struct FieldGenerationStats
    {
        /// <summary>Bricks examined.</summary>
        public long BricksVisited;

        /// <summary>Bricks stored as uniform solid.</summary>
        public int SolidBricks;

        /// <summary>Bricks stored dense.</summary>
        public int DenseBricks;

        /// <summary>Surface candidates whose content turned out uniform.</summary>
        public int CollapsedBricks;

        /// <summary>Wall-clock time in milliseconds.</summary>
        public double Milliseconds;
    }

    /// <summary>
    /// Fills a <see cref="TerrainField"/> region from an <see cref="IFieldSource"/> with Burst jobs: a parallel
    /// classification pass, then parallel evaluation of surface bricks in memory-bounded batches.
    /// </summary>
    public static unsafe class FieldGenerator
    {
        /// <summary>Upper bound of staging memory per batch.</summary>
        public const long StagingBytes = 64L * 1024 * 1024;

        /// <summary>Generates all bricks of <paramref name="brickRegion"/> into the field, replacing what was there.</summary>
        /// <param name="field">Target field.</param>
        /// <param name="source">Terrain description.</param>
        /// <param name="brickRegion">Inclusive range of brick coordinates to generate.</param>
        /// <returns>Counts and timing.</returns>
        public static FieldGenerationStats Generate<T>(TerrainField field, T source, IntAabb brickRegion) where T : unmanaged, IFieldSource
        {
            if (!brickRegion.IsValid)
            {
                return default;
            }

            var stopwatch = Stopwatch.StartNew();
            long volume = brickRegion.Volume;
            if (volume > int.MaxValue / 2)
            {
                throw new ArgumentException("Brick region too large; split it.", nameof(brickRegion));
            }

            int count = (int)volume;
            int size = field.BrickSize;
            var stats = new FieldGenerationStats { BricksVisited = count };

            var classes = new NativeArray<BrickClass>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var solids = new NativeArray<Voxel>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var surface = new NativeList<int3>(1024, Allocator.TempJob);
            try
            {
                new ClassifyJob<T>
                {
                    Source = source,
                    Region = brickRegion,
                    BrickSize = size,
                    VoxelSize = field.VoxelSize,
                    Classes = classes,
                    Solids = solids,
                }.Schedule(count, 64).Complete();

                int3 dims = brickRegion.Size;
                for (int i = 0; i < count; i++)
                {
                    int3 brick = brickRegion.Min + new int3(i % dims.x, (i / dims.x) % dims.y, i / (dims.x * dims.y));
                    switch (classes[i])
                    {
                        case BrickClass.Air:
                            field.SetBrickUniform(brick, FieldConstants.Air); // removes the brick unless it lies below the ground level
                            break;
                        case BrickClass.Solid:
                            field.SetBrickUniform(brick, solids[i]);
                            stats.SolidBricks++;
                            break;
                        default:
                            surface.Add(brick);
                            break;
                    }
                }

                FillSurfaceBricks(field, source, surface, ref stats);
            }
            finally
            {
                classes.Dispose();
                solids.Dispose();
                surface.Dispose();
            }

            field.CommitEdits();
            stats.Milliseconds = stopwatch.Elapsed.TotalMilliseconds;
            return stats;
        }

        private static void FillSurfaceBricks<T>(TerrainField field, T source, NativeList<int3> surface, ref FieldGenerationStats stats)
            where T : unmanaged, IFieldSource
        {
            int volume = field.BrickVolume;
            int batch = (int)math.max(1, math.min(surface.Length, StagingBytes / field.DecodedBrickBytes));
            var staging = new NativeArray<Voxel>(batch * volume, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var uniform = new NativeArray<int>(batch, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            try
            {
                for (int start = 0; start < surface.Length; start += batch)
                {
                    int n = math.min(batch, surface.Length - start);
                    new FillJob<T>
                    {
                        Source = source,
                        Bricks = surface.AsArray().GetSubArray(start, n),
                        BrickSize = field.BrickSize,
                        VoxelSize = field.VoxelSize,
                        Staging = staging,
                        Uniform = uniform,
                    }.Schedule(n, 1).Complete();

                    var basePtr = (Voxel*)staging.GetUnsafePtr();
                    for (int i = 0; i < n; i++)
                    {
                        int3 brick = surface[start + i];
                        Voxel* data = basePtr + (long)i * volume;
                        if (uniform[i] != 0)
                        {
                            field.SetBrickUniform(brick, data[0]);
                            stats.CollapsedBricks++;
                        }
                        else
                        {
                            field.WriteBrick(brick, data);
                            stats.DenseBricks++;
                        }
                    }
                }
            }
            finally
            {
                staging.Dispose();
                uniform.Dispose();
            }
        }

        /// <summary>Classification pass. Public only so sources can register it with <c>RegisterGenericJobType</c>.</summary>
        [BurstCompile]
        public struct ClassifyJob<T> : IJobParallelFor where T : unmanaged, IFieldSource
        {
            /// <summary>The source.</summary>
            public T Source;

            /// <summary>Region being generated.</summary>
            public IntAabb Region;

            /// <summary>Brick edge length in voxels.</summary>
            public int BrickSize;

            /// <summary>Voxel edge length in metres.</summary>
            public float VoxelSize;

            /// <summary>Output classes.</summary>
            [WriteOnly] public NativeArray<BrickClass> Classes;

            /// <summary>Output solid values.</summary>
            [WriteOnly] public NativeArray<Voxel> Solids;

            /// <inheritdoc/>
            public void Execute(int index)
            {
                int3 dims = Region.Size;
                int3 brick = Region.Min + new int3(index % dims.x, (index / dims.x) % dims.y, index / (dims.x * dims.y));
                Classes[index] = Source.Classify(brick * BrickSize, BrickSize, VoxelSize, out Voxel solid);
                Solids[index] = solid;
            }
        }

        /// <summary>Fill pass. Public only so sources can register it with <c>RegisterGenericJobType</c>.</summary>
        [BurstCompile]
        public struct FillJob<T> : IJobParallelFor where T : unmanaged, IFieldSource
        {
            /// <summary>The source.</summary>
            public T Source;

            /// <summary>Bricks of this batch.</summary>
            [ReadOnly] public NativeArray<int3> Bricks;

            /// <summary>Brick edge length in voxels.</summary>
            public int BrickSize;

            /// <summary>Voxel edge length in metres.</summary>
            public float VoxelSize;

            /// <summary>Output voxels, one brick after another.</summary>
            [NativeDisableParallelForRestriction] public NativeArray<Voxel> Staging;

            /// <summary>Output: 1 if the brick turned out uniform.</summary>
            [WriteOnly] public NativeArray<int> Uniform;

            /// <inheritdoc/>
            public void Execute(int index)
            {
                int volume = BrickSize * BrickSize * BrickSize;
                Voxel* output = (Voxel*)Staging.GetUnsafePtr() + (long)index * volume;
                Source.Fill(Bricks[index] * BrickSize, BrickSize, VoxelSize, output);
                Uniform[index] = FieldBurst.IsUniform(output, volume);
            }
        }
    }
}
