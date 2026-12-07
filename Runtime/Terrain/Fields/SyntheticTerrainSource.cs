using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

[assembly: RegisterGenericJobType(typeof(FieldGenerator.ClassifyJob<SyntheticTerrainSource>))]
[assembly: RegisterGenericJobType(typeof(FieldGenerator.FillJob<SyntheticTerrainSource>))]

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>
    /// Synthetic benchmark terrain (T-02): a square world, flat in the west half and noise hills in the east half,
    /// a solid slab down to <see cref="BottomY"/>, and spherical caves under the surface. Deterministic for a seed.
    /// </summary>
    /// <remarks>Owns a native cave list; call <see cref="Dispose"/>. Materials: 1 grass near the surface, 2 rock below, 3 cave walls.</remarks>
    public unsafe struct SyntheticTerrainSource : IFieldSource, IDisposable
    {
        /// <summary>Material index of the top layer.</summary>
        public const byte GrassMaterial = 1;

        /// <summary>Material index below the top layer.</summary>
        public const byte RockMaterial = 2;

        /// <summary>Material index of cave walls.</summary>
        public const byte CaveMaterial = 3;

        /// <summary>Noise seed.</summary>
        public uint Seed;

        /// <summary>Half the world's edge length in metres; the world spans [-HalfExtent, HalfExtent] on X and Z.</summary>
        public float HalfExtent;

        /// <summary>Maximum hill height in metres.</summary>
        public float HillAmplitude;

        /// <summary>Horizontal size of hill features in metres.</summary>
        public float HillWavelength;

        /// <summary>Height of the slab's flat underside in metres.</summary>
        public float BottomY;

        /// <summary>
        /// If true, the terrain is a piece of an endless solid ground (DECISIONS.md T02-4): no air below
        /// <see cref="BottomY"/> and no walls at the world's sides. Generate it into a field whose ground level is
        /// <see cref="GroundBrickY"/> and whose ground material is <see cref="RockMaterial"/>.
        /// </summary>
        public bool SolidGround;

        /// <summary>Height in metres below which <see cref="SolidGround"/> terrain is left to the field's implicit ground.</summary>
        public float GroundY;

        /// <summary>Thickness of the top material layer in metres.</summary>
        public float TopLayerDepth;

        /// <summary>Caves: xyz center and w radius, in metres.</summary>
        [ReadOnly] public NativeArray<float4> Caves;

        /// <summary>Creates the benchmark terrain with caves placed under the surface.</summary>
        /// <param name="seed">Seed for hills and cave placement.</param>
        /// <param name="halfExtent">Half the edge length in metres (2000 for the 4 × 4 km benchmark).</param>
        /// <param name="caveCount">Number of spherical caves.</param>
        /// <param name="allocator">Allocator of the cave list.</param>
        public static SyntheticTerrainSource Create(uint seed, float halfExtent, int caveCount, Allocator allocator)
        {
            var source = new SyntheticTerrainSource
            {
                Seed = seed,
                HalfExtent = halfExtent,
                HillAmplitude = 150f,
                HillWavelength = 600f,
                BottomY = -64f,
                TopLayerDepth = 3f,
                Caves = new NativeArray<float4>(math.max(caveCount, 0), allocator),
            };

            var rng = new Rng(seed, 77);
            for (int i = 0; i < caveCount; i++)
            {
                float x = rng.NextFloat(-halfExtent * 0.9f, halfExtent * 0.9f);
                float z = rng.NextFloat(-halfExtent * 0.9f, halfExtent * 0.9f);
                float radius = rng.NextFloat(8f, 24f);
                float surface = source.Height(new float2(x, z));
                float depth = rng.NextFloat(0.2f, 1.2f) * radius;
                float y = math.max(surface - depth, source.BottomY + radius + 8f);
                source.Caves[i] = new float4(x, y, z, radius);
            }

            return source;
        }

        /// <summary>Ground level (brick Y) to pass to the field for <see cref="SolidGround"/> terrain.</summary>
        public int GroundBrickY(float voxelSize, int brickSize) => (int)math.floor(GroundY / (brickSize * voxelSize));

        /// <summary>Inclusive brick range covering the whole terrain.</summary>
        public IntAabb BrickBounds(float voxelSize, int brickSize)
        {
            float brickWorld = brickSize * voxelSize;
            float pad = (FieldConstants.MaxDistance + 1f) * voxelSize;
            float horizontalPad = SolidGround ? -0.5f * voxelSize : pad;
            var min = new float3(-HalfExtent - horizontalPad, BottomY - pad, -HalfExtent - horizontalPad);
            var max = new float3(HalfExtent + horizontalPad, HillAmplitude + pad, HalfExtent + horizontalPad);
            return new IntAabb((int3)math.floor(min / brickWorld), (int3)math.floor(max / brickWorld));
        }

        /// <summary>Terrain height in metres at a horizontal position (ignores caves).</summary>
        public float Height(float2 xz)
        {
            float mask = math.smoothstep(-200f, 200f, xz.x);
            if (mask <= 0f)
            {
                return 0f;
            }

            float n = Noise.Fbm(new float3(xz.x, 0f, xz.y) * (1f / HillWavelength), Seed, 5) * 0.5f + 0.5f;
            return mask * HillAmplitude * math.saturate(n);
        }

        /// <inheritdoc/>
        public BrickClass Classify(int3 voxelMin, int size, float voxelSize, out Voxel solidValue)
        {
            solidValue = FieldConstants.Solid(RockMaterial);
            float3 min = (float3)voxelMin * voxelSize;
            float3 max = (float3)(voxelMin + size - 1) * voxelSize;
            float band = (FieldConstants.MaxDistance + 0.5f) * voxelSize;

            if (!SolidGround && (min.x > HalfExtent + band || min.z > HalfExtent + band || max.x < -HalfExtent - band ||
                                 max.z < -HalfExtent - band || max.y < BottomY - band))
            {
                return BrickClass.Air;
            }

            // Height range and steepest slope over the brick footprint, one voxel beyond each side.
            int stride = size + 2;
            float* heights = stackalloc float[stride * stride];
            float hMin = float.MaxValue;
            float hMax = float.MinValue;
            for (int z = 0; z < stride; z++)
            {
                for (int x = 0; x < stride; x++)
                {
                    float h = Height(new float2(voxelMin.x + x - 1, voxelMin.z + z - 1) * voxelSize);
                    heights[x + z * stride] = h;
                    hMin = math.min(hMin, h);
                    hMax = math.max(hMax, h);
                }
            }

            float maxStep = 0f;
            for (int z = 0; z < stride - 1; z++)
            {
                for (int x = 0; x < stride - 1; x++)
                {
                    float h = heights[x + z * stride];
                    maxStep = math.max(maxStep, math.abs(heights[x + 1 + z * stride] - h));
                    maxStep = math.max(maxStep, math.abs(heights[x + (z + 1) * stride] - h));
                }
            }

            // The distance is (y - h) / sqrt(1 + |grad h|^2), so the band reaches up to band * sqrt(1 + 2 slope^2) vertically.
            float slope = maxStep / voxelSize;
            float verticalBand = band * math.sqrt(1f + 2f * slope * slope) + voxelSize;
            if (min.y > hMax + verticalBand)
            {
                return BrickClass.Air;
            }

            bool inside = SolidGround || (min.x > -HalfExtent + band && max.x < HalfExtent - band &&
                                          min.z > -HalfExtent + band && max.z < HalfExtent - band && min.y > BottomY + band);
            if (!inside || max.y > hMin - verticalBand)
            {
                return BrickClass.Surface;
            }

            for (int i = 0; i < Caves.Length; i++)
            {
                float4 cave = Caves[i];
                float3 closest = math.clamp(cave.xyz, min, max);
                if (math.distance(closest, cave.xyz) < cave.w + band)
                {
                    return BrickClass.Surface;
                }
            }

            return BrickClass.Solid;
        }

        /// <inheritdoc/>
        public void Fill(int3 voxelMin, int size, float voxelSize, Voxel* output)
        {
            int stride = size + 2;
            float* heights = stackalloc float[stride * stride];
            for (int z = 0; z < stride; z++)
            {
                for (int x = 0; x < stride; x++)
                {
                    heights[x + z * stride] = Height(new float2(voxelMin.x + x - 1, voxelMin.z + z - 1) * voxelSize);
                }
            }

            float3 min = (float3)voxelMin * voxelSize;
            float3 max = (float3)(voxelMin + size - 1) * voxelSize;
            float band = (FieldConstants.MaxDistance + 0.5f) * voxelSize;
            var nearCaves = new FixedList4096Bytes<float4>();
            for (int i = 0; i < Caves.Length && nearCaves.Length < nearCaves.Capacity; i++)
            {
                float4 cave = Caves[i];
                if (math.distance(math.clamp(cave.xyz, min, max), cave.xyz) < cave.w + band)
                {
                    nearCaves.Add(cave);
                }
            }

            float inv2Voxel = 0.5f / voxelSize;
            int index = 0;
            for (int z = 0; z < size; z++)
            {
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        float3 p = (float3)(voxelMin + new int3(x, y, z)) * voxelSize;
                        int hi = (x + 1) + (z + 1) * stride;
                        float h = heights[hi];
                        float gx = (heights[hi + 1] - heights[hi - 1]) * inv2Voxel;
                        float gz = (heights[hi + stride] - heights[hi - stride]) * inv2Voxel;
                        float d = (p.y - h) / math.sqrt(1f + gx * gx + gz * gz);

                        if (!SolidGround)
                        {
                            float edge = math.max(math.abs(p.x), math.abs(p.z)) - HalfExtent;
                            d = math.max(d, edge);
                        }
                        byte material = h - p.y < TopLayerDepth ? GrassMaterial : RockMaterial;

                        for (int c = 0; c < nearCaves.Length; c++)
                        {
                            float4 cave = nearCaves[c];
                            float dc = math.distance(p, cave.xyz) - cave.w;
                            if (-dc > d)
                            {
                                d = -dc;
                            }

                            if (dc < 2f * voxelSize)
                            {
                                material = CaveMaterial;
                            }
                        }

                        if (!SolidGround && p.y < BottomY)
                        {
                            d = FieldConstants.MaxDistance * voxelSize;
                        }

                        output[index++] = Voxel.FromDistance(d / voxelSize, material);
                    }
                }
            }
        }

        /// <summary>Frees the cave list.</summary>
        public void Dispose()
        {
            if (Caves.IsCreated)
            {
                Caves.Dispose();
            }
        }
    }
}
