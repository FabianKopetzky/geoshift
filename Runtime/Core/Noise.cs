using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>Result of a <see cref="Noise.Voronoi"/> query.</summary>
    public struct VoronoiResult
    {
        /// <summary>Distance to the nearest feature point, in cell units.</summary>
        public float F1;

        /// <summary>Distance to the second-nearest feature point, in cell units. Always at least <see cref="F1"/>.</summary>
        public float F2;

        /// <summary>Hash identifying the nearest cell, usable as a random value per Voronoi region.</summary>
        public uint CellHash;
    }

    /// <summary>
    /// Deterministic, seeded 3D noise: gradient (Perlin) noise, fractal sums, ridged noise, Voronoi (cellular) noise
    /// and domain warping. Burst compatible, allocation free.
    /// </summary>
    /// <remarks>
    /// Lattice randomness comes from <see cref="Hash"/> instead of a permutation table, so every function takes a seed
    /// and there is no static data. Only addition, multiplication, floor and square root are used (no trigonometry or
    /// exponentials), so results are reproducible across Mono, IL2CPP and Burst up to floating-point contraction
    /// differences in Burst (below 1e-5, verified by tests).
    /// </remarks>
    public static class Noise
    {
        private const uint OctaveSeedStep = 0x9E3779B9u;

        /// <summary>
        /// Improved Perlin gradient noise. Range is approximately <c>[-1, 1]</c>; the value is exactly 0 at integer lattice points.
        /// </summary>
        /// <param name="p">Sample position. One lattice cell per unit.</param>
        /// <param name="seed">Seed selecting the random gradient field.</param>
        public static float Perlin(float3 p, uint seed)
        {
            float3 cell = math.floor(p);
            float3 f = p - cell;
            int3 i = (int3)cell;
            float3 u = Fade(f);

            float n000 = Gradient(Hash.Hash32(i, seed), f);
            float n100 = Gradient(Hash.Hash32(i + new int3(1, 0, 0), seed), f - new float3(1f, 0f, 0f));
            float n010 = Gradient(Hash.Hash32(i + new int3(0, 1, 0), seed), f - new float3(0f, 1f, 0f));
            float n110 = Gradient(Hash.Hash32(i + new int3(1, 1, 0), seed), f - new float3(1f, 1f, 0f));
            float n001 = Gradient(Hash.Hash32(i + new int3(0, 0, 1), seed), f - new float3(0f, 0f, 1f));
            float n101 = Gradient(Hash.Hash32(i + new int3(1, 0, 1), seed), f - new float3(1f, 0f, 1f));
            float n011 = Gradient(Hash.Hash32(i + new int3(0, 1, 1), seed), f - new float3(0f, 1f, 1f));
            float n111 = Gradient(Hash.Hash32(i + new int3(1, 1, 1), seed), f - new float3(1f, 1f, 1f));

            float x00 = Lerp(n000, n100, u.x);
            float x10 = Lerp(n010, n110, u.x);
            float x01 = Lerp(n001, n101, u.x);
            float x11 = Lerp(n011, n111, u.x);
            float y0 = Lerp(x00, x10, u.y);
            float y1 = Lerp(x01, x11, u.y);
            return Lerp(y0, y1, u.z);
        }

        /// <summary>
        /// Fractal Brownian motion: a sum of <paramref name="octaves"/> Perlin layers, normalised to about <c>[-1, 1]</c>.
        /// </summary>
        /// <param name="p">Sample position.</param>
        /// <param name="seed">Base seed; each octave uses a derived seed.</param>
        /// <param name="octaves">Number of layers (1 or more).</param>
        /// <param name="lacunarity">Frequency multiplier per octave.</param>
        /// <param name="gain">Amplitude multiplier per octave.</param>
        public static float Fbm(float3 p, uint seed, int octaves = 4, float lacunarity = 2f, float gain = 0.5f)
        {
            float sum = 0f;
            float amplitude = 1f;
            float norm = 0f;
            float frequency = 1f;
            for (int o = 0; o < octaves; o++)
            {
                sum += Perlin(p * frequency, seed + (uint)o * OctaveSeedStep) * amplitude;
                norm += amplitude;
                amplitude *= gain;
                frequency *= lacunarity;
            }

            return norm > 0f ? sum / norm : 0f;
        }

        /// <summary>
        /// Ridged multi-octave noise: sharp crests where Perlin noise crosses zero. Range <c>[0, 1]</c>, 1 on ridges.
        /// Good for mountain ridges and rock cracks.
        /// </summary>
        /// <param name="p">Sample position.</param>
        /// <param name="seed">Base seed.</param>
        /// <param name="octaves">Number of layers (1 or more).</param>
        /// <param name="lacunarity">Frequency multiplier per octave.</param>
        /// <param name="gain">Amplitude multiplier per octave.</param>
        public static float Ridged(float3 p, uint seed, int octaves = 4, float lacunarity = 2f, float gain = 0.5f)
        {
            float sum = 0f;
            float amplitude = 1f;
            float norm = 0f;
            float frequency = 1f;
            for (int o = 0; o < octaves; o++)
            {
                float n = 1f - math.abs(Perlin(p * frequency, seed + (uint)o * OctaveSeedStep));
                n = math.saturate(n);
                sum += n * n * amplitude;
                norm += amplitude;
                amplitude *= gain;
                frequency *= lacunarity;
            }

            return norm > 0f ? sum / norm : 0f;
        }

        /// <summary>
        /// Cellular (Worley) noise with one jittered feature point per unit cell. Searches the 27 surrounding cells.
        /// </summary>
        /// <param name="p">Sample position. One cell per unit.</param>
        /// <param name="seed">Seed selecting the feature points.</param>
        /// <param name="jitter">How far feature points may move from the cell center, 0 (regular grid) to 1.</param>
        public static VoronoiResult Voronoi(float3 p, uint seed, float jitter = 1f)
        {
            float3 cellF = math.floor(p);
            int3 cell = (int3)cellF;
            float3 local = p - cellF;

            float d1 = float.MaxValue;
            float d2 = float.MaxValue;
            uint nearest = 0u;
            for (int z = -1; z <= 1; z++)
            {
                for (int y = -1; y <= 1; y++)
                {
                    for (int x = -1; x <= 1; x++)
                    {
                        int3 offset = new int3(x, y, z);
                        uint h = Hash.Hash32(cell + offset, seed);
                        float3 feature = (float3)offset + 0.5f + (FeatureOffset(h) - 0.5f) * jitter;
                        float dsq = math.lengthsq(feature - local);
                        if (dsq < d1)
                        {
                            d2 = d1;
                            d1 = dsq;
                            nearest = h;
                        }
                        else if (dsq < d2)
                        {
                            d2 = dsq;
                        }
                    }
                }
            }

            return new VoronoiResult { F1 = math.sqrt(d1), F2 = math.sqrt(d2), CellHash = nearest };
        }

        /// <summary>
        /// Domain warping: displaces a position by a vector of fractal noise. Feeding the result into another noise
        /// function turns regular blobs into natural, swirled shapes.
        /// </summary>
        /// <param name="p">Position to warp.</param>
        /// <param name="seed">Seed of the displacement field.</param>
        /// <param name="amplitude">Maximum displacement, in the same units as <paramref name="p"/>.</param>
        /// <param name="frequency">Frequency of the displacement field relative to <paramref name="p"/>.</param>
        /// <param name="octaves">Octaves of the displacement noise.</param>
        /// <returns>The displaced position.</returns>
        public static float3 Warp(float3 p, uint seed, float amplitude, float frequency = 1f, int octaves = 2)
        {
            float3 q = p * frequency;
            float3 offset = new float3(
                Fbm(q, seed, octaves),
                Fbm(q + new float3(5.2f, 1.3f, 2.8f), seed + 0x68E31DA4u, octaves),
                Fbm(q + new float3(1.7f, 9.2f, 4.1f), seed + 0xB5297A4Du, octaves));
            return p + offset * amplitude;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float3 FeatureOffset(uint h)
        {
            return new float3(
                Hash.ToFloat01(h),
                Hash.ToFloat01(Hash.Hash32(h ^ 0x68E31DA4u)),
                Hash.ToFloat01(Hash.Hash32(h ^ 0xB5297A4Du)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float3 Fade(float3 t) => t * t * t * (t * (t * 6f - 15f) + 10f);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Lerp(float a, float b, float t) => a + (b - a) * t;

        /// <summary>Dot product with one of the 12 cube-edge gradients of improved Perlin noise (4 duplicated).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Gradient(uint hash, float3 d)
        {
            uint h = hash & 15u;
            float u = h < 8u ? d.x : d.y;
            float v = h < 4u ? d.y : (h == 12u || h == 14u ? d.x : d.z);
            return ((h & 1u) == 0u ? u : -u) + ((h & 2u) == 0u ? v : -v);
        }
    }
}
