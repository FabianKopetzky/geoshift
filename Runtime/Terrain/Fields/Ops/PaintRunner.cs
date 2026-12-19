using System;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>
    /// Applies material paint to a <see cref="TerrainField"/> (T-14, MP-30). Unlike <see cref="FieldOpRunner"/> it visits
    /// only bricks with a dense distance channel (the only ones holding surface voxels), evaluates them in parallel Burst
    /// jobs and writes back only bricks whose materials changed, so 100 m brushes stay fast. Distances never change, so
    /// no topology guard or re-normalisation runs. <see cref="BeginFill"/> starts an asynchronous flood fill (MP-12).
    /// </summary>
    public sealed class PaintRunner : IDisposable
    {
        /// <summary>Bricks painted per batch (bounds the temporary output to about 50 MB).</summary>
        public const int BatchBricks = 16384;

        private readonly NativeScope _scope;
        private bool _disposed;

        /// <summary>Creates a runner.</summary>
        /// <param name="scope">Owner of the temporary buffers.</param>
        public PaintRunner(NativeScope scope)
        {
            _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        }

        /// <summary>
        /// Applies one paint dab inside <paramref name="extent"/> (a default extent means no limit) and commits the edit.
        /// </summary>
        /// <param name="field">Field to paint.</param>
        /// <param name="op">The dab.</param>
        /// <param name="extent">World extent; columns outside it stay untouched.</param>
        /// <param name="recorder">Told about every brick before it is overwritten (undo), or null.</param>
        public FieldOpResult Apply(TerrainField field, in PaintOp op, in TileExtent extent = default, IFieldEditRecorder recorder = null)
        {
            ThrowIfDisposed();
            var sw = Stopwatch.StartNew();
            var result = new FieldOpResult();
            Aabb bounds = op.Bounds;
            if (!bounds.IsValid || !math.all(math.isfinite(bounds.Min) & math.isfinite(bounds.Max)))
            {
                return result;
            }

            field.EnsureResidentWorld(bounds.Min, bounds.Max, field.BrickSize * field.VoxelSize);
            var bricks = new NativeList<int3>(256, Allocator.TempJob);
            try
            {
                CollectBricks(field, op, bounds, extent, bricks);
                result.BricksVisited = bricks.Length;
                for (int start = 0; start < bricks.Length; start += BatchBricks)
                {
                    int count = math.min(BatchBricks, bricks.Length - start);
                    PaintBatch(field, bricks.AsArray().GetSubArray(start, count), op, default, false, recorder, ref result);
                }

                if (result.BricksWritten > 0)
                {
                    field.CommitEdits();
                }
            }
            finally
            {
                bricks.Dispose();
            }

            result.Milliseconds = sw.Elapsed.TotalMilliseconds;
            return result;
        }

        /// <summary>
        /// Starts a flood fill (MP-12) from the surface voxel nearest to <paramref name="seedPosition"/>: a Burst job walks
        /// connected surface-band voxels that pass the thresholds. Poll <see cref="FillOperation.IsCompleted"/>, then call
        /// <see cref="FillOperation.Write"/> to paint them with <paramref name="paint"/>'s mode and opacity. The field must
        /// not be edited until the operation is written or disposed.
        /// </summary>
        public FillOperation BeginFill(TerrainField field, float3 seedPosition, in FillSettings settings, in PaintOp paint, in TileExtent extent = default)
        {
            ThrowIfDisposed();
            field.EnsureAllResident(); // a fill spreads over connected surface of any size
            return new FillOperation(this, field, seedPosition, settings, paint, extent);
        }

        /// <summary>
        /// The surface voxel nearest to a point (within two voxels; solid voxels closest to the surface first), with its
        /// outward normal and dominant material: what the Eyedropper picks and where a fill starts.
        /// </summary>
        /// <returns>False if no surface voxel is near the point.</returns>
        public static bool FindSurfaceVoxel(TerrainField field, float3 position, out int3 voxel, out float3 normal, out byte material)
        {
            int3? found = FillOperation.FindSeed(field.Snapshot, position, PaintOp.DefaultBand, out normal, out material);
            voxel = found ?? int3.zero;
            return found.HasValue;
        }

        private static void CollectBricks(TerrainField field, in PaintOp op, Aabb bounds, in TileExtent extent, NativeList<int3> bricks)
        {
            FieldSnapshot snapshot = field.Snapshot;
            int shift = field.BrickShift;
            float brickWorld = field.BrickSize * field.VoxelSize;
            var min = (int3)math.floor(bounds.Min / field.VoxelSize) - 2 >> shift;
            var max = (int3)math.ceil(bounds.Max / field.VoxelSize) + 2 >> shift;
            float radius = op.Shape.BoundingRadius + 2f * field.VoxelSize;
            for (int z = min.z; z <= max.z; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    if (extent.IsCreated && !extent.ContainsBrick(new int3(x, 0, z)))
                    {
                        continue;
                    }

                    for (int y = min.y; y <= max.y; y++)
                    {
                        var brick = new int3(x, y, z);
                        if (!snapshot.TryGetRecord(brick, out BrickRecord record) || record.Distances == IntPtr.Zero)
                        {
                            continue;
                        }

                        float3 lo = (float3)brick * brickWorld;
                        float3 closest = math.clamp(op.Shape.Center, lo, lo + brickWorld);
                        if (math.distancesq(closest, op.Shape.Center) <= radius * radius)
                        {
                            bricks.Add(brick);
                        }
                    }
                }
            }
        }

        /// <summary>Paints one batch of bricks and writes the changed ones.</summary>
        internal unsafe void PaintBatch(TerrainField field, NativeArray<int3> bricks, in PaintOp op, NativeArray<ulong> acceptedMasks, bool fill,
            IFieldEditRecorder recorder, ref FieldOpResult result)
        {
            int volume = field.BrickVolume;
            var output = _scope.AllocateArray<Voxel>(bricks.Length * volume, Allocator.TempJob, "Paint.Output", NativeArrayOptions.UninitializedMemory);
            var changed = _scope.AllocateArray<int>(bricks.Length, Allocator.TempJob, "Paint.Changed");
            int protectionCount = 0;
            Aabb touched = field.WorldBounds;
            NativeArray<ProtectionVolume> protection = field.Protection != null
                ? field.Protection.CopyForJob(_scope, touched.IsValid ? touched : new Aabb(new float3(float.MinValue), new float3(float.MaxValue)), out protectionCount)
                : _scope.AllocateArray<ProtectionVolume>(1, Allocator.TempJob, "Protection.Volumes");
            try
            {
                new PaintBricksJob
                {
                    Snapshot = field.Snapshot,
                    Bricks = bricks,
                    Op = op,
                    Fill = fill,
                    AcceptedMasks = acceptedMasks,
                    WordsPerBrick = volume >> 6,
                    Output = output,
                    Changed = changed,
                    Protection = protection,
                    ProtectionCount = protectionCount,
                }.Schedule(bricks.Length, 4).Complete();

                var basePtr = (Voxel*)output.GetUnsafeReadOnlyPtr();
                for (int i = 0; i < bricks.Length; i++)
                {
                    if (changed[i] == 0)
                    {
                        continue;
                    }

                    result.VoxelsChanged += changed[i];
                    recorder?.BeforeBrickWrite(field, bricks[i]);
                    field.WriteBrick(bricks[i], basePtr + (long)i * volume);
                    result.BricksWritten++;
                }
            }
            finally
            {
                _scope.Free(ref output);
                _scope.Free(ref changed);
                _scope.Free(ref protection);
            }
        }

        internal NativeScope Scope => _scope;

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(PaintRunner));
            }
        }

        /// <summary>Marks the runner unusable (it holds no memory between calls).</summary>
        public void Dispose() => _disposed = true;

        /// <summary>Evaluates the paint for every voxel of a list of bricks (one brick per index).</summary>
        [BurstCompile(CompileSynchronously = true)]
        private struct PaintBricksJob : IJobParallelFor
        {
            public FieldSnapshot Snapshot;
            [ReadOnly] public NativeArray<int3> Bricks;
            public PaintOp Op;
            public bool Fill;
            [ReadOnly, NativeDisableContainerSafetyRestriction] public NativeArray<ulong> AcceptedMasks;
            public int WordsPerBrick;
            [NativeDisableParallelForRestriction] public NativeArray<Voxel> Output;
            public NativeArray<int> Changed;
            [ReadOnly] public NativeArray<ProtectionVolume> Protection;
            public int ProtectionCount;

            public void Execute(int index)
            {
                var reader = new SamplerReader { Sampler = new FieldSampler(Snapshot) };
                int shift = Snapshot.BrickShift;
                int size = 1 << shift;
                int volume = size * size * size;
                int3 origin = Bricks[index] << shift;
                int start = index * volume;
                int changed = 0;
                int i = 0;
                for (int z = 0; z < size; z++)
                {
                    for (int y = 0; y < size; y++)
                    {
                        for (int x = 0; x < size; x++, i++)
                        {
                            int3 voxel = origin + new int3(x, y, z);
                            Voxel v = reader.Get(voxel);
                            uint bits;
                            if (Fill)
                            {
                                ulong word = AcceptedMasks[index * WordsPerBrick + (i >> 6)];
                                bits = (word & (1ul << (i & 63))) != 0 ? Op.ApplyMaterial(voxel, v.MaterialBits, Op.Opacity, ref reader) : v.MaterialBits;
                            }
                            else
                            {
                                bits = Op.Evaluate(voxel, v, ref reader);
                            }

                            if (ProtectionCount > 0 && ProtectionVolume.AnyContains(Protection, ProtectionCount, (float3)voxel * Snapshot.VoxelSize))
                            {
                                bits = v.MaterialBits;
                            }

                            changed += bits != v.MaterialBits ? 1 : 0;
                            Output[start + i] = Voxel.FromBits(v.Distance, bits);
                        }
                    }
                }

                Changed[index] = changed;
            }
        }
    }

    /// <summary>Thresholds of a flood fill (MP-12).</summary>
    public struct FillSettings
    {
        /// <summary>Largest angle in degrees between a voxel's normal and the normal at the start; 180 disables the test.</summary>
        public float MaxAngle;

        /// <summary>Only voxels whose dominant material equals the one at the start.</summary>
        public bool SameMaterial;

        /// <summary>Largest distance from the start in metres; 0 means unlimited.</summary>
        public float MaxDistance;

        /// <summary>Surface band half-width in voxels (connectivity and painting).</summary>
        public float Band;

        /// <summary>Defaults: 45°, any material, unlimited distance, band 1.5 voxels.</summary>
        public static FillSettings Default => new FillSettings { MaxAngle = 45f, SameMaterial = false, MaxDistance = 0f, Band = PaintOp.DefaultBand };
    }

    /// <summary>
    /// A running flood fill (<see cref="PaintRunner.BeginFill"/>). The walk runs as one Burst job on a worker thread;
    /// <see cref="Write"/> paints the reached voxels (in parallel batches) and writes the changed bricks.
    /// </summary>
    public sealed unsafe class FillOperation : IDisposable
    {
        private readonly PaintRunner _runner;
        private readonly TerrainField _field;
        private readonly PaintOp _paint;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private NativeParallelHashMap<int3, int> _slots;
        private NativeList<int3> _bricks;
        private NativeList<ulong> _bits;
        private NativeList<BrickRecord> _records;
        private NativeList<byte> _queued;
        private NativeQueue<int> _queue;
        private NativeArray<int> _stats;
        private NativeArray<int> _cancel;
        private JobHandle _handle;
        private bool _completed;
        private bool _written;
        private double _walkMs;

        internal FillOperation(PaintRunner runner, TerrainField field, float3 seedPosition, in FillSettings settings, in PaintOp paint, in TileExtent extent)
        {
            _runner = runner;
            _field = field;
            _paint = paint;
            int words = field.BrickVolume >> 6;
            _slots = new NativeParallelHashMap<int3, int>(1024, Allocator.Persistent);
            _bricks = new NativeList<int3>(1024, Allocator.Persistent);
            _bits = new NativeList<ulong>(1024 * words * FloodJob.SetsPerSlot, Allocator.Persistent);
            _records = new NativeList<BrickRecord>(1024, Allocator.Persistent);
            _queued = new NativeList<byte>(1024, Allocator.Persistent);
            _queue = new NativeQueue<int>(Allocator.Persistent);
            _stats = new NativeArray<int>(4, Allocator.Persistent);
            _cancel = new NativeArray<int>(1, Allocator.Persistent);

            FieldSnapshot snapshot = field.Snapshot;
            Seed = FindSeed(snapshot, seedPosition, settings.Band, out float3 normal, out byte material);
            SeedMaterial = material;
            _handle = new FloodJob
            {
                Snapshot = snapshot,
                HasSeed = Seed.HasValue,
                SeedVoxel = Seed ?? int3.zero,
                SeedNormal = normal,
                SeedMaterial = material,
                CosMax = settings.MaxAngle >= 180f ? -2f : math.cos(math.radians(math.max(0f, settings.MaxAngle))),
                SameMaterial = settings.SameMaterial,
                MaxDistanceSq = settings.MaxDistance > 0f ? math.square(settings.MaxDistance / field.VoxelSize) : float.MaxValue,
                Band = settings.Band,
                Words = words,
                ExtentTiles = extent.Tiles,
                ExtentTileBricks = extent.TileBricks,
                UseExtent = extent.IsCreated,
                Slots = _slots,
                Bricks = _bricks,
                Bits = _bits,
                Records = _records,
                Queued = _queued,
                Queue = _queue,
                Stats = _stats,
                Cancel = (int*)_cancel.GetUnsafePtr(),
            }.Schedule();
        }

        /// <summary>Start voxel (the surface voxel nearest to the clicked point), or null if there is no surface there.</summary>
        public int3? Seed { get; }

        /// <summary>Dominant material at the start voxel.</summary>
        public byte SeedMaterial { get; }

        /// <summary>True when the walk has finished (or was cancelled).</summary>
        public bool IsCompleted => _completed || _handle.IsCompleted;

        /// <summary>Surface voxels examined (valid after <see cref="Complete"/>).</summary>
        public int VisitedVoxels => _completed ? _stats[0] : 0;

        /// <summary>Voxels the fill reaches (valid after <see cref="Complete"/>).</summary>
        public int AcceptedVoxels => _completed ? _stats[1] : 0;

        /// <summary>True if <see cref="Cancel"/> stopped the walk.</summary>
        public bool Cancelled => _completed && _stats[2] != 0;

        /// <summary>Bricks holding reached voxels (valid after <see cref="Complete"/>).</summary>
        public int BrickCount => _completed ? _bricks.Length : 0;

        /// <summary>Time of the walk in milliseconds (valid after <see cref="Complete"/>).</summary>
        public double WalkMilliseconds => _walkMs;

        /// <summary>Seconds since the fill started.</summary>
        public double ElapsedSeconds => _stopwatch.Elapsed.TotalSeconds;

        /// <summary>Asks the walk to stop soon; <see cref="Write"/> then paints nothing.</summary>
        public void Cancel()
        {
            if (!_completed)
            {
                // The job polls this flag through a raw pointer; writing it from the main thread is intended.
                *(int*)NativeArrayUnsafeUtility.GetUnsafeBufferPointerWithoutChecks(_cancel) = 1;
            }
        }

        /// <summary>Waits for the walk to finish.</summary>
        public void Complete()
        {
            if (_completed)
            {
                return;
            }

            _handle.Complete();
            _completed = true;
            _walkMs = _stopwatch.Elapsed.TotalMilliseconds;
        }

        /// <summary>
        /// Paints the reached voxels with the fill's paint op (mode and opacity) and writes the changed bricks, then
        /// commits the edit. Call once, after <see cref="IsCompleted"/>.
        /// </summary>
        /// <param name="recorder">Told about every brick before it is overwritten (undo), or null.</param>
        public FieldOpResult Write(IFieldEditRecorder recorder = null)
        {
            Complete();
            var result = new FieldOpResult();
            if (_written || Cancelled || _bricks.Length == 0)
            {
                _written = true;
                return result;
            }

            _written = true;
            var sw = Stopwatch.StartNew();
            int words = _field.BrickVolume >> 6;
            NativeArray<int3> bricks = _bricks.AsArray();
            NativeArray<ulong> bits = _bits.AsArray();
            var masks = _runner.Scope.AllocateArray<ulong>(math.min(PaintRunner.BatchBricks, bricks.Length) * words, Allocator.TempJob, "Fill.Masks",
                NativeArrayOptions.UninitializedMemory);
            try
            {
                for (int start = 0; start < bricks.Length; start += PaintRunner.BatchBricks)
                {
                    int count = math.min(PaintRunner.BatchBricks, bricks.Length - start);
                    for (int i = 0; i < count; i++)
                    {
                        int slot = start + i;
                        UnsafeUtility.MemCpy((ulong*)masks.GetUnsafePtr() + (long)i * words, (ulong*)bits.GetUnsafeReadOnlyPtr() + ((long)slot * FloodJob.SetsPerSlot + 1) * words,
                            words * sizeof(ulong));
                    }

                    _runner.PaintBatch(_field, bricks.GetSubArray(start, count), _paint, masks, true, recorder, ref result);
                }

                result.BricksVisited = bricks.Length;
                if (result.BricksWritten > 0)
                {
                    _field.CommitEdits();
                }
            }
            finally
            {
                _runner.Scope.Free(ref masks);
            }

            result.Milliseconds = sw.Elapsed.TotalMilliseconds;
            return result;
        }

        /// <summary>Cancels and waits for the walk if needed, then frees the buffers.</summary>
        public void Dispose()
        {
            if (!_completed)
            {
                Cancel();
                Complete();
            }

            if (_slots.IsCreated)
            {
                _slots.Dispose();
                _bricks.Dispose();
                _bits.Dispose();
                _records.Dispose();
                _queued.Dispose();
                _queue.Dispose();
                _stats.Dispose();
                _cancel.Dispose();
            }
        }

        internal static int3? FindSeed(in FieldSnapshot snapshot, float3 position, float band, out float3 normal, out byte material)
        {
            var reader = new SamplerReader { Sampler = new FieldSampler(snapshot) };
            var centre = (int3)math.round(position / snapshot.VoxelSize);
            int3 best = centre;
            float bestScore = float.MaxValue;
            for (int z = -2; z <= 2; z++)
            {
                for (int y = -2; y <= 2; y++)
                {
                    for (int x = -2; x <= 2; x++)
                    {
                        int3 v = centre + new int3(x, y, z);
                        float d = reader.Get(v).DistanceVoxels;
                        if (math.abs(d) > band)
                        {
                            continue;
                        }

                        // Prefer the solid voxel closest to the surface (its material is what the mesh shows), then nearness.
                        float score = (d < 0f ? -d : d + 1f) + 0.01f * (x * x + y * y + z * z);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = v;
                        }
                    }
                }
            }

            if (bestScore == float.MaxValue)
            {
                normal = new float3(0f, 1f, 0f);
                material = 0;
                return null;
            }

            normal = PaintOp.Gradient(best, ref reader);
            material = MaterialMix.Dominant(reader.Get(best).MaterialBits);
            return best;
        }

        /// <summary>
        /// Walk over connected surface-band voxels (6-neighbourhood), brick by brick: a brick queue, and per brick bit sets
        /// for visited, accepted and pending voxels. Neighbours inside a brick are read straight from its record; the six
        /// face neighbours of a brick are resolved once per visit of that brick, so no voxel needs a hash lookup.
        /// </summary>
        [BurstCompile(CompileSynchronously = true)]
        private struct FloodJob : IJob
        {
            /// <summary>Bit sets per slot: visited, accepted, pending.</summary>
            public const int SetsPerSlot = 3;

            public FieldSnapshot Snapshot;
            public bool HasSeed;
            public int3 SeedVoxel;
            public float3 SeedNormal;
            public byte SeedMaterial;
            public float CosMax;
            public bool SameMaterial;
            public float MaxDistanceSq;
            public float Band;
            public int Words;
            [ReadOnly, NativeDisableContainerSafetyRestriction] public NativeParallelHashSet<int2> ExtentTiles;
            public int ExtentTileBricks;
            public bool UseExtent;
            public NativeParallelHashMap<int3, int> Slots;
            public NativeList<int3> Bricks;
            public NativeList<ulong> Bits;
            public NativeList<BrickRecord> Records;
            public NativeList<byte> Queued;
            public NativeQueue<int> Queue;
            public NativeArray<int> Stats;
            [NativeDisableUnsafePtrRestriction] public int* Cancel;

            [NativeDisableUnsafePtrRestriction] private ulong* _bits;
            [NativeDisableUnsafePtrRestriction] private BrickRecord* _records;
            private int2 _cachedTile;
            private bool _cachedTileInside;
            private int _visited;
            private int _accepted;

            public void Execute()
            {
                if (!HasSeed)
                {
                    return;
                }

                _cachedTile = new int2(int.MinValue, int.MinValue);
                var reader = new SamplerReader { Sampler = new FieldSampler(Snapshot) };
                int shift = Snapshot.BrickShift;
                int seedSlot = SlotOf(SeedVoxel >> shift);
                if (seedSlot < 0)
                {
                    return;
                }

                int3 local = SeedVoxel - ((SeedVoxel >> shift) << shift);
                int seedIndex = local.x + ((local.y + (local.z << shift)) << shift);
                if (TryVisit(seedSlot, seedIndex, ref reader))
                {
                    SetPending(seedSlot, seedIndex);
                }

                int* stack = (int*)UnsafeUtility.Malloc(sizeof(int) * (1 << (3 * shift)) * 2, 16, Allocator.Temp);
                int bricks = 0;
                while (Queue.TryDequeue(out int slot))
                {
                    if ((++bricks & 255) == 0 && *Cancel != 0)
                    {
                        Stats[2] = 1;
                        break;
                    }

                    ProcessBrick(slot, stack, ref reader);
                }

                UnsafeUtility.Free(stack, Allocator.Temp);
                Stats[0] = _visited;
                Stats[1] = _accepted;
            }

            private void ProcessBrick(int slot, int* stack, ref SamplerReader reader)
            {
                ((byte*)Queued.GetUnsafePtr())[slot] = 0;
                int shift = Snapshot.BrickShift;
                int size = 1 << shift;
                int mask = size - 1;
                int3 brick = Bricks[slot];
                int* faces = stackalloc int[6];
                for (int f = 0; f < 6; f++)
                {
                    faces[f] = -2;
                }

                // Take the pending voxels.
                int count = 0;
                ulong* pending = _bits + ((long)slot * SetsPerSlot + 2) * Words;
                for (int w = 0; w < Words; w++)
                {
                    ulong word = pending[w];
                    pending[w] = 0ul;
                    while (word != 0ul)
                    {
                        int bit = math.tzcnt(word);
                        word &= word - 1ul;
                        stack[count++] = (w << 6) + bit;
                    }
                }

                while (count > 0)
                {
                    int index = stack[--count];
                    int x = index & mask;
                    int y = (index >> shift) & mask;
                    int z = index >> (2 * shift);
                    for (int f = 0; f < 6; f++)
                    {
                        int axis = f >> 1;
                        int step = (f & 1) == 0 ? -1 : 1;
                        int nx = x + (axis == 0 ? step : 0);
                        int ny = y + (axis == 1 ? step : 0);
                        int nz = z + (axis == 2 ? step : 0);
                        if (((nx | ny | nz) & ~mask) == 0)
                        {
                            int n = nx + ((ny + (nz << shift)) << shift);
                            if (TryVisit(slot, n, ref reader))
                            {
                                stack[count++] = n;
                            }

                            continue;
                        }

                        if (faces[f] == -2)
                        {
                            int3 offset = int3.zero;
                            offset[axis] = step;
                            faces[f] = SlotOf(brick + offset);
                        }

                        int other = faces[f];
                        if (other < 0)
                        {
                            continue;
                        }

                        int wrapped = (nx & mask) + (((ny & mask) + ((nz & mask) << shift)) << shift);
                        if (TryVisit(other, wrapped, ref reader))
                        {
                            SetPending(other, wrapped);
                        }
                    }
                }
            }

            private void SetPending(int slot, int index)
            {
                _bits[((long)slot * SetsPerSlot + 2) * Words + (index >> 6)] |= 1ul << (index & 63);
                byte* queued = (byte*)Queued.GetUnsafePtr();
                if (queued[slot] == 0)
                {
                    queued[slot] = 1;
                    Queue.Enqueue(slot);
                }
            }

            /// <summary>Marks a voxel visited and tests it; true if it was new and is accepted.</summary>
            private bool TryVisit(int slot, int index, ref SamplerReader reader)
            {
                ulong* visited = _bits + (long)slot * SetsPerSlot * Words;
                ulong bit = 1ul << (index & 63);
                int word = index >> 6;
                if ((visited[word] & bit) != 0)
                {
                    return false;
                }

                visited[word] |= bit;
                Voxel value = FieldSnapshot.ReadIndex(_records[slot], index);
                if (math.abs(value.DistanceVoxels) > Band)
                {
                    return false;
                }

                _visited++;
                int shift = Snapshot.BrickShift;
                int mask = (1 << shift) - 1;
                int3 voxel = (Bricks[slot] << shift) + new int3(index & mask, (index >> shift) & mask, index >> (2 * shift));
                if (!Accept(voxel, value, ref reader))
                {
                    return false;
                }

                visited[Words + word] |= bit;
                _accepted++;
                return true;
            }

            private bool Accept(int3 v, in Voxel value, ref SamplerReader reader)
            {
                if (math.distancesq((float3)v, (float3)SeedVoxel) > MaxDistanceSq)
                {
                    return false;
                }

                if (UseExtent)
                {
                    int2 tile = CoordMath.FloorDiv(new int2(v.x, v.z) >> Snapshot.BrickShift, ExtentTileBricks);
                    if (!tile.Equals(_cachedTile))
                    {
                        _cachedTile = tile;
                        _cachedTileInside = ExtentTiles.Contains(tile);
                    }

                    if (!_cachedTileInside)
                    {
                        return false;
                    }
                }

                if (SameMaterial && MaterialMix.Dominant(value.MaterialBits) != SeedMaterial)
                {
                    return false;
                }

                return CosMax < -1.5f || math.dot(PaintOp.Gradient(v, ref reader), SeedNormal) >= CosMax;
            }

            /// <summary>Slot of a brick with a dense distance channel (created on first use), or -1 for other bricks.</summary>
            private int SlotOf(int3 brick)
            {
                if (Slots.TryGetValue(brick, out int slot))
                {
                    return slot;
                }

                if (!Snapshot.TryGetRecord(brick, out BrickRecord record) || record.Distances == System.IntPtr.Zero)
                {
                    return -1;
                }

                slot = Bricks.Length;
                Slots.Add(brick, slot);
                Bricks.Add(brick);
                Records.Add(record);
                Queued.Add(0);
                for (int i = 0; i < Words * SetsPerSlot; i++)
                {
                    Bits.Add(0ul);
                }

                _bits = (ulong*)Bits.GetUnsafePtr();
                _records = (BrickRecord*)Records.GetUnsafePtr();
                return slot;
            }
        }
    }
}
