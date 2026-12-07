using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Morton (Z-order) codes. Interleaving coordinate bits keeps spatially close cells close in memory and in sort order.
    /// Burst compatible.
    /// </summary>
    public static class Morton
    {
        /// <summary>Bits per axis for 3D codes (63 bits used).</summary>
        public const int Bits3 = 21;

        /// <summary>Bias added to signed coordinates for 3D codes. Signed range is <c>[-2^20, 2^20)</c>.</summary>
        public const int Bias3 = 1 << 20;

        /// <summary>Bias added to signed coordinates for 2D codes. Signed range is <c>[-2^31, 2^31)</c>.</summary>
        public const long Bias2 = 1L << 31;

        /// <summary>Interleaves three unsigned 21-bit values (x in bit 0, y in bit 1, z in bit 2).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Encode3(uint3 v) => Spread3(v.x) | (Spread3(v.y) << 1) | (Spread3(v.z) << 2);

        /// <summary>Inverse of <see cref="Encode3(uint3)"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint3 Decode3(ulong code) => new uint3(Compact3(code), Compact3(code >> 1), Compact3(code >> 2));

        /// <summary>Encodes signed coordinates in <c>[-2^20, 2^20)</c> by adding <see cref="Bias3"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong EncodeSigned3(int3 v) => Encode3((uint3)(v + Bias3));

        /// <summary>Inverse of <see cref="EncodeSigned3(int3)"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int3 DecodeSigned3(ulong code) => (int3)Decode3(code) - Bias3;

        /// <summary>Interleaves two unsigned 32-bit values (x in bit 0, y in bit 1).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Encode2(uint2 v) => Spread2(v.x) | (Spread2(v.y) << 1);

        /// <summary>Inverse of <see cref="Encode2(uint2)"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint2 Decode2(ulong code) => new uint2(Compact2(code), Compact2(code >> 1));

        /// <summary>Encodes any signed 2D coordinate by adding <see cref="Bias2"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong EncodeSigned2(int2 v) => Encode2(new uint2((uint)(v.x + Bias2), (uint)(v.y + Bias2)));

        /// <summary>Inverse of <see cref="EncodeSigned2(int2)"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int2 DecodeSigned2(ulong code)
        {
            uint2 u = Decode2(code);
            return new int2((int)(u.x - Bias2), (int)(u.y - Bias2));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong Spread3(uint value)
        {
            ulong x = value & 0x1fffffUL;
            x = (x | (x << 32)) & 0x1f00000000ffffUL;
            x = (x | (x << 16)) & 0x1f0000ff0000ffUL;
            x = (x | (x << 8)) & 0x100f00f00f00f00fUL;
            x = (x | (x << 4)) & 0x10c30c30c30c30c3UL;
            x = (x | (x << 2)) & 0x1249249249249249UL;
            return x;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Compact3(ulong code)
        {
            ulong x = code & 0x1249249249249249UL;
            x = (x | (x >> 2)) & 0x10c30c30c30c30c3UL;
            x = (x | (x >> 4)) & 0x100f00f00f00f00fUL;
            x = (x | (x >> 8)) & 0x1f0000ff0000ffUL;
            x = (x | (x >> 16)) & 0x1f00000000ffffUL;
            x = (x | (x >> 32)) & 0x1fffffUL;
            return (uint)x;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong Spread2(uint value)
        {
            ulong x = value;
            x = (x | (x << 16)) & 0x0000ffff0000ffffUL;
            x = (x | (x << 8)) & 0x00ff00ff00ff00ffUL;
            x = (x | (x << 4)) & 0x0f0f0f0f0f0f0f0fUL;
            x = (x | (x << 2)) & 0x3333333333333333UL;
            x = (x | (x << 1)) & 0x5555555555555555UL;
            return x;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Compact2(ulong code)
        {
            ulong x = code & 0x5555555555555555UL;
            x = (x | (x >> 1)) & 0x3333333333333333UL;
            x = (x | (x >> 2)) & 0x0f0f0f0f0f0f0f0fUL;
            x = (x | (x >> 4)) & 0x00ff00ff00ff00ffUL;
            x = (x | (x >> 8)) & 0x0000ffff0000ffffUL;
            x = (x | (x >> 16)) & 0x00000000ffffffffUL;
            return (uint)x;
        }
    }
}
