using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// Bit packing of <see cref="FoliageInstance"/> fields: smallest-three rotations in 32 bits, octahedral normals in
    /// 32 bits and logarithmic scales in 8 bits. Pure functions, usable in Burst jobs.
    /// </summary>
    public static class FoliagePacking
    {
        private const float RotationScale = 511f * 1.41421356f; // components of the three smallest lie in [-1/√2, 1/√2]

        /// <summary>Smallest scale <see cref="PackScale"/> can store (2^-4).</summary>
        public const float MinScale = 0.0625f;

        /// <summary>Largest scale <see cref="PackScale"/> can store (2^(127/32), about 15.6).</summary>
        public const float MaxScale = 15.64f;

        /// <summary>Packs a unit quaternion: 2 bits for the largest component's index, 10 bits each for the other three.</summary>
        public static uint PackRotation(quaternion q)
        {
            float4 v = math.normalizesafe(q.value, new float4(0f, 0f, 0f, 1f));
            float4 a = math.abs(v);
            int largest = 0;
            for (int i = 1; i < 4; i++)
            {
                if (a[i] > a[largest])
                {
                    largest = i;
                }
            }

            if (v[largest] < 0f)
            {
                v = -v;
            }

            uint packed = (uint)largest << 30;
            int shift = 20;
            for (int i = 0; i < 4; i++)
            {
                if (i == largest)
                {
                    continue;
                }

                int s = (int)math.round(math.clamp(v[i], -0.70710678f, 0.70710678f) * RotationScale) + 511;
                packed |= (uint)math.clamp(s, 0, 1022) << shift;
                shift -= 10;
            }

            return packed;
        }

        /// <summary>Unpacks <see cref="PackRotation"/>.</summary>
        public static quaternion UnpackRotation(uint packed)
        {
            int largest = (int)(packed >> 30);
            float4 v = float4.zero;
            float sum = 0f;
            int shift = 20;
            for (int i = 0; i < 4; i++)
            {
                if (i == largest)
                {
                    continue;
                }

                float c = ((int)((packed >> shift) & 0x3FF) - 511) / RotationScale;
                v[i] = c;
                sum += c * c;
                shift -= 10;
            }

            v[largest] = math.sqrt(math.max(0f, 1f - sum));
            return new quaternion(math.normalize(v));
        }

        /// <summary>Packs a direction with octahedral encoding, 16 bits per axis.</summary>
        public static uint PackNormal(float3 n)
        {
            n = math.normalizesafe(n, new float3(0f, 1f, 0f));
            float2 p = n.xz / (math.abs(n.x) + math.abs(n.y) + math.abs(n.z));
            if (n.y < 0f)
            {
                p = (1f - math.abs(p.yx)) * math.select(new float2(-1f), new float2(1f), p >= 0f);
            }

            uint x = (uint)math.clamp((int)math.round((p.x * 0.5f + 0.5f) * 65535f), 0, 65535);
            uint z = (uint)math.clamp((int)math.round((p.y * 0.5f + 0.5f) * 65535f), 0, 65535);
            return x | (z << 16);
        }

        /// <summary>Unpacks <see cref="PackNormal"/>.</summary>
        public static float3 UnpackNormal(uint packed)
        {
            float2 p = new float2(packed & 0xFFFF, packed >> 16) / 65535f * 2f - 1f;
            var n = new float3(p.x, 1f - math.abs(p.x) - math.abs(p.y), p.y);
            if (n.y < 0f)
            {
                n.xz = (1f - math.abs(n.zx)) * math.select(new float2(-1f), new float2(1f), n.xz >= 0f);
            }

            return math.normalize(n);
        }

        /// <summary>Packs a scale logarithmically: 2^((b − 128) / 32), steps of 2.2%, clamped to <see cref="MinScale"/> to <see cref="MaxScale"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static byte PackScale(float scale)
        {
            float b = math.log2(math.max(scale, 1e-6f)) * 32f + 128f;
            return (byte)math.clamp((int)math.round(b), 0, 255);
        }

        /// <summary>Unpacks <see cref="PackScale"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float UnpackScale(byte packed) => math.exp2((packed - 128) * (1f / 32f));
    }

    /// <summary>
    /// Maps world positions to the 16-bit positions of <see cref="FoliageInstance"/> for one storage tile or bake
    /// chunk: X and Z over the tile's footprint, Y from a base height in fixed steps (DECISIONS T23-2).
    /// </summary>
    public struct FoliageQuantizer
    {
        /// <summary>Vertical step of authoring tiles: 1/64 m, so a tile covers 1,024 m of height.</summary>
        public const float DefaultStepY = 1f / 64f;

        /// <summary>World position of quantised (0, 0, 0).</summary>
        public float3 Origin;

        /// <summary>Metres per step on X and Z.</summary>
        public float StepXZ;

        /// <summary>Metres per step on Y.</summary>
        public float StepY;

        /// <summary>Creates a quantiser for a square footprint of <paramref name="size"/> metres from <paramref name="origin"/>.</summary>
        public FoliageQuantizer(float3 origin, float size, float stepY = DefaultStepY)
        {
            Origin = origin;
            StepXZ = size / 65535f;
            StepY = stepY;
        }

        /// <summary>Height range covered above <see cref="Origin"/>.y.</summary>
        public float HeightRange => StepY * 65535f;

        /// <summary>Quantises a position (clamped to the range).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int3 Encode(float3 world)
        {
            float3 q = (world - Origin) / new float3(StepXZ, StepY, StepXZ);
            return math.clamp((int3)math.round(q), 0, 65535);
        }

        /// <summary>True if the position lies inside the quantiser's box (up to half a step outside).</summary>
        public bool Contains(float3 world)
        {
            float3 q = (world - Origin) / new float3(StepXZ, StepY, StepXZ);
            return math.all(q >= -0.5f) && math.all(q <= 65535.5f);
        }

        /// <summary>World position of a quantised position.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float3 Decode(int3 quantized) => Origin + (float3)quantized * new float3(StepXZ, StepY, StepXZ);

        /// <summary>World position of an instance.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float3 Decode(in FoliageInstance instance) => Origin + new float3(instance.PositionX, instance.PositionY, instance.PositionZ) * new float3(StepXZ, StepY, StepXZ);
    }
}
