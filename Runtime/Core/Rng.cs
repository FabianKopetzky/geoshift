using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Seedable PCG32 random number generator (XSH-RR variant, O'Neill 2014). A value type with no allocations,
    /// usable inside Burst jobs. Each (seed, stream) pair gives an independent, reproducible sequence on every platform.
    /// </summary>
    /// <remarks>
    /// All randomness in the tool goes through this type or <see cref="Hash"/> with explicit seeds (NF-Q02).
    /// Do not use <c>System.Random</c> or <c>UnityEngine.Random</c>. Sampling avoids trigonometric functions so
    /// results do not depend on platform math libraries.
    /// </remarks>
    public struct Rng
    {
        private const ulong Multiplier = 6364136223846793005UL;

        private ulong _state;
        private ulong _increment;

        /// <summary>Creates a generator. Matches the reference <c>pcg32_srandom(seed, stream)</c>.</summary>
        /// <param name="seed">Starting state.</param>
        /// <param name="stream">Sequence selector; different streams with the same seed are independent.</param>
        public Rng(ulong seed, ulong stream = 0)
        {
            _state = 0;
            _increment = (stream << 1) | 1UL;
            NextUInt();
            _state += seed;
            NextUInt();
        }

        /// <summary>Creates a generator from a hash of a coordinate, for per-cell randomness.</summary>
        public static Rng FromHash(int3 cell, uint seed) => new Rng(Hash.Hash32(cell, seed), seed);

        /// <summary>Next uniformly distributed 32-bit value.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint NextUInt()
        {
            ulong old = _state;
            _state = old * Multiplier + _increment;
            uint xorShifted = (uint)(((old >> 18) ^ old) >> 27);
            int rotation = (int)(old >> 59);
            return (xorShifted >> rotation) | (xorShifted << ((-rotation) & 31));
        }

        /// <summary>Float in <c>[0, 1)</c> with 24 bits of precision.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float NextFloat() => (NextUInt() >> 8) * (1f / 16777216f);

        /// <summary>Float in <c>[min, max)</c>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float NextFloat(float min, float max) => min + (max - min) * NextFloat();

        /// <summary>Vector with each component in <c>[0, 1)</c>.</summary>
        public float2 NextFloat2() => new float2(NextFloat(), NextFloat());

        /// <summary>Vector with each component in <c>[0, 1)</c>.</summary>
        public float3 NextFloat3() => new float3(NextFloat(), NextFloat(), NextFloat());

        /// <summary>Vector with each component in <c>[min, max)</c>.</summary>
        public float3 NextFloat3(float3 min, float3 max) => min + (max - min) * NextFloat3();

        /// <summary>Integer in <c>[min, maxExclusive)</c> (multiply-shift mapping, bias below 2^-32 per value).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int NextInt(int min, int maxExclusive)
        {
            uint range = (uint)(maxExclusive - min);
            return min + (int)(((ulong)NextUInt() * range) >> 32);
        }

        /// <summary>Fair coin flip.</summary>
        public bool NextBool() => (NextUInt() & 0x80000000u) != 0;

        /// <summary>Uniform point inside the unit sphere (rejection sampling, no trigonometry).</summary>
        public float3 NextInsideUnitSphere()
        {
            while (true)
            {
                float3 p = NextFloat3() * 2f - 1f;
                if (math.lengthsq(p) <= 1f)
                {
                    return p;
                }
            }
        }

        /// <summary>Uniform unit-length direction.</summary>
        public float3 NextDirection()
        {
            while (true)
            {
                float3 p = NextFloat3() * 2f - 1f;
                float lsq = math.lengthsq(p);
                if (lsq > 1e-6f && lsq <= 1f)
                {
                    return p / math.sqrt(lsq);
                }
            }
        }
    }
}
