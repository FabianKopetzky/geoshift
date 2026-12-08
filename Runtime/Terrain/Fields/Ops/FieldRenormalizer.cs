using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>
    /// Keeps the stored distance band well behaved after an edit (ST-16): every voxel an op changed gets its distance
    /// rebuilt from the surface. Voxels next to a sign change take the exact distance to the plane through the edge
    /// crossings around them; the other changed voxels take the shortest path to those (two sweeps over the 26
    /// neighbours, enough for the ±2 voxel band). Unchanged voxels are the boundary condition and stay as they are, so
    /// the pass is local to the edit and never moves the surface: signs are preserved.
    /// </summary>
    public static class FieldRenormalizer
    {
        /// <summary>Voxels whose distance was rebuilt from edge crossings.</summary>
        internal const byte Interface = 2;

        /// <summary>
        /// Schedules the pass over a write region.
        /// </summary>
        /// <param name="source">The field before the edit (values outside the write region).</param>
        /// <param name="writeMin">First voxel of the write region.</param>
        /// <param name="writeSize">Write region size.</param>
        /// <param name="distances">New distances in voxels (write-region layout), updated in place.</param>
        /// <param name="scratch">Buffer of the same size.</param>
        /// <param name="state">Per voxel: 0 unchanged, 1 changed (updated to mark interface voxels).</param>
        /// <param name="dependency">Job to wait for.</param>
        public static JobHandle Schedule(FieldRegion source, int3 writeMin, int3 writeSize, NativeArray<float> distances,
            NativeArray<float> scratch, NativeArray<byte> state, JobHandle dependency)
        {
            int rows = writeSize.y * writeSize.z;
            JobHandle handle = new InterfaceJob
            {
                Source = source, WriteMin = writeMin, WriteSize = writeSize, Distances = distances, State = state, Output = scratch,
            }.Schedule(rows, 4, dependency);
            handle = new PropagateJob
            {
                Source = source, WriteMin = writeMin, WriteSize = writeSize, Input = scratch, State = state, Output = distances,
            }.Schedule(rows, 4, handle);
            handle = new PropagateJob
            {
                Source = source, WriteMin = writeMin, WriteSize = writeSize, Input = distances, State = state, Output = scratch,
            }.Schedule(rows, 4, handle);
            return new CopyJob { Input = scratch, Output = distances }.Schedule(distances.Length, 4096, handle);
        }

        private static float Neighbour(in NativeArray<float> values, in FieldRegion source, int3 writeMin, int3 writeSize, int3 voxel)
        {
            int3 l = voxel - writeMin;
            if (math.all(l >= 0 & l < writeSize))
            {
                return values[l.x + writeSize.x * (l.y + writeSize.y * l.z)];
            }

            return source.Distance(voxel);
        }

        [BurstCompile]
        private struct InterfaceJob : IJobParallelFor
        {
            public FieldRegion Source;
            public int3 WriteMin;
            public int3 WriteSize;
            [ReadOnly] public NativeArray<float> Distances;
            [NativeDisableParallelForRestriction] public NativeArray<byte> State;
            [NativeDisableParallelForRestriction] public NativeArray<float> Output;

            public void Execute(int row)
            {
                int y = row % WriteSize.y;
                int z = row / WriteSize.y;
                int start = row * WriteSize.x;
                for (int x = 0; x < WriteSize.x; x++)
                {
                    int i = start + x;
                    float d = Distances[i];
                    if (State[i] == FieldOpRunner.VoxelState.Unchanged)
                    {
                        Output[i] = d;
                        continue;
                    }

                    // Solid means a negative stored value, as in Voxel.IsSolid.
                    bool solid = Voxel.Quantize(d) < 0;
                    int3 v = WriteMin + new int3(x, y, z);
                    float inverseSq = 0f;
                    for (int axis = 0; axis < 3; axis++)
                    {
                        float best = float.PositiveInfinity;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            int3 offset = int3.zero;
                            offset[axis] = side;
                            float n = Neighbour(Distances, Source, WriteMin, WriteSize, v + offset);
                            if ((Voxel.Quantize(n) < 0) != solid)
                            {
                                float sum = math.abs(d) + math.abs(n);
                                best = math.min(best, sum > 1e-6f ? math.abs(d) / sum : 0f);
                            }
                        }

                        if (best < float.PositiveInfinity)
                        {
                            inverseSq += best > 1e-6f ? 1f / (best * best) : 1e12f;
                        }
                    }

                    if (inverseSq > 0f)
                    {
                        State[i] = Interface;
                        float phi = math.rsqrt(inverseSq);
                        Output[i] = solid ? -math.max(phi, 1f / FieldConstants.DistanceScale) : phi;
                    }
                    else
                    {
                        Output[i] = solid ? -FieldConstants.MaxDistance : FieldConstants.MaxDistance;
                    }
                }
            }
        }

        [BurstCompile]
        private struct PropagateJob : IJobParallelFor
        {
            public FieldRegion Source;
            public int3 WriteMin;
            public int3 WriteSize;
            [ReadOnly] public NativeArray<float> Input;
            [ReadOnly] public NativeArray<byte> State;
            [NativeDisableParallelForRestriction] public NativeArray<float> Output;

            public void Execute(int row)
            {
                int y = row % WriteSize.y;
                int z = row / WriteSize.y;
                int start = row * WriteSize.x;
                for (int x = 0; x < WriteSize.x; x++)
                {
                    int i = start + x;
                    float current = Input[i];
                    if (State[i] != FieldOpRunner.VoxelState.Changed)
                    {
                        Output[i] = current;
                        continue;
                    }

                    int3 v = WriteMin + new int3(x, y, z);
                    float best = math.abs(current);
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        for (int dy = -1; dy <= 1; dy++)
                        {
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int manhattan = math.abs(dx) + math.abs(dy) + math.abs(dz);
                                if (manhattan == 0)
                                {
                                    continue;
                                }

                                float step = manhattan == 1 ? 1f : manhattan == 2 ? 1.41421356f : 1.73205081f;
                                float n = math.abs(Neighbour(Input, Source, WriteMin, WriteSize, v + new int3(dx, dy, dz)));
                                best = math.min(best, n + step);
                            }
                        }
                    }

                    best = math.min(best, FieldConstants.MaxDistance);
                    Output[i] = current < 0f ? -best : best;
                }
            }
        }

        [BurstCompile]
        private struct CopyJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> Input;
            public NativeArray<float> Output;

            public void Execute(int index) => Output[index] = Input[index];
        }
    }
}
