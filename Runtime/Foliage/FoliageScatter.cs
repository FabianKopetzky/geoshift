using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>A surface point the scatter offers for one foliage instance.</summary>
    public struct FoliageCandidate
    {
        /// <summary>Point on the surface.</summary>
        public float3 Position;

        /// <summary>Unit surface normal (out of the solid).</summary>
        public float3 Normal;

        /// <summary>Seed of the candidate (stable: the same grid cell always gives the same seed).</summary>
        public uint Seed;

        /// <summary>Ground material under the point.</summary>
        public int Material;
    }

    /// <summary>Placement filters of one type for <see cref="FoliageScatterJob"/> (FO-02, FO-10).</summary>
    public struct FoliageScatterFilter
    {
        /// <summary>Smallest slope in degrees (0 = floor, 90 = wall, 180 = ceiling).</summary>
        public float MinSlope;

        /// <summary>Largest slope in degrees.</summary>
        public float MaxSlope;

        /// <summary>Lowest world height.</summary>
        public float MinAltitude;

        /// <summary>Highest world height.</summary>
        public float MaxAltitude;

        /// <summary>One bit per ground material that may carry the type.</summary>
        public uint AllowedMaterials;

        /// <summary>The filters of a foliage type.</summary>
        public static FoliageScatterFilter For(FoliageType type) => new FoliageScatterFilter
        {
            MinSlope = math.min(type.SlopeRange.x, type.SlopeRange.y),
            MaxSlope = math.max(type.SlopeRange.x, type.SlopeRange.y),
            MinAltitude = math.min(type.AltitudeRange.x, type.AltitudeRange.y),
            MaxAltitude = math.max(type.AltitudeRange.x, type.AltitudeRange.y),
            AllowedMaterials = type.AllowedMaterials,
        };

        /// <summary>No filtering.</summary>
        public static FoliageScatterFilter None => new FoliageScatterFilter
        {
            MinSlope = 0f, MaxSlope = 180f, MinAltitude = float.MinValue, MaxAltitude = float.MaxValue, AllowedMaterials = uint.MaxValue,
        };

        /// <summary>True if a surface point passes.</summary>
        public bool Accepts(float3 position, float3 normal, int material)
        {
            float slope = math.degrees(math.acos(math.clamp(normal.y, -1f, 1f)));
            return slope >= MinSlope - 1e-3f && slope <= MaxSlope + 1e-3f && position.y >= MinAltitude && position.y <= MaxAltitude &&
                   (uint)material < 32u && ((AllowedMaterials >> material) & 1u) != 0u;
        }
    }

    /// <summary>
    /// Deterministic candidates for foliage painting (T-25, FO-10) inside a brush, on any surface of the field: floors,
    /// walls and cave ceilings.
    /// </summary>
    /// <remarks>
    /// <para>For each world axis there is a fixed 2D grid in the plane across it. Each cell holds one point, jittered by
    /// <c>Hash(cell, axis, salt)</c>; the salt combines the world seed and the type. The line along the axis through
    /// that point is marched through the field. Every surface crossing inside the brush becomes a candidate if the
    /// surface faces mostly along that axis.</para>
    /// <para>Grid spacing and an acceptance hash of <c>1 / (√3 · |n_axis|)</c> make the density per square metre of
    /// surface equal <see cref="Density"/> at any orientation. Brush strength and falloff thin candidates by a second
    /// hash, so a point is either always or never accepted for the same weight. That makes strokes independent of mouse
    /// speed and repeated passes idempotent. DECISIONS.md T25-1.</para>
    /// </remarks>
    [BurstCompile(CompileSynchronously = true)]
    public struct FoliageScatterJob : IJob
    {
        /// <summary>Oversampling of the per-axis grids (√3: the largest 1 / |n_axis| of a dominant axis).</summary>
        public const float Oversample = 1.7320508f;

        /// <summary>Largest number of grid cells per axis a job visits (guards absurd densities).</summary>
        public const int MaxCellsPerAxis = 4 << 20;

        /// <summary>The field.</summary>
        public FieldSnapshot Field;

        /// <summary>The placed brush.</summary>
        public BrushShape Shape;

        /// <summary>Target density in instances per square metre of surface.</summary>
        public float Density;

        /// <summary>Fraction of the target density (brush strength), 0 to 1.</summary>
        public float Strength;

        /// <summary>Seed of the grid (world seed and type).</summary>
        public uint Salt;

        /// <summary>Placement filters.</summary>
        public FoliageScatterFilter Filter;

        /// <summary>Seeds already placed for this type near the brush: their candidates are skipped before refining.</summary>
        [ReadOnly] public NativeParallelHashSet<uint> ExistingSeeds;

        /// <summary>Exclusion volumes (FO-15): no candidate inside any of them. May be empty, but must be created.</summary>
        public FoliageVolumeSet Exclusions;

        /// <summary>Output, appended in a fixed order (axis, then cell).</summary>
        public NativeList<FoliageCandidate> Candidates;

        /// <summary>Spacing of the per-axis grids for a density.</summary>
        public static float GridSpacing(float density) => math.sqrt(1f / (Oversample * math.max(density, 1e-6f)));

        /// <summary>Radius within which an instance of the same type counts as already there (a quarter grid cell).</summary>
        public static float OccupancyRadius(float density) => 0.25f * GridSpacing(density);

        /// <inheritdoc/>
        public void Execute()
        {
            if (Density <= 0f || Strength <= 0f)
            {
                return;
            }

            Aabb bounds = Shape.WorldBounds;
            float g = GridSpacing(Density);
            float voxel = Field.VoxelSize;
            var sampler = new FieldSampler(Field);
            var solver = new FoliageLineSolver { Voxel = voxel, Filter = Filter, Exclusions = Exclusions };
            float3 centre = Shape.Center;
            float r2 = Shape.BoundingRadius * Shape.BoundingRadius;
            var crossings = new NativeList<int>(1024, Allocator.Temp);
            var columnStart = new NativeList<int2>(1024, Allocator.Temp);
            for (int axis = 0; axis < 3; axis++)
            {
                int u = (axis + 1) % 3, v = (axis + 2) % 3;
                var cmin = (int2)math.floor(new float2(bounds.Min[u], bounds.Min[v]) / g);
                var cmax = (int2)math.floor(new float2(bounds.Max[u], bounds.Max[v]) / g);
                if ((long)(cmax.x - cmin.x + 1) * (cmax.y - cmin.y + 1) > MaxCellsPerAxis)
                {
                    break;
                }

                // Each voxel column a grid line uses is scanned once for sign changes (on first use); the grid lines
                // (many per column at high densities) then only solve the crossings of their nearest column.
                var vmin = (int2)math.floor(new float2(bounds.Min[u], bounds.Min[v]) / voxel) - 1;
                var vmax = (int2)math.ceil(new float2(bounds.Max[u], bounds.Max[v]) / voxel) + 1;
                int2 vsize = vmax - vmin + 1;
                int k0 = (int)math.floor(bounds.Min[axis] / voxel) - 1, k1 = (int)math.ceil(bounds.Max[axis] / voxel) + 1;
                crossings.Clear();
                columnStart.Clear();
                columnStart.Resize(vsize.x * vsize.y, NativeArrayOptions.UninitializedMemory);
                for (int i = 0; i < columnStart.Length; i++)
                {
                    columnStart[i] = new int2(-1, 0);
                }

                for (int cv = cmin.y; cv <= cmax.y; cv++)
                {
                    for (int cu = cmin.x; cu <= cmax.x; cu++)
                    {
                        uint h = Hash.Hash32(new int4(cu, cv, axis, 0x46), Salt);
                        float2 jitter = 0.15f + 0.7f * new float2(Hash.ToFloat01(h), Hash.ToFloat01(Hash.Hash32(h)));
                        float3 p = float3.zero;
                        p[u] = (cu + jitter.x) * g;
                        p[v] = (cv + jitter.y) * g;
                        float du = p[u] - centre[u], dv = p[v] - centre[v];
                        float chord = r2 - du * du - dv * dv;
                        if (chord <= 0f)
                        {
                            continue; // the line misses the brush
                        }

                        float half = math.sqrt(chord);
                        float lo = (centre[axis] - half) / voxel - 1f, hi = (centre[axis] + half) / voxel + 1f;
                        int2 col = (int2)math.round(new float2(p[u], p[v]) / voxel) - vmin;
                        int c = col.y * vsize.x + col.x;
                        int2 range = columnStart[c];
                        if (range.x < 0)
                        {
                            range = FoliageLineSolver.Scan(ref sampler, ref crossings, axis, u, v, col + vmin, k0, k1);
                            columnStart[c] = range;
                        }

                        int lastCell = int.MinValue;
                        for (int i = range.x, end = range.x + range.y; i < end; i++)
                        {
                            int k = crossings[i];
                            if (k < lo || k > hi)
                            {
                                continue;
                            }

                            // Seed, occupancy and thinning from the coarse crossing (deterministic: the column scan does
                            // not depend on the dab), so taken candidates cost no field reads.
                            float tc = (k + 0.5f) * voxel;
                            uint seed = Hash.Hash32(new int4(cu, cv, (int)math.floor(tc / (4f * g)), axis), Salt ^ 0x5EED5EEDu);
                            if (ExistingSeeds.Contains(seed))
                            {
                                continue;
                            }

                            p[axis] = tc;
                            float weight = BrushMath.BrushWeightWorld(p, Shape);
                            if (weight <= 0f || Hash.ToFloat01(Hash.Hash32(seed ^ 0x68E31DA4u)) >= Strength * weight)
                            {
                                continue;
                            }

                            lastCell = solver.Solve(ref sampler, p, axis, u, v, k, lastCell, seed, ref Candidates);
                        }
                    }
                }
            }

            crossings.Dispose();
            columnStart.Dispose();
        }
    }

    /// <summary>
    /// The surface search shared by the brush scatter (<see cref="FoliageScatterJob"/>) and the region scatter
    /// (<see cref="FoliageRegionScatterJob"/>): column scans for sign changes and the exact crossing of a grid line, with
    /// the placement filters, the optional region and the exclusion volumes applied to the final point.
    /// </summary>
    public struct FoliageLineSolver
    {
        /// <summary>Voxel size of the field.</summary>
        public float Voxel;

        /// <summary>Placement filters.</summary>
        public FoliageScatterFilter Filter;

        /// <summary>Exclusion volumes: no candidate inside any of them.</summary>
        public FoliageVolumeSet Exclusions;

        /// <summary>Region: when it holds a volume, candidates must lie inside volume 0. Default (empty) means anywhere.</summary>
        public FoliageVolumeSet Region;

        /// <summary>Sign changes along one voxel column: appended to <paramref name="crossings"/>; returns (start, count).</summary>
        public static int2 Scan(ref FieldSampler sampler, ref NativeList<int> crossings, int axis, int u, int v, int2 column, int k0, int k1)
        {
            int start = crossings.Length;
            int3 c = int3.zero;
            c[u] = column.x;
            c[v] = column.y;
            c[axis] = k0;
            float previous = sampler.Distance(c);
            for (int k = k0 + 1; k <= k1; k++)
            {
                c[axis] = k;
                float d = sampler.Distance(c);
                if (previous > 0f != d > 0f)
                {
                    crossings.Add(k - 1);
                }

                previous = d;
            }

            return new int2(start, crossings.Length - start);
        }

        /// <summary>
        /// Solves the crossing of a grid line near column crossing <paramref name="k"/> and appends a candidate to
        /// <paramref name="output"/> if it passes. Along an axis-aligned line, trilinear interpolation is linear inside each
        /// cell: with the line's bilinear values at the cell layers k - 1 .. k + 2 the crossing is exact.
        /// </summary>
        /// <returns>The cell of the crossing handled (pass it back as <paramref name="lastCell"/> for the same line).</returns>
        public int Solve(ref FieldSampler sampler, float3 p, int axis, int u, int v, int k, int lastCell, uint seed, ref NativeList<FoliageCandidate> output)
        {
            float voxel = Voxel;
            float fu = p[u] / voxel, fv = p[v] / voxel;
            int iu = (int)math.floor(fu), iv = (int)math.floor(fv);
            fu -= iu;
            fv -= iv;
            var layer = new float4(Bilinear(ref sampler, axis, u, v, iu, iv, k - 1, fu, fv), Bilinear(ref sampler, axis, u, v, iu, iv, k, fu, fv),
                Bilinear(ref sampler, axis, u, v, iu, iv, k + 1, fu, fv), Bilinear(ref sampler, axis, u, v, iu, iv, k + 2, fu, fv));

            // The exact line crosses in cell k (layers k, k + 1), or one before or after it.
            int cell;
            float a, b;
            if (layer.y > 0f != layer.z > 0f)
            {
                cell = k;
                a = layer.y;
                b = layer.z;
            }
            else if (layer.x > 0f != layer.y > 0f)
            {
                cell = k - 1;
                a = layer.x;
                b = layer.y;
            }
            else if (layer.z > 0f != layer.w > 0f)
            {
                cell = k + 1;
                a = layer.z;
                b = layer.w;
            }
            else
            {
                return lastCell;
            }

            if (cell <= lastCell)
            {
                return lastCell; // the same crossing, found from the neighbouring voxel
            }

            float s = a / (a - b);
            p[axis] = (cell + s) * voxel;
            float3 normal = CellNormal(ref sampler, axis, u, v, iu, iv, cell, fu, fv, s);
            float3 n = math.abs(normal);
            int dominant = n.x >= n.y && n.x >= n.z ? 0 : n.y >= n.z ? 1 : 2;
            if (dominant != axis || Hash.ToFloat01(seed) >= 1f / (FoliageScatterJob.Oversample * n[axis]))
            {
                return cell;
            }

            Voxel inside = sampler.GetVoxel((int3)math.floor((p - normal * (0.5f * voxel)) / voxel));
            if (Filter.Accepts(p, normal, inside.MatA) && (Region.Count == 0 || Region.Contains(0, p)) && !Exclusions.ContainsAnyNear(p, FoliageOccupancyJob.QuantizationTolerance))
            {
                output.Add(new FoliageCandidate { Position = p, Normal = normal, Seed = seed, Material = inside.MatA });
            }

            return cell;
        }

        private static float Bilinear(ref FieldSampler sampler, int axis, int u, int v, int iu, int iv, int k, float fu, float fv)
        {
            int3 c = int3.zero;
            c[axis] = k;
            c[u] = iu;
            c[v] = iv;
            float d00 = sampler.Distance(c);
            c[u] = iu + 1;
            float d10 = sampler.Distance(c);
            c[v] = iv + 1;
            float d11 = sampler.Distance(c);
            c[u] = iu;
            float d01 = sampler.Distance(c);
            return math.lerp(math.lerp(d00, d10, fu), math.lerp(d01, d11, fu), fv);
        }

        // Unit normal from the trilinear gradient in the crossing cell (out of the solid).
        private static float3 CellNormal(ref FieldSampler sampler, int axis, int u, int v, int iu, int iv, int k, float fu, float fv, float s)
        {
            var corner = new float4x2();
            for (int layer = 0; layer < 2; layer++)
            {
                int3 c = int3.zero;
                c[axis] = k + layer;
                c[u] = iu;
                c[v] = iv;
                float d00 = sampler.Distance(c);
                c[u] = iu + 1;
                float d10 = sampler.Distance(c);
                c[v] = iv + 1;
                float d11 = sampler.Distance(c);
                c[u] = iu;
                float d01 = sampler.Distance(c);
                corner[layer] = new float4(d00, d10, d01, d11);
            }

            float4 m = math.lerp(corner.c0, corner.c1, s); // corners at the crossing's depth: (00, 10, 01, 11)
            float gu = math.lerp(m.y - m.x, m.w - m.z, fv);
            float gv = math.lerp(m.z - m.x, m.w - m.y, fu);
            float4 d = corner.c1 - corner.c0;
            float ga = math.lerp(math.lerp(d.x, d.y, fu), math.lerp(d.z, d.w, fu), fv);
            float3 grad = float3.zero;
            grad[axis] = ga;
            grad[u] = gu;
            grad[v] = gv;
            return math.normalizesafe(grad, new float3(0f, 1f, 0f));
        }
    }

    /// <summary>
    /// Turns accepted candidates into instances of one type: variant by weight, transform from the variant's
    /// variation and the surface normal, ground material. Mirrors <see cref="FoliageType.PickVariant"/>.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct FoliagePlaceJob : IJob
    {
        /// <summary>All candidates.</summary>
        [ReadOnly] public NativeArray<FoliageCandidate> Candidates;

        /// <summary>Indices of the candidates to place.</summary>
        [ReadOnly] public NativeArray<int> Accepted;

        /// <summary>Weight per variant (0 for empty slots).</summary>
        [ReadOnly] public NativeArray<float> VariantWeights;

        /// <summary>Transform variation per variant (overrides applied).</summary>
        [ReadOnly] public NativeArray<TransformVariation> Variations;

        /// <summary>Type ID stored in the instances.</summary>
        public int TypeId;

        /// <summary>Output world positions.</summary>
        public NativeList<float3> Positions;

        /// <summary>Output instances (position fields unset).</summary>
        public NativeList<FoliageInstance> Instances;

        /// <summary>The variant <see cref="FoliageType.PickVariant"/> picks for <paramref name="u"/>.</summary>
        public static int PickVariant(NativeArray<float> weights, float u)
        {
            float total = 0f;
            for (int i = 0; i < weights.Length; i++)
            {
                total += math.max(0f, weights[i]);
            }

            if (total <= 0f)
            {
                return 0;
            }

            float target = u * total;
            int last = 0;
            for (int i = 0; i < weights.Length; i++)
            {
                float w = math.max(0f, weights[i]);
                if (w <= 0f)
                {
                    continue;
                }

                last = i;
                if (target < w)
                {
                    return i;
                }

                target -= w;
            }

            return last;
        }

        /// <inheritdoc/>
        public void Execute()
        {
            for (int i = 0; i < Accepted.Length; i++)
            {
                FoliageCandidate c = Candidates[Accepted[i]];
                int variant = PickVariant(VariantWeights, Hash.ToFloat01(Hash.Hash32(c.Seed ^ 0x9A11u)));
                VariedTransform vt = Variations[variant].Evaluate(c.Seed, c.Normal);
                var instance = new FoliageInstance
                {
                    Rotation = FoliagePacking.PackRotation(vt.Rotation),
                    Seed = c.Seed,
                    PackedNormal = FoliagePacking.PackNormal(c.Normal),
                    TypeVariant = FoliageInstance.MakeTypeVariant(TypeId, variant),
                };
                instance.SetScale(vt.Scale);
                instance.GroundMaterial = c.Material;
                Positions.Add(c.Position + vt.Offset);
                Instances.Add(instance);
            }
        }
    }

    /// <summary>
    /// Keeps the candidates that are not taken yet. A candidate is taken if an instance of the type already carries its
    /// seed (<see cref="ExistingSeeds"/>: exact, whatever offsets moved that instance), or if an instance of the type lies
    /// within <see cref="Radius"/>: one already in the world (<see cref="Existing"/>, for instances placed with other
    /// densities or by other tools) or one accepted earlier in the same job. This makes painting a top-up: repeated
    /// passes find their candidates taken and add nothing.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct FoliageOccupancyJob : IJob
    {
        /// <summary>Positions of existing instances of the type near the brush.</summary>
        [ReadOnly] public NativeArray<float3> Existing;

        /// <summary>Seeds of existing instances of the type near the brush.</summary>
        [ReadOnly] public NativeParallelHashSet<uint> ExistingSeeds;

        /// <summary>Candidates in priority order.</summary>
        [ReadOnly] public NativeArray<FoliageCandidate> Candidates;

        /// <summary>Occupancy radius (at least the type's minimum spacing).</summary>
        public float Radius;

        /// <summary>Output: indices of accepted candidates.</summary>
        public NativeList<int> Accepted;

        /// <summary>
        /// Extra radius around existing instances: their stored positions are quantised (<see cref="FoliageQuantizer"/>,
        /// about 1 cm), so a candidate rejected next to a new instance must stay rejected once that instance is stored.
        /// </summary>
        public const float QuantizationTolerance = 0.02f;

        /// <inheritdoc/>
        public void Execute()
        {
            float r = math.max(Radius, 1e-3f);
            float cell = r + QuantizationTolerance;
            float rExisting2 = cell * cell;
            var cells = new NativeParallelMultiHashMap<int3, float4>(Existing.Length + Candidates.Length + 1, Allocator.Temp);
            for (int i = 0; i < Existing.Length; i++)
            {
                cells.Add((int3)math.floor(Existing[i] / cell), new float4(Existing[i], rExisting2));
            }

            for (int i = 0; i < Candidates.Length; i++)
            {
                float3 p = Candidates[i].Position;
                if (ExistingSeeds.Contains(Candidates[i].Seed) || Occupied(ref cells, p, cell))
                {
                    continue;
                }

                Accepted.Add(i);
                cells.Add((int3)math.floor(p / cell), new float4(p, r * r));
            }

            cells.Dispose();
        }

        // w of each stored point is its blocking radius squared (larger for existing instances).
        private static bool Occupied(ref NativeParallelMultiHashMap<int3, float4> cells, float3 p, float cell)
        {
            int3 c = (int3)math.floor(p / cell);
            for (int z = -1; z <= 1; z++)
            {
                for (int y = -1; y <= 1; y++)
                {
                    for (int x = -1; x <= 1; x++)
                    {
                        if (cells.TryGetFirstValue(c + new int3(x, y, z), out float4 q, out NativeParallelMultiHashMapIterator<int3> it))
                        {
                            do
                            {
                                if (math.distancesq(p, q.xyz) < q.w)
                                {
                                    return true;
                                }
                            }
                            while (cells.TryGetNextValue(out q, ref it));
                        }
                    }
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Finds the instances of a tile a brush operation touches (T-25): inside the brush (weight above zero), of a type in
    /// <see cref="TypeMask"/>, and, when <see cref="Thin"/> is set, kept by a hash of the seed below strength × weight, so
    /// the same strength always picks the same instances.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct FoliageBrushSelectJob : IJob
    {
        /// <summary>The tile's instances.</summary>
        [ReadOnly] public NativeArray<FoliageInstance> Instances;

        /// <summary>The tile's quantiser.</summary>
        public FoliageQuantizer Quantizer;

        /// <summary>The placed brush.</summary>
        public BrushShape Shape;

        /// <summary>1 per type ID that may be touched; an empty array means every type.</summary>
        [ReadOnly] public NativeArray<byte> TypeMask;

        /// <summary>Thin by seed hash (erase, replace, re-randomise) instead of taking every instance inside.</summary>
        public bool Thin;

        /// <summary>Brush strength for thinning.</summary>
        public float Strength;

        /// <summary>Salt of the thinning hash.</summary>
        public uint Salt;

        /// <summary>Output: indices, ascending.</summary>
        public NativeList<int> Indices;

        /// <summary>Output: brush weight per index.</summary>
        public NativeList<float> Weights;

        /// <inheritdoc/>
        public void Execute()
        {
            float r2 = Shape.BoundingRadius * Shape.BoundingRadius;
            for (int i = 0; i < Instances.Length; i++)
            {
                FoliageInstance inst = Instances[i];
                int type = inst.TypeId;
                if (TypeMask.Length > 0 && (type >= TypeMask.Length || TypeMask[type] == 0))
                {
                    continue;
                }

                float3 p = Quantizer.Decode(inst);
                if (math.distancesq(p, Shape.Center) > r2)
                {
                    continue;
                }

                float w = BrushMath.BrushWeightWorld(p, Shape);
                if (w <= 0f || (Thin && Hash.ToFloat01(Hash.Hash32(inst.Seed ^ Salt)) >= Strength * w))
                {
                    continue;
                }

                Indices.Add(i);
                Weights.Add(w);
            }
        }
    }

    /// <summary>Collects positions and seeds of one type's instances inside a box from a tile (for the occupancy check).</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct FoliageGatherJob : IJob
    {
        /// <summary>The tile's instances.</summary>
        [ReadOnly] public NativeArray<FoliageInstance> Instances;

        /// <summary>The tile's quantiser.</summary>
        public FoliageQuantizer Quantizer;

        /// <summary>Box minimum.</summary>
        public float3 Min;

        /// <summary>Box maximum.</summary>
        public float3 Max;

        /// <summary>The type to collect.</summary>
        public int TypeId;

        /// <summary>Output positions (appended).</summary>
        public NativeList<float3> Positions;

        /// <summary>Output seeds (added; needs capacity for every instance of the tile).</summary>
        public NativeParallelHashSet<uint> Seeds;

        /// <inheritdoc/>
        public void Execute()
        {
            for (int i = 0; i < Instances.Length; i++)
            {
                FoliageInstance inst = Instances[i];
                if (inst.TypeId != TypeId)
                {
                    continue;
                }

                float3 p = Quantizer.Decode(inst);
                if (math.all(p >= Min & p <= Max))
                {
                    Positions.Add(p);
                    Seeds.Add(inst.Seed);
                }
            }
        }
    }
}

