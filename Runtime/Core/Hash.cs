using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Deterministic integer hash functions (xxHash32 mixing for coordinates, lowbias32 for single values).
    /// Results are bit-identical on every platform and scripting backend, and inside Burst jobs.
    /// </summary>
    public static class Hash
    {
        private const uint Prime2 = 2246822519u;
        private const uint Prime3 = 3266489917u;
        private const uint Prime4 = 668265263u;
        private const uint Prime5 = 374761393u;

        /// <summary>Well-mixed hash of one 32-bit value (lowbias32 finalizer).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Hash32(uint x)
        {
            x ^= x >> 16;
            x *= 0x7feb352du;
            x ^= x >> 15;
            x *= 0x846ca68bu;
            x ^= x >> 16;
            return x;
        }

        /// <summary>Hash of a value and a seed.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Hash32(int value, uint seed)
        {
            uint h = seed + Prime5 + 4u;
            h = Round(h, (uint)value);
            return Avalanche(h);
        }

        /// <summary>Hash of a 2D integer coordinate and a seed.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Hash32(int2 v, uint seed)
        {
            uint h = seed + Prime5 + 8u;
            h = Round(h, (uint)v.x);
            h = Round(h, (uint)v.y);
            return Avalanche(h);
        }

        /// <summary>Hash of a 3D integer coordinate and a seed.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Hash32(int3 v, uint seed)
        {
            uint h = seed + Prime5 + 12u;
            h = Round(h, (uint)v.x);
            h = Round(h, (uint)v.y);
            h = Round(h, (uint)v.z);
            return Avalanche(h);
        }

        /// <summary>Hash of a 4D integer coordinate and a seed.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Hash32(int4 v, uint seed)
        {
            uint h = seed + Prime5 + 16u;
            h = Round(h, (uint)v.x);
            h = Round(h, (uint)v.y);
            h = Round(h, (uint)v.z);
            h = Round(h, (uint)v.w);
            return Avalanche(h);
        }

        /// <summary>Combines two hashes into one, order dependent.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Combine(uint a, uint b) => Avalanche(Round(a + Prime5, b));

        /// <summary>Maps a hash to a float in <c>[0, 1)</c> using its top 24 bits.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ToFloat01(uint hash) => (hash >> 8) * (1f / 16777216f);

        /// <summary>Maps a hash to a float in <c>[-1, 1)</c>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ToFloatSigned(uint hash) => ToFloat01(hash) * 2f - 1f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Round(uint h, uint lane)
        {
            h += lane * Prime3;
            return math.rol(h, 17) * Prime4;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Avalanche(uint h)
        {
            h ^= h >> 15;
            h *= Prime2;
            h ^= h >> 13;
            h *= Prime3;
            h ^= h >> 16;
            return h;
        }
    }
}
