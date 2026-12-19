using System;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.PrepareJob<LowPolyWorldbuilder.Terrain.Fields.Ops.BrushOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.FieldOpJob<LowPolyWorldbuilder.Terrain.Fields.Ops.BrushOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.PrepareJob<LowPolyWorldbuilder.Terrain.Fields.Ops.PlaneOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.FieldOpJob<LowPolyWorldbuilder.Terrain.Fields.Ops.PlaneOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.PrepareJob<LowPolyWorldbuilder.Terrain.Fields.Ops.HeightOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.FieldOpJob<LowPolyWorldbuilder.Terrain.Fields.Ops.HeightOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.PrepareJob<LowPolyWorldbuilder.Terrain.Fields.Ops.SweptOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.FieldOpJob<LowPolyWorldbuilder.Terrain.Fields.Ops.SweptOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.PrepareJob<LowPolyWorldbuilder.Terrain.Fields.Ops.CapsuleSweepOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.FieldOpJob<LowPolyWorldbuilder.Terrain.Fields.Ops.CapsuleSweepOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.PrepareJob<LowPolyWorldbuilder.Terrain.Fields.Ops.EllipsoidOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.FieldOpJob<LowPolyWorldbuilder.Terrain.Fields.Ops.EllipsoidOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.PrepareJob<LowPolyWorldbuilder.Terrain.Fields.Ops.CliffOp>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(LowPolyWorldbuilder.Terrain.Fields.Ops.FieldOpRunner.FieldOpJob<LowPolyWorldbuilder.Terrain.Fields.Ops.CliffOp>))]

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>Options of one <see cref="FieldOpRunner.Apply{TOp}"/> call.</summary>
    public struct FieldOpSettings
    {
        /// <summary>
        /// Material for voxels that become solid: -1 (default) inherits the material of the nearest existing solid voxel
        /// (ST-17), 0 to 255 forces that palette material (the active material override, wired up in T-14).
        /// </summary>
        public int MaterialOverride;

        /// <summary>
        /// Material for newly solid voxels that have no solid voxel within two voxels to inherit from (T-10: long
        /// extrusions, high fills). 0 to 255; the default 0 is <see cref="FieldConstants.DefaultMaterial"/>.
        /// </summary>
        public int FallbackMaterial;

        /// <summary>Skip the re-normalisation pass (tests and throw-away preview copies; a kept field may drift out of shape without it).</summary>
        public bool SkipRenormalize;

        /// <summary>Defaults: inherit materials, re-normalise.</summary>
        public static FieldOpSettings Default => new FieldOpSettings { MaterialOverride = -1 };

        /// <summary>
        /// Defaults with <see cref="FallbackMaterial"/> set to the material of the solid voxel nearest to
        /// <paramref name="position"/> (within two voxels), so terrain added far from other solid voxels continues the
        /// surface it was pulled from.
        /// </summary>
        public static FieldOpSettings AtSurface(TerrainField field, float3 position)
        {
            FieldOpSettings settings = Default;
            var centre = (int3)math.round(position / field.VoxelSize);
            int best = int.MaxValue;
            for (int z = -2; z <= 2; z++)
            {
                for (int y = -2; y <= 2; y++)
                {
                    for (int x = -2; x <= 2; x++)
                    {
                        int lengthSq = x * x + y * y + z * z;
                        if (lengthSq >= best)
                        {
                            continue;
                        }

                        Voxel v = field.GetVoxel(centre + new int3(x, y, z));
                        if (v.IsSolid)
                        {
                            best = lengthSq;
                            settings.FallbackMaterial = v.MatA;
                        }
                    }
                }
            }

            return settings;
        }
    }

    /// <summary>What one op application did.</summary>
    public struct FieldOpResult
    {
        /// <summary>Bricks visited (inside the op bounds and the extent).</summary>
        public int BricksVisited;

        /// <summary>Bricks whose content changed and were written.</summary>
        public int BricksWritten;

        /// <summary>Voxels whose value changed.</summary>
        public int VoxelsChanged;

        /// <summary>Voxels for which the op returned NaN or infinity (kept unchanged). Always 0 for a correct op.</summary>
        public int NonFiniteCount;

        /// <summary>Voxel signs flipped by <see cref="TopologyGuard"/> to keep the mesh manifold.</summary>
        public int TopologyFlips;

        /// <summary>Wall time of the whole application in milliseconds.</summary>
        public double Milliseconds;
    }

    /// <summary>
    /// Applies <see cref="IFieldOp"/>s to a <see cref="TerrainField"/> (T-09) with Burst jobs: copies the affected region
    /// plus a margin, prepares the op, evaluates it for every voxel of the affected bricks, gives newly solid voxels the
    /// material of the nearest solid voxel (ST-17), removes sub-voxel checkerboard faces (<see cref="TopologyGuard"/>),
    /// re-normalises the changed band (<see cref="FieldRenormalizer"/>, ST-16), and writes back only bricks that changed. Bricks are allocated on demand and collapsed afterwards; the
    /// dirty tracker then drives remeshing and saving. Columns outside the tile extent are never changed (P-6).
    /// </summary>
    public sealed class FieldOpRunner : IDisposable
    {
        /// <summary>Largest number of bricks one application may touch (about 160 m cubed at 1 m voxels).</summary>
        public const int MaxBricks = 20 * 20 * 20;

        private readonly NativeScope _scope;
        private bool _disposed;

        /// <summary>Creates a runner.</summary>
        /// <param name="scope">Owner of the temporary buffers.</param>
        public FieldOpRunner(NativeScope scope)
        {
            _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        }

        /// <summary>Applies an op to the whole field.</summary>
        public FieldOpResult Apply<TOp>(TerrainField field, TOp op, IFieldEditRecorder recorder = null) where TOp : unmanaged, IFieldOp
        {
            return Apply(field, op, default, FieldOpSettings.Default, recorder);
        }

        /// <summary>
        /// Applies an op to the field, limited to <paramref name="extent"/> (a default extent means no limit), and commits
        /// the edit (<see cref="TerrainField.CommitEdits"/>).
        /// </summary>
        /// <param name="field">Field to edit.</param>
        /// <param name="op">The op.</param>
        /// <param name="extent">World extent; bricks in columns outside it stay untouched.</param>
        /// <param name="settings">Material and re-normalisation options.</param>
        /// <param name="recorder">Told about every brick before it is overwritten (undo), or null.</param>
        public unsafe FieldOpResult Apply<TOp>(TerrainField field, TOp op, in TileExtent extent, FieldOpSettings settings,
            IFieldEditRecorder recorder = null) where TOp : unmanaged, IFieldOp
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(FieldOpRunner));
            }

            var sw = Stopwatch.StartNew();
            var result = new FieldOpResult();
            Aabb bounds = op.Bounds;
            if (!bounds.IsValid || !math.all(math.isfinite(bounds.Min) & math.isfinite(bounds.Max)))
            {
                return result;
            }

            int shift = field.BrickShift;
            int brickSize = field.BrickSize;
            field.EnsureResidentWorld(bounds.Min, bounds.Max, (math.max(op.ReadMargin, 2) + 1 + brickSize) * field.VoxelSize);
            var voxelMin = (int3)math.floor(bounds.Min / field.VoxelSize);
            var voxelMax = (int3)math.ceil(bounds.Max / field.VoxelSize);
            int3 brickMin = voxelMin >> shift;
            int3 brickMax = voxelMax >> shift;
            int3 brickCount = brickMax - brickMin + 1;
            int bricks = brickCount.x * brickCount.y * brickCount.z;
            if (bricks > MaxBricks)
            {
                throw new ArgumentException($"Op touches {bricks} bricks, more than {MaxBricks}; split it.", nameof(op));
            }

            // Bricks in columns outside the extent are left alone.
            var columns = _scope.AllocateArray<byte>(brickCount.x * brickCount.z, Allocator.TempJob, "FieldOp.Columns");
            int insideColumns = 0;
            for (int z = 0; z < brickCount.z; z++)
            {
                for (int x = 0; x < brickCount.x; x++)
                {
                    bool inside = !extent.IsCreated || extent.ContainsBrick(new int3(brickMin.x + x, 0, brickMin.z + z));
                    columns[z * brickCount.x + x] = (byte)(inside ? 1 : 0);
                    insideColumns += inside ? 1 : 0;
                }
            }

            if (insideColumns == 0)
            {
                _scope.Free(ref columns);
                return result;
            }

            int3 writeMin = brickMin * brickSize;
            int3 writeSize = brickCount * brickSize;
            int margin = math.max(op.ReadMargin, 2) + 1;
            int3 readMin = writeMin - margin;
            int3 readSize = writeSize + 2 * margin;
            int writeVolume = writeSize.x * writeSize.y * writeSize.z;
            int brickVolume = field.BrickVolume;

            var source = _scope.AllocateArray<Voxel>(readSize.x * readSize.y * readSize.z, Allocator.TempJob, "FieldOp.Source", NativeArrayOptions.UninitializedMemory);
            var ops = _scope.AllocateArray<TOp>(1, Allocator.TempJob, "FieldOp.Op");
            var distances = _scope.AllocateArray<float>(writeVolume, Allocator.TempJob, "FieldOp.Distances", NativeArrayOptions.UninitializedMemory);
            var scratch = _scope.AllocateArray<float>(writeVolume, Allocator.TempJob, "FieldOp.Scratch", NativeArrayOptions.UninitializedMemory);
            var materials = _scope.AllocateArray<uint>(writeVolume, Allocator.TempJob, "FieldOp.Materials", NativeArrayOptions.UninitializedMemory);
            var state = _scope.AllocateArray<byte>(writeVolume, Allocator.TempJob, "FieldOp.State", NativeArrayOptions.UninitializedMemory);
            int rows = writeSize.y * writeSize.z;
            var rowStats = _scope.AllocateArray<int2>(rows, Allocator.TempJob, "FieldOp.RowStats");
            var packed = _scope.AllocateArray<Voxel>(bricks * brickVolume, Allocator.TempJob, "FieldOp.Packed", NativeArrayOptions.UninitializedMemory);
            var brickChanged = _scope.AllocateArray<byte>(bricks, Allocator.TempJob, "FieldOp.BrickChanged");
            var flips = _scope.AllocateArray<int>(1, Allocator.TempJob, "FieldOp.Flips");
            var candidates = _scope.AllocateArray<byte>(writeVolume, Allocator.TempJob, "FieldOp.Candidates", NativeArrayOptions.UninitializedMemory);
            int protectionCount = 0;
            NativeArray<ProtectionVolume> protection = field.Protection != null
                ? field.Protection.CopyForJob(_scope, new Aabb((float3)readMin * field.VoxelSize, (float3)(readMin + readSize) * field.VoxelSize), out protectionCount)
                : _scope.AllocateArray<ProtectionVolume>(1, Allocator.TempJob, "Protection.Volumes");
            try
            {
                ops[0] = op;
                var region = new FieldRegion { Voxels = source, Min = readMin, Size = readSize, VoxelSize = field.VoxelSize };

                JobHandle handle = new ReadRegionJob { Snapshot = field.Snapshot, Min = readMin, Size = readSize, Output = source }
                    .Schedule(readSize.y * readSize.z, 8);
                handle = new PrepareJob<TOp> { Ops = ops, Source = region }.Schedule(handle);
                handle = new FieldOpJob<TOp>
                {
                    Ops = ops,
                    Source = region,
                    WriteMin = writeMin,
                    WriteSize = writeSize,
                    BrickShift = shift,
                    BrickCountX = brickCount.x,
                    BrickMin = brickMin,
                    Columns = columns,
                    MaterialOverride = settings.MaterialOverride,
                    FallbackMaterial = (byte)math.clamp(settings.FallbackMaterial, 0, 255),
                    Protection = protection,
                    ProtectionCount = protectionCount,
                    Distances = distances,
                    Materials = materials,
                    State = state,
                    RowStats = rowStats,
                }.Schedule(rows, 4, handle);
                handle = TopologyGuard.Schedule(region, writeMin, writeSize, shift, brickMin, brickCount.x, columns, distances, materials, state, candidates, flips, handle);
                if (!settings.SkipRenormalize)
                {
                    handle = FieldRenormalizer.Schedule(region, writeMin, writeSize, distances, scratch, state, handle);
                }

                handle = new PackJob
                {
                    Source = region,
                    Distances = distances,
                    Materials = materials,
                    WriteMin = writeMin,
                    WriteSize = writeSize,
                    BrickCount = brickCount,
                    BrickShift = shift,
                    Columns = columns,
                    Packed = packed,
                    BrickChanged = brickChanged,
                    Protection = protection,
                    ProtectionCount = protectionCount,
                }.Schedule(bricks, 1, handle);
                handle.Complete();

                result.TopologyFlips = flips[0];
                for (int i = 0; i < rows; i++)
                {
                    result.VoxelsChanged += rowStats[i].x;
                    result.NonFiniteCount += rowStats[i].y;
                }

                var basePtr = (Voxel*)packed.GetUnsafeReadOnlyPtr();
                for (int i = 0; i < bricks; i++)
                {
                    int bx = i % brickCount.x;
                    int bz = i / (brickCount.x * brickCount.y);
                    if (columns[bz * brickCount.x + bx] == 0)
                    {
                        continue;
                    }

                    result.BricksVisited++;
                    if (brickChanged[i] == 0)
                    {
                        continue;
                    }

                    int3 brick = brickMin + new int3(bx, (i / brickCount.x) % brickCount.y, bz);
                    recorder?.BeforeBrickWrite(field, brick);
                    field.WriteBrick(brick, basePtr + (long)i * brickVolume);
                    result.BricksWritten++;
                }

                field.CommitEdits();
            }
            finally
            {
                _scope.Free(ref columns);
                _scope.Free(ref source);
                _scope.Free(ref ops);
                _scope.Free(ref distances);
                _scope.Free(ref scratch);
                _scope.Free(ref materials);
                _scope.Free(ref state);
                _scope.Free(ref rowStats);
                _scope.Free(ref packed);
                _scope.Free(ref brickChanged);
                _scope.Free(ref flips);
                _scope.Free(ref candidates);
                _scope.Free(ref protection);
            }

            result.Milliseconds = sw.Elapsed.TotalMilliseconds;
            return result;
        }

        /// <summary>Marks the runner unusable (it holds no memory between calls).</summary>
        public void Dispose() => _disposed = true;

        /// <summary>Per-voxel state written by <see cref="FieldOpJob{TOp}"/> and read by the re-normaliser.</summary>
        internal static class VoxelState
        {
            /// <summary>Not changed by the op (also every voxel outside the extent).</summary>
            public const byte Unchanged = 0;

            /// <summary>Changed by the op.</summary>
            public const byte Changed = 1;
        }

        [BurstCompile]
        private struct ReadRegionJob : IJobParallelFor
        {
            public FieldSnapshot Snapshot;
            public int3 Min;
            public int3 Size;

            [NativeDisableParallelForRestriction] public NativeArray<Voxel> Output;

            public void Execute(int row)
            {
                var sampler = new FieldSampler(Snapshot);
                int y = row % Size.y;
                int z = row / Size.y;
                int start = row * Size.x;
                for (int x = 0; x < Size.x; x++)
                {
                    Output[start + x] = sampler.GetVoxel(Min + new int3(x, y, z));
                }
            }
        }

        /// <summary>Runs <see cref="IFieldOp.Prepare"/> once.</summary>
        [BurstCompile(CompileSynchronously = true)]
        public struct PrepareJob<TOp> : IJob where TOp : unmanaged, IFieldOp
        {
            /// <summary>The op, read and written back.</summary>
            public NativeArray<TOp> Ops;

            /// <summary>The field before the edit.</summary>
            public FieldRegion Source;

            /// <inheritdoc/>
            public void Execute()
            {
                TOp op = Ops[0];
                op.Prepare(Source);
                Ops[0] = op;
            }
        }

        /// <summary>
        /// Evaluates the op for every voxel of the affected bricks (one write-region row per index), applies material
        /// inheritance to voxels that become solid, and flags changed voxels.
        /// </summary>
        [BurstCompile(CompileSynchronously = true)]
        public struct FieldOpJob<TOp> : IJobParallelFor where TOp : unmanaged, IFieldOp
        {
            /// <summary>The prepared op.</summary>
            [ReadOnly] public NativeArray<TOp> Ops;

            /// <summary>The field before the edit.</summary>
            public FieldRegion Source;

            /// <summary>First voxel of the write region (brick aligned).</summary>
            public int3 WriteMin;

            /// <summary>Write region size in voxels.</summary>
            public int3 WriteSize;

            /// <summary>log2 of the brick size.</summary>
            public int BrickShift;

            /// <summary>Bricks along X in the write region.</summary>
            public int BrickCountX;

            /// <summary>First brick of the write region.</summary>
            public int3 BrickMin;

            /// <summary>1 for brick columns inside the extent.</summary>
            [ReadOnly] public NativeArray<byte> Columns;

            /// <summary>See <see cref="FieldOpSettings.MaterialOverride"/>.</summary>
            public int MaterialOverride;

            /// <summary>See <see cref="FieldOpSettings.FallbackMaterial"/>.</summary>
            public byte FallbackMaterial;

            /// <summary>Protected regions that touch the op (T-39); voxels inside them are never changed.</summary>
            [ReadOnly] public NativeArray<ProtectionVolume> Protection;

            /// <summary>Volumes in <see cref="Protection"/>.</summary>
            public int ProtectionCount;

            /// <summary>New distances (voxels), write-region layout.</summary>
            [NativeDisableParallelForRestriction] public NativeArray<float> Distances;

            /// <summary>New material bits.</summary>
            [NativeDisableParallelForRestriction] public NativeArray<uint> Materials;

            /// <summary><see cref="VoxelState"/> per voxel.</summary>
            [NativeDisableParallelForRestriction] public NativeArray<byte> State;

            /// <summary>Per row: changed voxels and non-finite results.</summary>
            public NativeArray<int2> RowStats;

            /// <inheritdoc/>
            public void Execute(int row)
            {
                TOp op = Ops[0];
                int y = row % WriteSize.y;
                int z = row / WriteSize.y;
                int start = row * WriteSize.x;
                int changed = 0;
                int nonFinite = 0;
                for (int x = 0; x < WriteSize.x; x++)
                {
                    int3 voxel = WriteMin + new int3(x, y, z);
                    Voxel current = Source.Get(voxel);
                    float before = current.DistanceVoxels;
                    int3 brick = (voxel >> BrickShift) - BrickMin;
                    if (Columns[brick.z * BrickCountX + brick.x] == 0
                        || (ProtectionCount > 0 && ProtectionVolume.AnyContains(Protection, ProtectionCount, (float3)voxel * Source.VoxelSize)))
                    {
                        Distances[start + x] = before;
                        Materials[start + x] = current.MaterialBits;
                        State[start + x] = VoxelState.Unchanged;
                        continue;
                    }

                    FieldSample sample = op.Apply(voxel, current, Source);
                    if (!math.isfinite(sample.Distance))
                    {
                        nonFinite++;
                        sample.Distance = before;
                        sample.MaterialBits = current.MaterialBits;
                    }

                    sample.Distance = math.clamp(sample.Distance, -FieldConstants.MaxDistance, FieldConstants.MaxDistance);
                    if (!current.IsSolid && Voxel.Quantize(sample.Distance) < 0 && sample.MaterialBits == current.MaterialBits)
                    {
                        sample.MaterialBits = MaterialOverride >= 0
                            ? FieldConstants.Solid((byte)MaterialOverride).MaterialBits
                            : InheritMaterial(voxel, current);
                    }

                    bool isChanged = Voxel.Quantize(sample.Distance) != current.Distance || sample.MaterialBits != current.MaterialBits;
                    Distances[start + x] = isChanged ? sample.Distance : before;
                    Materials[start + x] = sample.MaterialBits;
                    State[start + x] = isChanged ? VoxelState.Changed : VoxelState.Unchanged;
                    changed += isChanged ? 1 : 0;
                }

                RowStats[row] = new int2(changed, nonFinite);
            }

            /// <summary>
            /// Material of the nearest solid voxel within two voxels (ties: the deeper one), else the voxel's own (near a
            /// surface), else the fallback material.
            /// </summary>
            private uint InheritMaterial(int3 voxel, in Voxel current)
            {
                int best = int.MaxValue;
                short bestDistance = 0;
                uint material = current.MaterialBits;
                bool found = false;
                for (int z = -2; z <= 2; z++)
                {
                    for (int y = -2; y <= 2; y++)
                    {
                        for (int x = -2; x <= 2; x++)
                        {
                            int lengthSq = x * x + y * y + z * z;
                            if (lengthSq > best)
                            {
                                continue;
                            }

                            Voxel n = Source.Get(voxel + new int3(x, y, z));
                            if (!n.IsSolid || (lengthSq == best && n.Distance >= bestDistance))
                            {
                                continue;
                            }

                            best = lengthSq;
                            bestDistance = n.Distance;
                            material = n.MaterialBits;
                            found = true;
                        }
                    }
                }

                // Materials of an air voxel near a surface are those of that surface, so they are a fair fallback.
                return found || material != FieldConstants.Air.MaterialBits ? material : FieldConstants.Solid(FallbackMaterial).MaterialBits;
            }
        }

        [BurstCompile]
        private struct PackJob : IJobParallelFor
        {
            public FieldRegion Source;
            [ReadOnly] public NativeArray<float> Distances;
            [ReadOnly] public NativeArray<uint> Materials;
            public int3 WriteMin;
            public int3 WriteSize;
            public int3 BrickCount;
            public int BrickShift;
            [ReadOnly] public NativeArray<byte> Columns;

            [NativeDisableParallelForRestriction] public NativeArray<Voxel> Packed;
            public NativeArray<byte> BrickChanged;
            [ReadOnly] public NativeArray<ProtectionVolume> Protection;
            public int ProtectionCount;

            public void Execute(int index)
            {
                int bx = index % BrickCount.x;
                int by = (index / BrickCount.x) % BrickCount.y;
                int bz = index / (BrickCount.x * BrickCount.y);
                if (Columns[bz * BrickCount.x + bx] == 0)
                {
                    BrickChanged[index] = 0;
                    return;
                }

                int size = 1 << BrickShift;
                int volume = size * size * size;
                int start = index * volume;
                var origin = new int3(bx, by, bz) * size;
                bool changed = false;
                for (int i = 0; i < volume; i++)
                {
                    var l = new int3(i & (size - 1), (i >> BrickShift) & (size - 1), i >> (2 * BrickShift));
                    int3 w = origin + l;
                    int wi = w.x + WriteSize.x * (w.y + WriteSize.y * w.z);
                    short q = Voxel.Quantize(Distances[wi]);
                    Voxel value = q == FieldConstants.MaxQuantizedDistance ? FieldConstants.Air : Voxel.FromBits(q, Materials[wi]);
                    if (ProtectionCount > 0 && ProtectionVolume.AnyContains(Protection, ProtectionCount, (float3)(WriteMin + w) * Source.VoxelSize))
                    {
                        value = Source.Get(WriteMin + w); // the final guard: nothing, not even re-normalisation, changes a protected voxel
                    }

                    Packed[start + i] = value;
                    changed |= !value.Equals(Source.Get(WriteMin + w));
                }

                BrickChanged[index] = (byte)(changed ? 1 : 0);
            }
        }
    }
}
