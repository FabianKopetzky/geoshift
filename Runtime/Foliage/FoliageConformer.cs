using System;
using System.Collections.Generic;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>Counts of one <see cref="FoliageConformer.Conform"/> call.</summary>
    public struct FoliageConformStats
    {
        /// <summary>Instances inside the bounds whose type follows the terrain.</summary>
        public int Checked;

        /// <summary>Instances still on the surface (at most their normal or ground material refreshed in place).</summary>
        public int Kept;

        /// <summary>Instances moved onto the surface again.</summary>
        public int Moved;

        /// <summary>Instances removed because no surface was near.</summary>
        public int Removed;

        /// <summary>Time of the call in milliseconds.</summary>
        public double Milliseconds;

        /// <summary>Of <see cref="Milliseconds"/>: writing the results into the tiles.</summary>
        public double ApplyMilliseconds;

        /// <inheritdoc/>
        public override string ToString() => $"checked {Checked}, kept {Kept}, moved {Moved}, removed {Removed}, {Milliseconds:0.00} ms (apply {ApplyMilliseconds:0.00} ms)";
    }

    /// <summary>Per-type settings of <see cref="FoliageConformJob"/>.</summary>
    public struct FoliageConformType
    {
        /// <summary>The type follows the terrain.</summary>
        public bool Enabled;

        /// <summary>Search distance along the attachment direction in metres.</summary>
        public float SnapDistance;

        /// <summary>Radius of the nearest-surface search in metres.</summary>
        public float SearchRadius;

        /// <summary>Slope and altitude a new spot must have (materials are not checked; DECISIONS T26-4).</summary>
        public FoliageScatterFilter Filter;
    }

    /// <summary>
    /// Terrain following (T-26, FO-13): after a terrain edit, moves the foliage instances inside the changed bounds back
    /// onto the surface. Per instance, in a Burst job:
    /// <list type="number">
    /// <item>Within a twentieth of a voxel of the surface: kept. Its normal, rotation and ground material are refreshed
    /// when the surface turned or was repainted.</item>
    /// <item>Otherwise the surface is searched along the stored attachment normal, in both directions, up to the type's
    /// <see cref="FoliageType.SnapDistance"/>.</item>
    /// <item>Otherwise the nearest surface point within <see cref="FoliageType.SearchRadius"/> that suits the type's
    /// slope and altitude range is taken.</item>
    /// <item>Otherwise the instance is removed.</item>
    /// </list>
    /// Moved instances turn with the surface as far as their type aligns to it (<see cref="TransformVariation.AlignToNormal"/>);
    /// their yaw, tilt and scale stay. Types with <see cref="FoliageType.FollowTerrain"/> off are left alone.
    /// </summary>
    public sealed class FoliageConformer : IDisposable
    {
        private readonly List<(FoliageTile Tile, int2 Changed, int2 Updated)> _tileRanges = new List<(FoliageTile, int2, int2)>();
        private readonly List<int2> _targets = new List<int2>();
        private NativeList<int> _changed;
        private NativeList<int> _updated;
        private NativeList<FoliageInstance> _updatedValues;
        private NativeList<float3> _positions;
        private NativeList<FoliageInstance> _moved;
        private NativeList<float3> _tilePositions;
        private NativeList<FoliageInstance> _tileInstances;
        private NativeArray<int> _stats;
        private bool _disposed;

        /// <summary>Creates the conformer and its scratch buffers.</summary>
        public FoliageConformer()
        {
            _changed = new NativeList<int>(1024, Allocator.Persistent);
            _updated = new NativeList<int>(1024, Allocator.Persistent);
            _updatedValues = new NativeList<FoliageInstance>(1024, Allocator.Persistent);
            _positions = new NativeList<float3>(1024, Allocator.Persistent);
            _moved = new NativeList<FoliageInstance>(1024, Allocator.Persistent);
            _tilePositions = new NativeList<float3>(1024, Allocator.Persistent);
            _tileInstances = new NativeList<FoliageInstance>(1024, Allocator.Persistent);
            _stats = new NativeArray<int>(4, Allocator.Persistent);
        }

        /// <summary>Counts of the last <see cref="Conform"/>.</summary>
        public FoliageConformStats LastStats { get; private set; }

        /// <summary>
        /// Conforms the instances of <paramref name="grid"/> inside <paramref name="bounds"/> (world space; pass the edit's
        /// changed region, it is widened by one voxel) to <paramref name="field"/>. Pending field edits must be committed.
        /// <paramref name="beforeTileWrite"/>, if set, is called once per tile before it changes (undo).
        /// </summary>
        /// <returns>Instances moved or removed.</returns>
        public int Conform(TerrainField field, FoliageGrid grid, Aabb bounds, Action<FoliageGrid, int2> beforeTileWrite = null)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(FoliageConformer));
            }

            var clock = Stopwatch.StartNew();
            var stats = new FoliageConformStats();
            FoliageTypeTable table = grid.Types;
            if (field == null || table == null || !bounds.IsValid || !BuildTypes(table, out NativeArray<FoliageConformType> types, out NativeArray<float> align))
            {
                LastStats = stats;
                return 0;
            }

            float voxel = field.VoxelSize;
            bounds = new Aabb(bounds.Min - voxel, bounds.Max + voxel);
            _changed.Clear();
            _updated.Clear();
            _updatedValues.Clear();
            _positions.Clear();
            _moved.Clear();
            _tileRanges.Clear();
            for (int i = 0; i < _stats.Length; i++)
            {
                _stats[i] = 0;
            }

            // Phase 1: every tile is read by the job before any tile changes (moved instances may change tiles).
            int2 tmin = grid.WorldToTile(bounds.Min), tmax = grid.WorldToTile(bounds.Max);
            FieldSnapshot snapshot = field.Snapshot;
            for (int z = tmin.y; z <= tmax.y; z++)
            {
                for (int x = tmin.x; x <= tmax.x; x++)
                {
                    FoliageTile tile = grid.GetTile(new int2(x, z));
                    if (tile == null || tile.Count == 0)
                    {
                        continue;
                    }

                    int start = _changed.Length, updateStart = _updated.Length;
                    new FoliageConformJob
                    {
                        Instances = tile.Instances, Quantizer = tile.Quantizer, Field = snapshot, Min = bounds.Min, Max = bounds.Max, Types = types, Align = align,
                        Updated = _updated, UpdatedValues = _updatedValues, Changed = _changed, Positions = _positions, Moved = _moved, Stats = _stats,
                    }.Run();
                    if (_changed.Length > start || _updated.Length > updateStart)
                    {
                        _tileRanges.Add((tile, new int2(start, _changed.Length - start), new int2(updateStart, _updated.Length - updateStart)));
                    }
                }
            }

            types.Dispose();
            align.Dispose();

            // Phase 2: remove the changed instances from their tiles, then add the moved ones where they now belong.
            double search = clock.Elapsed.TotalMilliseconds;
            foreach ((FoliageTile tile, int2 changed, int2 updated) in _tileRanges)
            {
                beforeTileWrite?.Invoke(grid, tile.Coord);
                tile.SetRange(_updated.AsArray().GetSubArray(updated.x, updated.y), _updatedValues.AsArray().GetSubArray(updated.x, updated.y));
                tile.RemoveRange(_changed.AsArray().GetSubArray(changed.x, changed.y));
                grid.MarkDirty(tile.Coord);
            }

            AddMoved(grid, beforeTileWrite);
            stats.Checked = _stats[0];
            stats.Kept = _stats[1];
            stats.Moved = _stats[2];
            stats.Removed = _stats[3];
            stats.Milliseconds = clock.Elapsed.TotalMilliseconds;
            stats.ApplyMilliseconds = stats.Milliseconds - search;
            LastStats = stats;
            return stats.Moved + stats.Removed;
        }

        private void AddMoved(FoliageGrid grid, Action<FoliageGrid, int2> beforeTileWrite)
        {
            _targets.Clear();
            for (int i = 0; i < _positions.Length; i++)
            {
                int2 t = grid.WorldToTile(_positions[i]);
                if (!_targets.Contains(t))
                {
                    _targets.Add(t);
                }
            }

            foreach (int2 t in _targets)
            {
                _tilePositions.Clear();
                _tileInstances.Clear();
                for (int i = 0; i < _positions.Length; i++)
                {
                    if (grid.WorldToTile(_positions[i]).Equals(t))
                    {
                        _tilePositions.Add(_positions[i]);
                        _tileInstances.Add(_moved[i]);
                    }
                }

                beforeTileWrite?.Invoke(grid, t);
                grid.GetOrCreateTile(t).AddRange(_tilePositions.AsArray(), _tileInstances.AsArray());
                grid.MarkDirty(t);
            }
        }

        // Per type ID: settings; per type ID × variant: alignment. False if no registered type follows the terrain.
        private static bool BuildTypes(FoliageTypeTable table, out NativeArray<FoliageConformType> types, out NativeArray<float> align)
        {
            types = new NativeArray<FoliageConformType>(math.max(1, table.Count), Allocator.TempJob);
            align = new NativeArray<float>(math.max(1, table.Count) * FoliageInstance.MaxVariants, Allocator.TempJob);
            bool any = false;
            for (int id = 0; id < table.Count; id++)
            {
                FoliageType type = table.TypeOf(id);
                if (type == null || !type.FollowTerrain)
                {
                    continue;
                }

                FoliageScatterFilter filter = FoliageScatterFilter.For(type);
                filter.AllowedMaterials = uint.MaxValue;
                types[id] = new FoliageConformType { Enabled = true, SnapDistance = type.SnapDistance, SearchRadius = type.SearchRadius, Filter = filter };
                for (int v = 0; v < FoliageInstance.MaxVariants; v++)
                {
                    align[id * FoliageInstance.MaxVariants + v] = math.saturate(type.VariationFor(v).AlignToNormal);
                }

                any = true;
            }

            if (!any)
            {
                types.Dispose();
                align.Dispose();
            }

            return any;
        }

        /// <summary>Frees the scratch buffers.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _changed.Dispose();
            _updated.Dispose();
            _updatedValues.Dispose();
            _positions.Dispose();
            _moved.Dispose();
            _tilePositions.Dispose();
            _tileInstances.Dispose();
            _stats.Dispose();
        }
    }

    /// <summary>
    /// Conforms one tile's instances inside a box to the field (see <see cref="FoliageConformer"/>). Instances that stay in
    /// the tile's box go to <see cref="Updated"/> (in place); those that leave it or are removed go to <see cref="Changed"/>
    /// (indices ascending), and the leaving ones, with their new world position, to <see cref="Moved"/> and
    /// <see cref="Positions"/>.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct FoliageConformJob : IJob
    {
        /// <summary>Kept when the surface is closer than this share of a voxel.</summary>
        public const float KeepTolerance = 0.05f;

        /// <summary>A kept instance's normal is refreshed when the surface turned by more than this (degrees).</summary>
        public const float NormalTolerance = 2f;

        /// <summary>The tile's instances.</summary>
        [ReadOnly] public NativeArray<FoliageInstance> Instances;

        /// <summary>The tile's quantiser.</summary>
        public FoliageQuantizer Quantizer;

        /// <summary>The edited field.</summary>
        public FieldSnapshot Field;

        /// <summary>Box minimum (world).</summary>
        public float3 Min;

        /// <summary>Box maximum (world).</summary>
        public float3 Max;

        /// <summary>Settings per type ID.</summary>
        [ReadOnly] public NativeArray<FoliageConformType> Types;

        /// <summary>Alignment to the surface per type ID × <see cref="FoliageInstance.MaxVariants"/> + variant.</summary>
        [ReadOnly] public NativeArray<float> Align;

        /// <summary>Output: indices of instances changed in place (ascending).</summary>
        public NativeList<int> Updated;

        /// <summary>Output: their new values (positions quantised for this tile).</summary>
        public NativeList<FoliageInstance> UpdatedValues;

        /// <summary>Output: indices of instances to take out of the tile: removed, or moved out of its box (ascending).</summary>
        public NativeList<int> Changed;

        /// <summary>Output: world positions of the instances moved out of the tile's box.</summary>
        public NativeList<float3> Positions;

        /// <summary>Output: the instances moved out of the tile's box.</summary>
        public NativeList<FoliageInstance> Moved;

        /// <summary>Accumulated counts: checked, kept, moved, removed.</summary>
        public NativeArray<int> Stats;

        /// <inheritdoc/>
        public void Execute()
        {
            var sampler = new FieldSampler(Field);
            float voxel = Field.VoxelSize;
            float cosTolerance = math.cos(math.radians(NormalTolerance));
            for (int i = 0; i < Instances.Length; i++)
            {
                FoliageInstance inst = Instances[i];
                float3 p = Quantizer.Decode(inst);
                int typeId = inst.TypeId;
                if (math.any(p < Min | p > Max) || typeId >= Types.Length || !Types[typeId].Enabled)
                {
                    continue;
                }

                Stats[0]++;
                FoliageConformType type = Types[typeId];
                float3 oldNormal = inst.GetNormal();
                float d = sampler.SampleWorld(p);
                float3 q;
                bool moved = true;
                if (math.abs(d) <= KeepTolerance * voxel)
                {
                    q = p;
                    moved = false;
                }
                else if (!AlongNormal(ref sampler, p, oldNormal, d, type.SnapDistance, voxel, out q) &&
                         !Nearest(ref sampler, p, type.SearchRadius, voxel, type.Filter, out q))
                {
                    Changed.Add(i);
                    Stats[3]++;
                    continue;
                }

                SampleWithGradient(ref sampler, q, voxel, out float3 gradient);
                float3 normal = math.normalizesafe(gradient, oldNormal);
                int material = sampler.GetVoxel((int3)math.floor((q - normal * (0.5f * voxel)) / voxel)).MatA & FoliageInstance.GroundMaterialMask;
                if (!moved && math.dot(normal, oldNormal) >= cosTolerance && material == inst.GroundMaterial)
                {
                    Stats[1]++;
                    continue;
                }

                // Turn with the surface as far as the type aligns to it; yaw, tilt and scale stay.
                float align = Align[typeId * FoliageInstance.MaxVariants + inst.Variant];
                float3 up = new float3(0f, 1f, 0f);
                float3 before = math.normalizesafe(math.lerp(up, oldNormal, align), oldNormal);
                float3 after = math.normalizesafe(math.lerp(up, normal, align), normal);
                quaternion rotation = math.mul(FromTo(before, after), inst.GetRotation());
                inst.Rotation = FoliagePacking.PackRotation(rotation);
                inst.PackedNormal = FoliagePacking.PackNormal(normal);
                inst.GroundMaterial = material;
                Stats[moved ? 2 : 1]++;
                float extent = Quantizer.StepXZ * 65535f;
                float2 local = q.xz - Quantizer.Origin.xz;
                if (Quantizer.Contains(q) && math.all(local < extent))
                {
                    inst.QuantizedPosition = Quantizer.Encode(q);
                    Updated.Add(i);
                    UpdatedValues.Add(inst);
                }
                else
                {
                    Changed.Add(i);
                    Positions.Add(q);
                    Moved.Add(inst);
                }
            }
        }

        // The nearest sign change along ±normal within `snap` (stepping a quarter voxel), refined by bisection.
        private static bool AlongNormal(ref FieldSampler sampler, float3 p, float3 n, float d0, float snap, float voxel, out float3 q)
        {
            q = p;
            if (snap <= 0f || math.lengthsq(n) < 0.5f)
            {
                return false;
            }

            // First guess: one Newton step along the normal (exact for a plane), bracketed by a quarter voxel each way.
            bool inside = d0 <= 0f;
            SampleWithGradient(ref sampler, p, voxel, out float3 g);
            float slope = math.dot(g, n);
            if (math.abs(slope) > 0.2f)
            {
                float guess = -d0 / slope;
                if (math.abs(guess) <= snap)
                {
                    float margin = 0.25f * voxel;
                    float t0 = guess - math.sign(guess) * margin, t1 = guess + math.sign(guess) * margin;
                    if (math.abs(t0) > math.abs(guess) || math.sign(t0) != math.sign(guess))
                    {
                        t0 = 0f; // the guess is within a quarter voxel: bracket from the instance itself
                    }

                    t1 = math.clamp(t1, -snap, snap);
                    float f0 = t0 == 0f ? d0 : sampler.SampleWorld(p + n * t0);
                    float f1 = sampler.SampleWorld(p + n * t1);
                    if (f0 <= 0f == inside && f1 <= 0f != inside)
                    {
                        q = p + n * Solve(ref sampler, p, n, t0, f0, t1, f1, voxel);
                        return true;
                    }
                }
            }

            // Otherwise march outwards in both directions, a quarter voxel at a time.
            float step = 0.25f * voxel;
            int steps = (int)math.ceil(snap / step);
            float before0 = d0, before1 = d0;
            for (int k = 1; k <= steps; k++)
            {
                float t = math.min(k * step, snap), tPrev = math.min((k - 1) * step, snap);
                float up = sampler.SampleWorld(p + n * t);
                if (up <= 0f != inside)
                {
                    q = p + n * Solve(ref sampler, p, n, tPrev, before0, t, up, voxel);
                    return true;
                }

                float down = sampler.SampleWorld(p - n * t);
                if (down <= 0f != inside)
                {
                    q = p + n * Solve(ref sampler, p, n, -tPrev, before1, -t, down, voxel);
                    return true;
                }

                before0 = up;
                before1 = down;
            }

            return false;
        }

        // Root of the distance along p + n·t between t0 and t1 (values f0, f1 of opposite sign): Illinois false position.
        private static float Solve(ref FieldSampler sampler, float3 p, float3 n, float t0, float f0, float t1, float f1, float voxel)
        {
            float t = t1;
            for (int i = 0; i < 10; i++)
            {
                t = t1 - f1 * (t1 - t0) / (f1 - f0);
                float f = sampler.SampleWorld(p + n * t);
                if (math.abs(f) < 1e-4f * voxel)
                {
                    break;
                }

                if (f > 0f == f1 > 0f)
                {
                    f0 *= 0.5f;
                }
                else
                {
                    t0 = t1;
                    f0 = f1;
                }

                t1 = t;
                f1 = f;
            }

            return t;
        }

        // Trilinear distance (metres) and its gradient (dimensionless) at a world position, from the 8 corners of its cell.
        private static float SampleWithGradient(ref FieldSampler sampler, float3 world, float voxel, out float3 gradient)
        {
            float3 position = world / voxel;
            float3 cell = math.floor(position);
            float3 f = position - cell;
            var c = (int3)cell;
            float d000 = sampler.Distance(c), d100 = sampler.Distance(c + new int3(1, 0, 0));
            float d010 = sampler.Distance(c + new int3(0, 1, 0)), d110 = sampler.Distance(c + new int3(1, 1, 0));
            float d001 = sampler.Distance(c + new int3(0, 0, 1)), d101 = sampler.Distance(c + new int3(1, 0, 1));
            float d011 = sampler.Distance(c + new int3(0, 1, 1)), d111 = sampler.Distance(c + new int3(1, 1, 1));
            float x00 = math.lerp(d000, d100, f.x), x10 = math.lerp(d010, d110, f.x), x01 = math.lerp(d001, d101, f.x), x11 = math.lerp(d011, d111, f.x);
            float y0 = math.lerp(x00, x10, f.y), y1 = math.lerp(x01, x11, f.y);
            gradient = new float3(
                math.lerp(math.lerp(d100 - d000, d110 - d010, f.y), math.lerp(d101 - d001, d111 - d011, f.y), f.z),
                math.lerp(x10 - x00, x11 - x01, f.z),
                y1 - y0);
            return math.lerp(y0, y1, f.z) * voxel;
        }

        // The nearest crossing of a voxel edge within `radius` whose normal suits the filter. On voxel edges trilinear
        // interpolation is linear, so the crossing is exact.
        private static bool Nearest(ref FieldSampler sampler, float3 p, float radius, float voxel, in FoliageScatterFilter filter, out float3 q)
        {
            q = p;
            if (radius <= 0f)
            {
                return false;
            }

            var centre = (int3)math.round(p / voxel);
            int r = (int)math.ceil(radius / voxel);
            float best = radius * radius;
            bool found = false;
            for (int z = -r; z <= r; z++)
            {
                for (int y = -r; y <= r; y++)
                {
                    for (int x = -r; x <= r; x++)
                    {
                        int3 v = centre + new int3(x, y, z);
                        float dv = sampler.Distance(v);
                        for (int axis = 0; axis < 3; axis++)
                        {
                            int3 w = v;
                            w[axis]++;
                            float dw = sampler.Distance(w);
                            if (dv > 0f == dw > 0f)
                            {
                                continue;
                            }

                            float3 point = (float3)v * voxel;
                            point[axis] += dv / (dv - dw) * voxel;
                            float dist = math.distancesq(point, p);
                            if (dist >= best)
                            {
                                continue;
                            }

                            SampleWithGradient(ref sampler, point, voxel, out float3 g);
                            float3 normal = math.normalizesafe(g);
                            if (math.lengthsq(normal) < 0.5f || !filter.Accepts(point, normal, 0))
                            {
                                continue;
                            }

                            best = dist;
                            q = point;
                            found = true;
                        }
                    }
                }
            }

            return found;
        }

        // Shortest rotation turning unit vector a onto unit vector b.
        private static quaternion FromTo(float3 a, float3 b)
        {
            float w = 1f + math.dot(a, b);
            if (w < 1e-6f)
            {
                float3 axis = math.abs(a.x) > 0.9f ? new float3(0f, 1f, 0f) : new float3(1f, 0f, 0f);
                return quaternion.AxisAngle(math.normalize(math.cross(a, axis)), math.PI);
            }

            return math.normalize(new quaternion(new float4(math.cross(a, b), w)));
        }
    }
}
