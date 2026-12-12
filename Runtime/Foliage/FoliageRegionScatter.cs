using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// The rules of a scatter-by-rules run (FO-14, T-28): filters on top of each type's own, a density multiplier,
    /// noise-based clumping and a seed. The same rules over the same terrain always give the same instances.
    /// </summary>
    [Serializable]
    public sealed class FoliageScatterRules
    {
        /// <summary>Seed: a different seed gives a different but equally dense layout.</summary>
        public int Seed = 1;

        /// <summary>Multiplier on each type's density (sets additionally scale by each type's share).</summary>
        [Min(0f)] public float DensityScale = 1f;

        /// <summary>Allowed slope in degrees (min, max); combined with each type's own range.</summary>
        public Vector2 SlopeRange = new Vector2(0f, 180f);

        /// <summary>Allowed altitude in metres (min, max); combined with each type's own range.</summary>
        public Vector2 AltitudeRange = new Vector2(-10000f, 10000f);

        /// <summary>Palette materials allowed (bit i = entry i); combined with each type's own mask.</summary>
        public uint AllowedMaterials = uint.MaxValue;

        /// <summary>Clumping, 0 (even) to 1 (dense patches with bare ground between).</summary>
        [Range(0f, 1f)] public float Clumping;

        /// <summary>Size of the clumps in metres (the noise wavelength).</summary>
        [Min(0.5f)] public float ClumpSize = 12f;

        /// <summary>The filters of a type combined with these rules (the intersection of both).</summary>
        public FoliageScatterFilter FilterFor(FoliageType type)
        {
            FoliageScatterFilter f = FoliageScatterFilter.For(type);
            f.MinSlope = math.max(f.MinSlope, math.min(SlopeRange.x, SlopeRange.y));
            f.MaxSlope = math.min(f.MaxSlope, math.max(SlopeRange.x, SlopeRange.y));
            f.MinAltitude = math.max(f.MinAltitude, math.min(AltitudeRange.x, AltitudeRange.y));
            f.MaxAltitude = math.min(f.MaxAltitude, math.max(AltitudeRange.x, AltitudeRange.y));
            f.AllowedMaterials &= AllowedMaterials;
            return f;
        }

        /// <summary>The noise seed of the clumps.</summary>
        public uint ClumpSeed => Hash.Hash32(new int2(Seed, 0x0C1A), 0xC1u);
    }

    /// <summary>One block of a region scatter: the half-open box it owns (candidates are kept by their coarse point).</summary>
    public struct FoliageScatterBlock
    {
        /// <summary>Owned box minimum (inclusive).</summary>
        public float3 Min;

        /// <summary>Owned box maximum (exclusive).</summary>
        public float3 Max;
    }

    /// <summary>
    /// Scatter by rules over a region (FO-14, T-28) in parallel blocks. The candidate grid, seeds and thinning are the
    /// same as for painting (<see cref="FoliageScatterJob"/>), so each candidate is fixed by its world cell. Every block
    /// writes its candidates to its own stream index in a fixed order, so the concatenated output does not depend on
    /// thread order. Clumping thins candidates by a noise weight: <see cref="ClumpWeight"/>.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct FoliageRegionScatterJob : IJobParallelFor
    {
        /// <summary>The field.</summary>
        public FieldSnapshot Field;

        /// <summary>The blocks (each owns a half-open box).</summary>
        [ReadOnly] public NativeArray<FoliageScatterBlock> Blocks;

        /// <summary>Target density in instances per square metre of surface.</summary>
        public float Density;

        /// <summary>Seed of the grid (world, type and rules seed).</summary>
        public uint Salt;

        /// <summary>Placement filters.</summary>
        public FoliageScatterFilter Filter;

        /// <summary>The region (volume 0); empty means the blocks alone bound the scatter.</summary>
        public FoliageVolumeSet Region;

        /// <summary>Exclusion volumes.</summary>
        public FoliageVolumeSet Exclusions;

        /// <summary>Clumping amount, 0 to 1.</summary>
        public float Clumping;

        /// <summary>Clump size in metres.</summary>
        public float ClumpSize;

        /// <summary>Clump noise seed.</summary>
        public uint ClumpSeed;

        /// <summary>Output: one stream index per block.</summary>
        [NativeDisableParallelForRestriction] public NativeStream.Writer Output;

        /// <summary>
        /// Share of candidates kept at a point for a clumping amount: smooth noise patches, 1 everywhere without clumping
        /// and 0 to 1 with full clumping.
        /// </summary>
        public static float ClumpWeight(float3 p, float amount, float size, uint seed)
        {
            if (amount <= 0f)
            {
                return 1f;
            }

            float n = Noise.Perlin(p / math.max(size, 0.01f), seed) * 0.5f + 0.5f;
            return 1f - math.saturate(amount) * (1f - math.smoothstep(0.4f, 0.6f, n));
        }

        /// <inheritdoc/>
        public void Execute(int index)
        {
            Output.BeginForEachIndex(index);
            if (Density > 0f)
            {
                var candidates = new NativeList<FoliageCandidate>(256, Allocator.Temp);
                Scatter(Blocks[index], ref candidates);
                for (int i = 0; i < candidates.Length; i++)
                {
                    Output.Write(candidates[i]);
                }

                candidates.Dispose();
            }

            Output.EndForEachIndex();
        }

        private void Scatter(FoliageScatterBlock block, ref NativeList<FoliageCandidate> output)
        {
            float g = FoliageScatterJob.GridSpacing(Density);
            float voxel = Field.VoxelSize;
            var sampler = new FieldSampler(Field);
            var solver = new FoliageLineSolver { Voxel = voxel, Filter = Filter, Exclusions = Exclusions, Region = Region };
            var crossings = new NativeList<int>(1024, Allocator.Temp);
            var columnStart = new NativeList<int2>(1024, Allocator.Temp);
            for (int axis = 0; axis < 3; axis++)
            {
                int u = (axis + 1) % 3, v = (axis + 2) % 3;
                var cmin = (int2)math.floor(new float2(block.Min[u], block.Min[v]) / g);
                var cmax = (int2)math.floor(new float2(block.Max[u], block.Max[v]) / g);
                if ((long)(cmax.x - cmin.x + 1) * (cmax.y - cmin.y + 1) > FoliageScatterJob.MaxCellsPerAxis)
                {
                    break;
                }

                var vmin = (int2)math.floor(new float2(block.Min[u], block.Min[v]) / voxel) - 1;
                var vmax = (int2)math.ceil(new float2(block.Max[u], block.Max[v]) / voxel) + 1;
                int2 vsize = vmax - vmin + 1;
                int k0 = (int)math.floor(block.Min[axis] / voxel) - 1, k1 = (int)math.ceil(block.Max[axis] / voxel) + 1;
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
                        if (p[u] < block.Min[u] || p[u] >= block.Max[u] || p[v] < block.Min[v] || p[v] >= block.Max[v])
                        {
                            continue; // another block owns the line
                        }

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
                            float tc = (k + 0.5f) * voxel;
                            if (tc < block.Min[axis] || tc >= block.Max[axis])
                            {
                                continue; // another block owns the crossing
                            }

                            uint seed = Hash.Hash32(new int4(cu, cv, (int)math.floor(tc / (4f * g)), axis), Salt ^ 0x5EED5EEDu);
                            p[axis] = tc;
                            float weight = ClumpWeight(p, Clumping, ClumpSize, ClumpSeed);
                            if (weight <= 0f || Hash.ToFloat01(Hash.Hash32(seed ^ 0x68E31DA4u)) >= weight)
                            {
                                continue;
                            }

                            lastCell = solver.Solve(ref sampler, p, axis, u, v, k, lastCell, seed, ref output);
                        }
                    }
                }
            }

            crossings.Dispose();
            columnStart.Dispose();
        }
    }

    /// <summary>
    /// Finds the instances of a tile inside volume <see cref="Index"/> of <see cref="Volumes"/> (T-28: clearing under an
    /// exclusion volume, and the replace step of a region scatter), limited to the types in <see cref="TypeMask"/>.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct FoliageVolumeSelectJob : IJob
    {
        /// <summary>The tile's instances.</summary>
        [ReadOnly] public NativeArray<FoliageInstance> Instances;

        /// <summary>The tile's quantiser.</summary>
        public FoliageQuantizer Quantizer;

        /// <summary>The volumes.</summary>
        public FoliageVolumeSet Volumes;

        /// <summary>The volume to test; -1 tests all (inside any).</summary>
        public int Index;

        /// <summary>1 per type ID that may be selected; an empty array means every type.</summary>
        [ReadOnly] public NativeArray<byte> TypeMask;

        /// <summary>Output: indices, ascending.</summary>
        public NativeList<int> Indices;

        /// <inheritdoc/>
        public void Execute()
        {
            for (int i = 0; i < Instances.Length; i++)
            {
                FoliageInstance inst = Instances[i];
                int type = inst.TypeId;
                if (TypeMask.Length > 0 && (type >= TypeMask.Length || TypeMask[type] == 0))
                {
                    continue;
                }

                float3 p = Quantizer.Decode(inst);
                bool inside = Index < 0 ? Volumes.ContainsAny(p) : Volumes.Volumes[Index].WorldBounds.Contains(p) && Volumes.Contains(Index, p);
                if (inside)
                {
                    Indices.Add(i);
                }
            }
        }
    }
}
