using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>
    /// Arithmetic on voxel material bits (<see cref="Voxel.MaterialBits"/>: MatA, MatB, Blend, Tint) for the paint tools
    /// (T-14, MP-10). A voxel holds two materials with weights 255 - Blend and Blend; operations work on those weights,
    /// keep the two strongest materials (the weakest is dropped, MP-31) and write the stronger one to MatA.
    /// </summary>
    public static unsafe class MaterialMix
    {
        /// <summary>Largest number of distinct materials one <see cref="Relax"/> call considers.</summary>
        public const int MaxCandidates = 16;

        /// <summary>The material with the larger weight (MatA on ties).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static byte Dominant(uint bits)
        {
            uint blend = (bits >> 16) & 0xFF;
            return (byte)(blend > 127 ? (bits >> 8) & 0xFF : bits & 0xFF);
        }

        /// <summary>Weight (0 to 255) of a material in the bits.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int WeightOf(uint bits, byte material)
        {
            byte a = (byte)bits;
            byte b = (byte)(bits >> 8);
            int blend = (int)((bits >> 16) & 0xFF);
            return (a == material ? 255 - blend : 0) + (b == material ? blend : 0);
        }

        /// <summary>True if the material has any weight.</summary>
        public static bool Contains(uint bits, byte material) => WeightOf(bits, material) > 0;

        /// <summary>Material bits from two materials and their weights (any scale); the stronger becomes MatA.</summary>
        public static uint FromWeights(byte m1, float w1, byte m2, float w2, uint tintBits)
        {
            if (m1 == m2 || w2 <= 0f)
            {
                return Single(m1, tintBits);
            }

            if (w1 <= 0f)
            {
                return Single(m2, tintBits);
            }

            if (w2 > w1 || (w2 == w1 && m2 < m1))
            {
                (m1, m2) = (m2, m1);
                (w1, w2) = (w2, w1);
            }

            int blend = (int)math.round(255f * w2 / (w1 + w2));
            if (blend <= 0)
            {
                return Single(m1, tintBits);
            }

            return m1 | ((uint)m2 << 8) | ((uint)blend << 16) | (tintBits & 0xFF000000u);
        }

        /// <summary>One material at full weight, keeping the tint.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Single(byte material, uint tintBits) => material | ((uint)material << 8) | (tintBits & 0xFF000000u);

        /// <summary>
        /// Blends <paramref name="material"/> in by <paramref name="amount"/> (0 to 1): existing weights scale by
        /// 1 - amount, the new material gains amount; the two strongest stay.
        /// </summary>
        public static uint BlendIn(uint bits, byte material, float amount)
        {
            amount = math.saturate(amount);
            byte a = (byte)bits;
            byte b = (byte)(bits >> 8);
            int blend = (int)((bits >> 16) & 0xFF);

            // Integer weights summing to 255. Existing weights round down, so light dabs always make progress.
            int wa = a == material ? 0 : (int)math.floor((255 - blend) * (1f - amount));
            int wb = b == material || b == a ? 0 : (int)math.floor(blend * (1f - amount));
            if (b == a && a != material)
            {
                wa = (int)math.floor(255 * (1f - amount));
            }

            int wm = 255 - wa - wb;
            if (wb > wa)
            {
                (a, b) = (b, a);
                (wa, wb) = (wb, wa);
            }

            // Three candidates: the weakest existing material is dropped.
            return FromWeights(a, wa, material, wm, bits);
        }

        /// <summary>Moves <paramref name="amount"/> of <paramref name="from"/>'s weight to <paramref name="to"/> (Replace).</summary>
        public static uint Transfer(uint bits, byte from, byte to, float amount)
        {
            int w = WeightOf(bits, from);
            if (w == 0 || from == to)
            {
                return bits;
            }

            float moved = w * math.saturate(amount);
            byte a = (byte)bits;
            byte b = (byte)(bits >> 8);
            float wa = 255 - (int)((bits >> 16) & 0xFF);
            float wb = (bits >> 16) & 0xFF;
            if (a == b)
            {
                wa += wb;
                wb = 0f;
            }

            if (a == from)
            {
                wa -= moved;
            }
            else
            {
                wb -= moved;
            }

            // The remaining other material, the reduced source and the target compete for two slots.
            byte other = a == from ? b : a;
            float wOther = a == from ? (a == b ? 0f : wb) : wa;
            float wFrom = a == from ? wa : wb;
            float wTo = moved;
            if (other == to)
            {
                wTo += wOther;
                wOther = 0f;
            }

            if (wOther >= wFrom)
            {
                return FromWeights(to, wTo, other, wOther, bits);
            }

            return FromWeights(to, wTo, from, wFrom, bits);
        }

        /// <summary>
        /// Blend relaxation (Smooth): moves the voxel's weights by <paramref name="amount"/> towards the mean weights of
        /// itself and its neighbours, then keeps the two strongest.
        /// </summary>
        public static uint Relax(uint bits, uint* neighbours, int count, float amount)
        {
            byte* ids = stackalloc byte[MaxCandidates];
            float* mean = stackalloc float[MaxCandidates];
            int n = 0;
            Accumulate(bits, ids, mean, ref n, 1f);
            for (int i = 0; i < count; i++)
            {
                Accumulate(neighbours[i], ids, mean, ref n, 1f);
            }

            float inv = 1f / (count + 1);
            amount = math.saturate(amount);
            byte best1 = 0;
            byte best2 = 0;
            float w1 = -1f;
            float w2 = -1f;
            for (int i = 0; i < n; i++)
            {
                float w = math.lerp(WeightOf(bits, ids[i]), mean[i] * inv, amount);
                if (w > w1 || (w == w1 && ids[i] < best1))
                {
                    best2 = best1;
                    w2 = w1;
                    best1 = ids[i];
                    w1 = w;
                }
                else if (w > w2 || (w == w2 && ids[i] < best2))
                {
                    best2 = ids[i];
                    w2 = w;
                }
            }

            return w2 <= 0f ? Single(best1, bits) : FromWeights(best1, w1, best2, w2, bits);
        }

        private static void Accumulate(uint bits, byte* ids, float* weights, ref int n, float scale)
        {
            byte a = (byte)bits;
            byte b = (byte)(bits >> 8);
            int blend = (int)((bits >> 16) & 0xFF);
            Add(a, (255 - blend) * scale, ids, weights, ref n);
            Add(b, blend * scale, ids, weights, ref n);
        }

        private static void Add(byte id, float weight, byte* ids, float* weights, ref int n)
        {
            if (weight <= 0f)
            {
                return;
            }

            for (int i = 0; i < n; i++)
            {
                if (ids[i] == id)
                {
                    weights[i] += weight;
                    return;
                }
            }

            if (n < MaxCandidates)
            {
                ids[n] = id;
                weights[n] = weight;
                n++;
            }
        }

        /// <summary>
        /// Moves the tint byte towards a target (T13-2 encoding): the signed brightness step moves by
        /// <paramref name="amount"/>, the hue switches to the target's where the amount is at least one half.
        /// </summary>
        public static uint BlendTint(uint bits, byte target, float amount)
        {
            amount = math.saturate(amount);
            byte tint = (byte)(bits >> 24);
            int hue = tint >> 4;
            int brightness = SignedNibble(tint & 15);
            int targetHue = target >> 4;
            int targetBrightness = SignedNibble(target & 15);
            int newBrightness = (int)math.round(math.lerp(brightness, targetBrightness, amount));
            int newHue = amount >= 0.5f ? targetHue : hue;
            uint code = (uint)((newHue << 4) | (newBrightness & 15));
            return (bits & 0x00FFFFFFu) | (code << 24);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int SignedNibble(int value) => value >= 8 ? value - 16 : value;
    }
}
