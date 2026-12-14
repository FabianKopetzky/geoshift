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
    /// <summary>Settings of a rule-paint application that apply to all rules (T-40).</summary>
    public struct RulePaintSettings
    {
        /// <summary>Surface band half-width in voxels: voxels farther from the surface are not painted.</summary>
        public float Band;

        /// <summary>Length of the enclosure rays in metres.</summary>
        public float EnclosureDistance;

        /// <summary>Number of enclosure rays over the normal hemisphere (1 to <see cref="RulePaintRunner.MaxEnclosureRays"/>).</summary>
        public int EnclosureRays;

        /// <summary>Defaults: band 1.5 voxels, 40 m rays, 16 rays.</summary>
        public static RulePaintSettings Default => new RulePaintSettings { Band = PaintOp.DefaultBand, EnclosureDistance = 40f, EnclosureRays = 16 };
    }

    /// <summary>
    /// Applies an ordered material rule set (T-40, MP-13) to a field: a Burst job measures every surface voxel (slope,
    /// altitude, curvature and, only when a rule asks for it, enclosure by raycasting the field over the normal
    /// hemisphere), then blends each rule's material in, in order, so later rules paint over earlier ones. Work is split
    /// into batches of <see cref="BatchBricks"/> surface bricks; <see cref="Begin"/> runs them one after another without
    /// blocking the caller. Distances never change; protection volumes are honoured.
    /// </summary>
    public sealed class RulePaintRunner : IDisposable
    {
        /// <summary>Bricks evaluated per batch.</summary>
        public const int BatchBricks = 8192;

        /// <summary>Largest number of enclosure rays.</summary>
        public const int MaxEnclosureRays = 64;

        private readonly NativeScope _scope;
        private bool _disposed;

        /// <summary>Creates a runner.</summary>
        /// <param name="scope">Owner of the temporary buffers.</param>
        public RulePaintRunner(NativeScope scope)
        {
            _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        }

        /// <summary>
        /// Starts applying <paramref name="rules"/> to <paramref name="area"/>. Call <see cref="RulePaintOperation.Step"/>
        /// regularly (editor update) or <see cref="RulePaintOperation.Complete"/> to finish. The rules are copied.
        /// </summary>
        /// <param name="field">Field to paint.</param>
        /// <param name="rules">Ordered rules (later rules paint over earlier ones).</param>
        /// <param name="area">Where to paint.</param>
        /// <param name="settings">Band and enclosure settings.</param>
        /// <param name="extent">World extent; columns outside it stay untouched (default: no limit).</param>
        /// <param name="log">Receives the previous materials of every changed voxel (compact undo), or null.</param>
        /// <param name="recorder">Told about every brick before it is overwritten (brick undo, for small areas), or null.</param>
        public RulePaintOperation Begin(TerrainField field, MaterialRuleData[] rules, in RuleArea area, in RulePaintSettings settings, in TileExtent extent = default,
            MaterialDeltaLog log = null, IFieldEditRecorder recorder = null)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(RulePaintRunner));
            }

            return new RulePaintOperation(_scope, field ?? throw new ArgumentNullException(nameof(field)), rules ?? Array.Empty<MaterialRuleData>(), area, settings, extent, log, recorder);
        }

        /// <summary>Applies the rules synchronously and commits the edit.</summary>
        public FieldOpResult Apply(TerrainField field, MaterialRuleData[] rules, in RuleArea area, in RulePaintSettings settings, in TileExtent extent = default,
            MaterialDeltaLog log = null, IFieldEditRecorder recorder = null)
        {
            using (RulePaintOperation op = Begin(field, rules, area, settings, extent, log, recorder))
            {
                op.Complete();
                return op.Result;
            }
        }

        /// <summary>Evaluates the rules for one voxel of a field (tests, inspection). Returns the new material bits.</summary>
        public static uint Evaluate(TerrainField field, MaterialRuleData[] rules, int3 voxel, in RulePaintSettings settings, out SurfaceMetrics metrics, out float enclosure)
        {
            var reader = new SamplerReader { Sampler = new FieldSampler(field.Snapshot) };
            metrics = SurfaceMetrics.Measure(voxel, field.VoxelSize, ref reader);
            using (var tiles = new NativeParallelHashSet<int2>(1, Allocator.Temp))
            {
                enclosure = Enclosure(field.Snapshot, field.DenseBrickBounds, tiles, 1, false, voxel, metrics.Normal, reader.Get(voxel).DistanceVoxels, settings);
            }

            uint bits = reader.Get(voxel).MaterialBits;
            float3 p = (float3)voxel * field.VoxelSize;
            foreach (MaterialRuleData rule in rules)
            {
                float w = RuleWeight(rule, p, metrics, enclosure);
                if (w > 0f)
                {
                    bits = MaterialMix.BlendIn(bits, rule.Material, w);
                }
            }

            return bits;
        }

        /// <summary>Weight of one rule at a voxel, all conditions combined (product), 0 to 1.</summary>
        public static float RuleWeight(in MaterialRuleData rule, float3 position, in SurfaceMetrics metrics, float enclosure)
        {
            return rule.Opacity * rule.Slope.Weight(metrics.Slope) * rule.Altitude.Weight(metrics.Altitude) * rule.Curvature.Weight(metrics.Curvature) *
                   rule.Enclosure.Weight(enclosure) * rule.MaskWeight(position) * rule.NoiseWeight(position);
        }

        /// <summary>
        /// Enclosure of a surface voxel: the fraction of <see cref="RulePaintSettings.EnclosureRays"/> rays over the normal
        /// hemisphere that hit terrain within <see cref="RulePaintSettings.EnclosureDistance"/> (0 open sky, 1 a cave).
        /// </summary>
        /// <param name="lowestUseful">Smallest enclosure any rule can still accept: once so many rays escaped that the result
        /// must fall below it, the remaining rays are skipped and an upper bound below it is returned. 0 disables the shortcut.</param>
        internal static float Enclosure(in FieldSnapshot snapshot, IntAabb dense, in NativeParallelHashSet<int2> tiles, int tileBricks, bool useExtent, int3 voxel,
            float3 normal, float distanceVoxels, in RulePaintSettings settings, float lowestUseful = 0f)
        {
            int rays = math.clamp(settings.EnclosureRays, 1, MaxEnclosureRays);
            float3 helper = math.abs(normal.y) < 0.9f ? new float3(0f, 1f, 0f) : new float3(1f, 0f, 0f);
            float3 tangent = math.normalize(math.cross(helper, normal));
            float3 bitangent = math.cross(normal, tangent);

            // Start just above the surface along the normal, so the first sample is in air.
            float3 origin = ((float3)voxel + normal * (1.5f + math.max(0f, -distanceVoxels))) * snapshot.VoxelSize;
            int blocked = 0;
            int escaped = 0;
            int maxEscapes = lowestUseful > 0f ? (int)math.floor((1f - lowestUseful) * rays + 1e-4f) : rays;
            const float golden = 2.39996323f;

            // Steep rays first: on open ground they escape fastest, so the shortcut ends the work early.
            for (int i = 0; i < rays; i++)
            {
                // Fibonacci points on the hemisphere, uniform in solid angle, kept 6° above the tangent plane.
                float cosTheta = math.lerp(1f, 0.1f, (i + 0.5f) / rays);
                float sinTheta = math.sqrt(1f - cosTheta * cosTheta);
                float phi = i * golden;
                float3 dir = normal * cosTheta + (tangent * math.cos(phi) + bitangent * math.sin(phi)) * sinTheta;
                if (FieldRaycast.Cast(snapshot, dense, tiles, tileBricks, useExtent, origin, dir, settings.EnclosureDistance, out _))
                {
                    blocked++;
                }
                else if (++escaped > maxEscapes)
                {
                    return (rays - escaped) / (float)rays;
                }
            }

            return blocked / (float)rays;
        }

        /// <summary>Marks the runner unusable.</summary>
        public void Dispose() => _disposed = true;
    }

    /// <summary>
    /// A running rule-paint application (<see cref="RulePaintRunner.Begin"/>). Each <see cref="Step"/> writes a finished
    /// batch and schedules the next one; the field must not be edited by anything else until <see cref="IsDone"/>.
    /// </summary>
    public sealed unsafe class RulePaintOperation : IDisposable
    {
        private readonly NativeScope _scope;
        private readonly TerrainField _field;
        private readonly MaterialDeltaLog _log;
        private readonly IFieldEditRecorder _recorder;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private NativeArray<MaterialRuleData> _rules;
        private NativeList<int3> _bricks;
        private NativeParallelHashSet<int2> _noTiles;
        private NativeArray<Voxel> _output;
        private NativeArray<int> _changed;
        private NativeArray<byte> _encoded;
        private NativeArray<int> _encodedLength;
        private NativeArray<ProtectionVolume> _protection;
        private readonly RuleArea _area;
        private readonly RulePaintSettings _settings;
        private readonly TileExtent _extent;
        private readonly bool _usesEnclosure;
        private readonly float _lowestEnclosure = 1f;
        private readonly int _slotBytes;
        private int _protectionCount;
        private JobHandle _handle;
        private int _next;
        private int _batchStart;
        private int _batchCount;
        private bool _scheduled;
        private bool _cancelled;
        private bool _disposed;
        private FieldOpResult _result;

        internal RulePaintOperation(NativeScope scope, TerrainField field, MaterialRuleData[] rules, in RuleArea area, in RulePaintSettings settings,
            in TileExtent extent, MaterialDeltaLog log, IFieldEditRecorder recorder)
        {
            _scope = scope;
            _field = field;
            _area = area;
            _settings = settings;
            _extent = extent;
            _log = log;
            _recorder = recorder;
            _rules = scope.AllocateArray<MaterialRuleData>(math.max(1, rules.Length), Allocator.Persistent, "RulePaint.Rules");
            for (int i = 0; i < rules.Length; i++)
            {
                _rules[i] = rules[i];
                _usesEnclosure |= rules[i].UsesEnclosure;
                if (rules[i].UsesEnclosure)
                {
                    _lowestEnclosure = math.min(_lowestEnclosure, rules[i].Enclosure.Min - rules[i].Enclosure.Softness);
                }
            }

            RuleCount = rules.Length;
            _noTiles = new NativeParallelHashSet<int2>(1, Allocator.Persistent);
            _bricks = new NativeList<int3>(1024, Allocator.Persistent);
            int volume = field.BrickVolume;
            _slotBytes = (volume >> 3) + volume * 6;
            CollectBricks();
            TotalBricks = _bricks.Length;
            if (TotalBricks > 0 && RuleCount > 0)
            {
                int batch = math.min(RulePaintRunner.BatchBricks, TotalBricks);
                _output = scope.AllocateArray<Voxel>(batch * volume, Allocator.Persistent, "RulePaint.Output", NativeArrayOptions.UninitializedMemory);
                _changed = scope.AllocateArray<int>(batch, Allocator.Persistent, "RulePaint.Changed");
                if (log != null)
                {
                    _encoded = scope.AllocateArray<byte>(batch * _slotBytes, Allocator.Persistent, "RulePaint.Encoded", NativeArrayOptions.UninitializedMemory);
                    _encodedLength = scope.AllocateArray<int>(batch, Allocator.Persistent, "RulePaint.EncodedLength");
                }

                Aabb bounds = field.WorldBounds;
                // The operation lives across frames, so the volumes are copied into a persistent array.
                _protection = scope.AllocateArray<ProtectionVolume>(1, Allocator.Persistent, "RulePaint.Protection");
                if (field.Protection != null)
                {
                    NativeArray<ProtectionVolume> volumes = field.Protection.CopyForJob(scope,
                        bounds.IsValid ? bounds : new Aabb(new float3(float.MinValue), new float3(float.MaxValue)), out _protectionCount);
                    if (_protectionCount > 0)
                    {
                        _scope.Free(ref _protection);
                        _protection = scope.AllocateArray<ProtectionVolume>(_protectionCount, Allocator.Persistent, "RulePaint.Protection");
                        NativeArray<ProtectionVolume>.Copy(volumes, _protection, _protectionCount);
                    }

                    scope.Free(ref volumes);
                }
                ScheduleNext();
            }
        }

        /// <summary>Rules applied.</summary>
        public int RuleCount { get; }

        /// <summary>Surface bricks inside the area.</summary>
        public int TotalBricks { get; }

        /// <summary>Bricks evaluated so far.</summary>
        public int ProcessedBricks { get; private set; }

        /// <summary>Progress 0 to 1.</summary>
        public float Progress => TotalBricks == 0 ? 1f : ProcessedBricks / (float)TotalBricks;

        /// <summary>True when every batch was written (or the operation was cancelled).</summary>
        public bool IsDone => !_scheduled;

        /// <summary>True if <see cref="Cancel"/> stopped the operation (batches already written stay).</summary>
        public bool Cancelled => _cancelled;

        /// <summary>Totals so far (voxels changed, bricks written, time).</summary>
        public FieldOpResult Result => _result;

        /// <summary>Seconds since the operation started.</summary>
        public double ElapsedSeconds => _stopwatch.Elapsed.TotalSeconds;

        /// <summary>Stops after the running batch (which is still written, so the log stays complete).</summary>
        public void Cancel() => _cancelled = true;

        /// <summary>
        /// Writes the running batch if it has finished and schedules the next one. Returns true when the operation is done.
        /// Commits the edits of each written batch.
        /// </summary>
        public bool Step()
        {
            if (!_scheduled)
            {
                return true;
            }

            if (!_handle.IsCompleted)
            {
                return false;
            }

            WriteBatch();
            ScheduleNext();
            return !_scheduled;
        }

        /// <summary>Runs every remaining batch now.</summary>
        public void Complete()
        {
            while (_scheduled)
            {
                _handle.Complete();
                Step();
            }
        }

        private void CollectBricks()
        {
            FieldSnapshot snapshot = _field.Snapshot;
            Aabb bounds = _area.Bounds;
            float brickWorld = _field.BrickSize * _field.VoxelSize;
            using (var all = new NativeList<int3>(4096, Allocator.Temp))
            {
                _field.GetBrickCoords(all);
                for (int i = 0; i < all.Length; i++)
                {
                    int3 brick = all[i];
                    if (!snapshot.TryGetRecord(brick, out BrickRecord record) || record.Distances == IntPtr.Zero)
                    {
                        continue;
                    }

                    if (_extent.IsCreated && !_extent.ContainsBrick(brick))
                    {
                        continue;
                    }

                    if (_area.Kind != RuleAreaKind.World)
                    {
                        var lo = (float3)brick * brickWorld;
                        if (!bounds.Intersects(new Aabb(lo - _field.VoxelSize, lo + brickWorld + _field.VoxelSize)))
                        {
                            continue;
                        }
                    }

                    _bricks.Add(brick);
                }
            }

            // Stable order (sorted by z, x, y) keeps results and logs deterministic.
            _bricks.Sort(new BrickOrder());
        }

        private void ScheduleNext()
        {
            if (_cancelled || _next >= _bricks.Length || RuleCount == 0)
            {
                _scheduled = false;
                _result.Milliseconds = _stopwatch.Elapsed.TotalMilliseconds;
                return;
            }

            _batchStart = _next;
            _batchCount = math.min(RulePaintRunner.BatchBricks, _bricks.Length - _next);
            _next += _batchCount;
            bool useExtent = _extent.IsCreated;
            _handle = new RulePaintJob
            {
                Snapshot = _field.Snapshot,
                Dense = _field.DenseBrickBounds,
                Tiles = useExtent ? _extent.Tiles : _noTiles,
                TileBricks = useExtent ? _extent.TileBricks : 1,
                UseExtent = useExtent,
                Bricks = _bricks.AsArray().GetSubArray(_batchStart, _batchCount),
                Rules = _rules,
                RuleCount = RuleCount,
                UsesEnclosure = _usesEnclosure,
                LowestEnclosure = _lowestEnclosure,
                Area = _area,
                Settings = _settings,
                Output = _output,
                Changed = _changed,
                Encode = _log != null,
                Encoded = _encoded,
                EncodedLength = _encodedLength,
                SlotBytes = _slotBytes,
                Protection = _protection,
                ProtectionCount = _protectionCount,
            }.Schedule(_batchCount, 2);
            _scheduled = true;
        }

        private void WriteBatch()
        {
            _handle.Complete();
            int volume = _field.BrickVolume;
            var basePtr = (Voxel*)_output.GetUnsafeReadOnlyPtr();
            int written = 0;
            for (int i = 0; i < _batchCount; i++)
            {
                if (_changed[i] == 0)
                {
                    continue;
                }

                int3 brick = _bricks[_batchStart + i];
                _result.VoxelsChanged += _changed[i];
                _log?.Add(brick, (byte*)_encoded.GetUnsafeReadOnlyPtr() + (long)i * _slotBytes, _encodedLength[i]);
                _recorder?.BeforeBrickWrite(_field, brick);
                _field.WriteBrick(brick, basePtr + (long)i * volume);
                written++;
            }

            _result.BricksVisited += _batchCount;
            _result.BricksWritten += written;
            ProcessedBricks += _batchCount;
            if (written > 0)
            {
                _field.CommitEdits();
            }
        }

        /// <summary>Waits for a running batch (without writing it) and frees the buffers.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _handle.Complete();
            _scheduled = false;
            _scope.Free(ref _rules);
            _bricks.Dispose();
            _noTiles.Dispose();
            if (_output.IsCreated)
            {
                _scope.Free(ref _output);
                _scope.Free(ref _changed);
                _scope.Free(ref _protection);
            }

            if (_encoded.IsCreated)
            {
                _scope.Free(ref _encoded);
                _scope.Free(ref _encodedLength);
            }
        }

        private struct BrickOrder : System.Collections.Generic.IComparer<int3>
        {
            public int Compare(int3 a, int3 b)
            {
                int c = a.z.CompareTo(b.z);
                if (c != 0)
                {
                    return c;
                }

                c = a.x.CompareTo(b.x);
                return c != 0 ? c : a.y.CompareTo(b.y);
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct RulePaintJob : IJobParallelFor
        {
            public FieldSnapshot Snapshot;
            public IntAabb Dense;
            [ReadOnly, NativeDisableContainerSafetyRestriction] public NativeParallelHashSet<int2> Tiles;
            public int TileBricks;
            public bool UseExtent;
            [ReadOnly] public NativeArray<int3> Bricks;
            [ReadOnly] public NativeArray<MaterialRuleData> Rules;
            public int RuleCount;
            public bool UsesEnclosure;
            public float LowestEnclosure;
            public RuleArea Area;
            public RulePaintSettings Settings;
            [NativeDisableParallelForRestriction] public NativeArray<Voxel> Output;
            public NativeArray<int> Changed;
            public bool Encode;
            [NativeDisableParallelForRestriction, NativeDisableContainerSafetyRestriction] public NativeArray<byte> Encoded;
            [NativeDisableContainerSafetyRestriction] public NativeArray<int> EncodedLength;
            public int SlotBytes;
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
                float voxelSize = Snapshot.VoxelSize;
                int changed = 0;
                int i = 0;

                byte* slot = Encode ? (byte*)Encoded.GetUnsafePtr() + (long)index * SlotBytes : null;
                int maskBytes = volume >> 3;
                if (Encode)
                {
                    UnsafeUtility.MemClear(slot, maskBytes);
                }

                int length = maskBytes;
                uint runValue = 0;
                int runCount = 0;

                // Enclosure is smooth in space: voxels of one 2³ cell with similar normals share the rays.
                int half = size >> 1;
                int cells = half * half * half;
                float* cellEnclosure = stackalloc float[cells];
                float3* cellNormal = stackalloc float3[cells];
                for (int c = 0; c < cells; c++)
                {
                    cellEnclosure[c] = -1f;
                }

                for (int z = 0; z < size; z++)
                {
                    for (int y = 0; y < size; y++)
                    {
                        for (int x = 0; x < size; x++, i++)
                        {
                            int3 voxel = origin + new int3(x, y, z);
                            Voxel v = reader.Get(voxel);
                            uint bits = v.MaterialBits;
                            float d = v.DistanceVoxels;
                            if (math.abs(d) <= Settings.Band)
                            {
                                float3 p = (float3)voxel * voxelSize;
                                float areaWeight = Area.Weight(p);
                                if (areaWeight > 0f && !(ProtectionCount > 0 && ProtectionVolume.AnyContains(Protection, ProtectionCount, p)))
                                {
                                    bits = Paint(voxel, p, d, bits, areaWeight, ref reader, cellEnclosure + ((x >> 1) + ((y >> 1) + (z >> 1) * half) * half), cellNormal + ((x >> 1) + ((y >> 1) + (z >> 1) * half) * half));
                                }
                            }

                            if (bits != v.MaterialBits)
                            {
                                changed++;
                                if (Encode)
                                {
                                    slot[i >> 3] |= (byte)(1 << (i & 7));
                                    uint before = v.MaterialBits;
                                    if (runCount > 0 && (before != runValue || runCount == ushort.MaxValue))
                                    {
                                        WriteRun(slot, ref length, runCount, runValue);
                                        runCount = 0;
                                    }

                                    runValue = before;
                                    runCount++;
                                }
                            }

                            Output[start + i] = Voxel.FromBits(v.Distance, bits);
                        }
                    }
                }

                if (Encode)
                {
                    if (runCount > 0)
                    {
                        WriteRun(slot, ref length, runCount, runValue);
                    }

                    EncodedLength[index] = changed > 0 ? length : 0;
                }

                Changed[index] = changed;
            }

            private static void WriteRun(byte* slot, ref int length, int count, uint value)
            {
                *(ushort*)(slot + length) = (ushort)count;
                *(uint*)(slot + length + 2) = value;
                length += 6;
            }

            private uint Paint(int3 voxel, float3 p, float d, uint bits, float areaWeight, ref SamplerReader reader, float* cellEnclosure, float3* cellNormal)
            {
                SurfaceMetrics metrics = SurfaceMetrics.Measure(voxel, Snapshot.VoxelSize, ref reader);
                float enclosure = -1f;
                for (int r = 0; r < RuleCount; r++)
                {
                    MaterialRuleData rule = Rules[r];
                    float w = rule.Opacity * areaWeight * rule.Slope.Weight(metrics.Slope) * rule.Altitude.Weight(metrics.Altitude) *
                              rule.Curvature.Weight(metrics.Curvature) * rule.MaskWeight(p);
                    if (w <= 0f)
                    {
                        continue;
                    }

                    w *= rule.NoiseWeight(p);
                    if (w > 0f && rule.UsesEnclosure)
                    {
                        // The rays are the costly part: cast them once per voxel, and only when a rule still needs them.
                        if (enclosure < 0f)
                        {
                            if (*cellEnclosure >= 0f && math.dot(*cellNormal, metrics.Normal) > 0.8f)
                            {
                                enclosure = *cellEnclosure;
                            }
                            else
                            {
                                enclosure = RulePaintRunner.Enclosure(Snapshot, Dense, Tiles, TileBricks, UseExtent, voxel, metrics.Normal, d, Settings, LowestEnclosure);
                                *cellEnclosure = enclosure;
                                *cellNormal = metrics.Normal;
                            }
                        }

                        w *= rule.Enclosure.Weight(enclosure);
                    }

                    if (w > 0f)
                    {
                        bits = MaterialMix.BlendIn(bits, rule.Material, w);
                    }
                }

                return bits;
            }
        }
    }

    /// <summary>
    /// Previous materials of the voxels a rule-paint application changed (T-40), compact enough to undo a whole world:
    /// per brick a bit mask of changed voxels and run-length coded previous material bits. <see cref="Restore"/> puts them
    /// back; redo re-applies the (deterministic) rules.
    /// </summary>
    public sealed unsafe class MaterialDeltaLog : IDisposable
    {
        private NativeList<int3> _bricks;
        private NativeList<int> _offsets;
        private NativeList<byte> _bytes;

        /// <summary>Creates an empty log.</summary>
        public MaterialDeltaLog()
        {
            _bricks = new NativeList<int3>(1024, Allocator.Persistent);
            _offsets = new NativeList<int>(1024, Allocator.Persistent);
            _bytes = new NativeList<byte>(64 * 1024, Allocator.Persistent);
        }

        /// <summary>Bricks recorded.</summary>
        public int BrickCount => _bricks.Length;

        /// <summary>Bytes held.</summary>
        public long Bytes => _bytes.Length + _bricks.Length * 16L;

        /// <summary>World bounds of the recorded bricks.</summary>
        public Aabb Bounds(TerrainField field)
        {
            Aabb bounds = Aabb.Empty;
            float brick = field.BrickSize * field.VoxelSize;
            for (int i = 0; i < _bricks.Length; i++)
            {
                bounds = bounds.Encapsulate(new Aabb((float3)_bricks[i] * brick, (float3)(_bricks[i] + 1) * brick));
            }

            return bounds;
        }

        internal void Add(int3 brick, byte* data, int length)
        {
            _bricks.Add(brick);
            _offsets.Add(_bytes.Length);
            _bytes.AddRange(data, length);
        }

        /// <summary>Writes the recorded previous materials back (distances stay as they are) and commits the edit.</summary>
        public void Restore(TerrainField field)
        {
            int volume = field.BrickVolume;
            int maskBytes = volume >> 3;
            var buffer = new NativeArray<Voxel>(volume, Allocator.Temp);
            try
            {
                var voxels = (Voxel*)buffer.GetUnsafePtr();
                byte* bytes = (byte*)_bytes.GetUnsafeReadOnlyPtr();
                for (int b = 0; b < _bricks.Length; b++)
                {
                    field.ReadBrick(_bricks[b], buffer);
                    byte* mask = bytes + _offsets[b];
                    byte* run = mask + maskBytes;
                    int left = 0;
                    uint value = 0;
                    for (int i = 0; i < volume; i++)
                    {
                        if ((mask[i >> 3] & (1 << (i & 7))) == 0)
                        {
                            continue;
                        }

                        if (left == 0)
                        {
                            left = *(ushort*)run;
                            value = *(uint*)(run + 2);
                            run += 6;
                        }

                        voxels[i] = Voxel.FromBits(voxels[i].Distance, value);
                        left--;
                    }

                    field.WriteBrick(_bricks[b], buffer);
                }
            }
            finally
            {
                buffer.Dispose();
            }

            field.CommitEdits();
        }

        /// <summary>Frees the log.</summary>
        public void Dispose()
        {
            if (_bricks.IsCreated)
            {
                _bricks.Dispose();
                _offsets.Dispose();
                _bytes.Dispose();
            }
        }
    }
}
