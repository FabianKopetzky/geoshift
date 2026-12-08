using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>
    /// Keeps edited terrain meshable as a closed 2-manifold (T-10, DECISIONS T10-4). Surface Nets joins the vertices of two
    /// neighbouring cells with four quads when their shared 2 × 2 voxel face has a checkerboard sign pattern (two solid
    /// voxels touching only diagonally: a feature thinner than a voxel), which makes a non-manifold edge. After an op, the
    /// guard finds every such face that touches a changed voxel and makes the face's air corner nearest the surface solid
    /// (a sub-voxel change; the corner must lie in the write region and inside the extent). Only when neither air corner
    /// may change does a changed solid corner become air. A parallel job first marks the changed voxels next to a sign
    /// change (only those can be corners of a checkerboard); later passes revisit only flipped voxels, because every
    /// checkerboard a flip creates contains the flipped voxel. Because it only fills in practice, it ends after a few
    /// passes.
    /// </summary>
    public static class TopologyGuard
    {
        /// <summary>Distance given to a flipped voxel, in voxels (the re-normaliser rebuilds it afterwards).</summary>
        public const float FlipDistance = 0.02f;

        /// <summary>Largest number of passes.</summary>
        public const int MaxPasses = 32;

        /// <summary>Schedules the guard over a write region (one job).</summary>
        /// <param name="source">The field before the edit (values outside the write region).</param>
        /// <param name="writeMin">First voxel of the write region.</param>
        /// <param name="writeSize">Write region size.</param>
        /// <param name="brickShift">log2 of the brick size.</param>
        /// <param name="brickMin">First brick of the write region.</param>
        /// <param name="brickCountX">Bricks along X in the write region.</param>
        /// <param name="columns">1 for brick columns inside the extent.</param>
        /// <param name="distances">New distances in voxels, updated in place.</param>
        /// <param name="materials">New material bits, updated for voxels filled.</param>
        /// <param name="state">Per voxel: 0 unchanged, 1 changed; voxels the guard flips become changed.</param>
        /// <param name="candidates">Scratch buffer, one byte per write-region voxel.</param>
        /// <param name="flips">One element: number of flips made.</param>
        /// <param name="dependency">Job to wait for.</param>
        public static JobHandle Schedule(FieldRegion source, int3 writeMin, int3 writeSize, int brickShift, int3 brickMin, int brickCountX,
            NativeArray<byte> columns, NativeArray<float> distances, NativeArray<uint> materials, NativeArray<byte> state, NativeArray<byte> candidates,
            NativeArray<int> flips, JobHandle dependency)
        {
            dependency = new CandidateJob
            {
                Source = source,
                WriteMin = writeMin,
                WriteSize = writeSize,
                Distances = distances,
                State = state,
                Candidates = candidates,
            }.Schedule(writeSize.y * writeSize.z, 4, dependency);
            return new GuardJob
            {
                Source = source,
                WriteMin = writeMin,
                WriteSize = writeSize,
                BrickShift = brickShift,
                BrickMin = brickMin,
                BrickCountX = brickCountX,
                Columns = columns,
                Distances = distances,
                Materials = materials,
                State = state,
                Candidates = candidates,
                Flips = flips,
            }.Schedule(dependency);
        }

        private static bool SolidAt(in NativeArray<float> distances, in FieldRegion source, int3 writeMin, int3 writeSize, int3 voxel)
        {
            int3 l = voxel - writeMin;
            float d = math.all(l >= 0 & l < writeSize) ? distances[l.x + writeSize.x * (l.y + writeSize.y * l.z)] : source.Distance(voxel);
            return Voxel.Quantize(d) < 0;
        }

        /// <summary>Marks changed voxels with a face neighbour of the other sign.</summary>
        [BurstCompile]
        private struct CandidateJob : IJobParallelFor
        {
            public FieldRegion Source;
            public int3 WriteMin;
            public int3 WriteSize;
            [ReadOnly] public NativeArray<float> Distances;
            [ReadOnly] public NativeArray<byte> State;
            [NativeDisableParallelForRestriction] public NativeArray<byte> Candidates;

            public void Execute(int row)
            {
                int y = row % WriteSize.y;
                int z = row / WriteSize.y;
                int start = row * WriteSize.x;
                for (int x = 0; x < WriteSize.x; x++)
                {
                    int i = start + x;
                    if (State[i] != FieldOpRunner.VoxelState.Changed)
                    {
                        Candidates[i] = 0;
                        continue;
                    }

                    var v = WriteMin + new int3(x, y, z);
                    bool solid = Voxel.Quantize(Distances[i]) < 0;
                    bool boundary = SolidAt(Distances, Source, WriteMin, WriteSize, v + new int3(1, 0, 0)) != solid ||
                                    SolidAt(Distances, Source, WriteMin, WriteSize, v - new int3(1, 0, 0)) != solid ||
                                    SolidAt(Distances, Source, WriteMin, WriteSize, v + new int3(0, 1, 0)) != solid ||
                                    SolidAt(Distances, Source, WriteMin, WriteSize, v - new int3(0, 1, 0)) != solid ||
                                    SolidAt(Distances, Source, WriteMin, WriteSize, v + new int3(0, 0, 1)) != solid ||
                                    SolidAt(Distances, Source, WriteMin, WriteSize, v - new int3(0, 0, 1)) != solid;
                    Candidates[i] = (byte)(boundary ? 1 : 0);
                }
            }
        }

        [BurstCompile]
        private struct GuardJob : IJob
        {
            public FieldRegion Source;
            public int3 WriteMin;
            public int3 WriteSize;
            public int BrickShift;
            public int3 BrickMin;
            public int BrickCountX;
            [ReadOnly] public NativeArray<byte> Columns;
            public NativeArray<float> Distances;
            public NativeArray<uint> Materials;
            public NativeArray<byte> State;
            public NativeArray<byte> Candidates;
            public NativeArray<int> Flips;

            public void Execute()
            {
                int total = 0;
                int volume = WriteSize.x * WriteSize.y * WriteSize.z;
                for (int pass = 0; pass < MaxPasses; pass++)
                {
                    int flips = 0;
                    for (int i = 0; i < volume; i++)
                    {
                        if (Candidates[i] == 0)
                        {
                            continue;
                        }

                        Candidates[i] = 0;
                        var v = new int3(i % WriteSize.x, (i / WriteSize.x) % WriteSize.y, i / (WriteSize.x * WriteSize.y)) + WriteMin;
                        flips += CheckPlane(v, new int3(1, 0, 0), new int3(0, 1, 0));
                        flips += CheckPlane(v, new int3(1, 0, 0), new int3(0, 0, 1));
                        flips += CheckPlane(v, new int3(0, 1, 0), new int3(0, 0, 1));
                    }

                    total += flips;
                    if (flips == 0)
                    {
                        break;
                    }
                }

                Flips[0] = total;
            }

            private int CheckPlane(int3 v, int3 e1, int3 e2)
            {
                int flips = 0;
                for (int s = 0; s < 4; s++)
                {
                    int3 a = (s & 1) == 0 ? e1 : -e1;
                    int3 b = (s & 2) == 0 ? e2 : -e2;
                    bool s0 = Solid(v);
                    bool s1 = Solid(v + a);
                    bool s2 = Solid(v + b);
                    bool s3 = Solid(v + a + b);
                    if (s0 != s3 || s1 != s2 || s0 == s1)
                    {
                        continue;
                    }

                    // Checkerboard face: fill the editable air corner nearest the surface.
                    int3 air0 = s0 ? v + a : v;
                    int3 air1 = s0 ? v + b : v + a + b;
                    int3 solid0 = s0 ? v : v + a;
                    int3 solid1 = s0 ? v + a + b : v + b;
                    int best = -1;
                    float bestAbs = float.MaxValue;
                    Consider(air0, false, ref best, ref bestAbs);
                    Consider(air1, false, ref best, ref bestAbs);
                    if (best >= 0)
                    {
                        Materials[best] = MaterialOf(solid0);
                        Distances[best] = -FlipDistance;
                    }
                    else
                    {
                        // Both air corners lie outside the editable region: carve a changed solid corner instead.
                        Consider(solid0, true, ref best, ref bestAbs);
                        Consider(solid1, true, ref best, ref bestAbs);
                        if (best < 0)
                        {
                            continue;
                        }

                        Distances[best] = FlipDistance;
                    }

                    State[best] = FieldOpRunner.VoxelState.Changed;
                    Candidates[best] = 1;
                    flips++;
                }

                return flips;
            }

            private void Consider(int3 voxel, bool changedOnly, ref int best, ref float bestAbs)
            {
                int i = EditableIndex(voxel);
                if (i < 0 || (changedOnly && State[i] != FieldOpRunner.VoxelState.Changed))
                {
                    return;
                }

                float d = math.abs(Distances[i]);
                if (d < bestAbs)
                {
                    bestAbs = d;
                    best = i;
                }
            }

            private bool Solid(int3 voxel) => SolidAt(Distances, Source, WriteMin, WriteSize, voxel);

            private uint MaterialOf(int3 voxel)
            {
                int i = TryIndex(voxel);
                return i >= 0 ? Materials[i] : Source.Get(voxel).MaterialBits;
            }

            private int TryIndex(int3 voxel)
            {
                int3 l = voxel - WriteMin;
                return math.all(l >= 0 & l < WriteSize) ? l.x + WriteSize.x * (l.y + WriteSize.y * l.z) : -1;
            }

            /// <summary>Index of a voxel the guard may change (in the write region and inside the extent), else -1.</summary>
            private int EditableIndex(int3 voxel)
            {
                int i = TryIndex(voxel);
                if (i < 0)
                {
                    return -1;
                }

                int3 brick = (voxel >> BrickShift) - BrickMin;
                return Columns[brick.z * BrickCountX + brick.x] != 0 ? i : -1;
            }
        }
    }
}
