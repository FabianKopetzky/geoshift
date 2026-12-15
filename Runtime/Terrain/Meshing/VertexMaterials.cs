using System.Runtime.CompilerServices;

namespace LowPolyWorldbuilder.Terrain.Meshing
{
    /// <summary>
    /// Material bytes of terrain vertices (DECISIONS.md T13-1). A triangle shows two materials: the mesher keeps shared
    /// vertices where all three corners agree, and gives a triangle whose corners differ its own three vertices,
    /// re-expressed in the triangle's two strongest materials. So material indices are constant across every triangle
    /// and only the blend (and the tint) interpolates.
    /// </summary>
    /// <remarks>
    /// Byte layout of <see cref="TerrainVertex.Materials"/>: MatA (low 7 bits) plus <see cref="DominantFlag"/>, MatB,
    /// Blend, Tint. The flag marks triangles whose MatA is their dominant material for the Hard-Edged blend mode; other
    /// triangles have one blend value at all corners, which picks the dominant material directly.
    /// Material indices must be below 128 (the palette uses 0 to 31).
    /// </remarks>
    public static class VertexMaterials
    {
        /// <summary>Set in the MatA byte: this triangle's MatA is its dominant material.</summary>
        public const uint DominantFlag = 0x80;

        /// <summary>Mask of the material and blend bytes (the tint may differ between a triangle's vertices).</summary>
        public const uint SurfaceMask = 0x00FFFFFF;

        /// <summary>
        /// Canonical form of voxel material bits: a single material is written as (A, A, 0) so that equal looking
        /// corners compare equal; a full blend to B becomes (B, B, 0). The tint is kept.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Canonical(uint bits)
        {
            uint a = bits & 0x7F;
            uint b = (bits >> 8) & 0x7F;
            uint blend = (bits >> 16) & 0xFF;
            if (blend == 0 || a == b)
            {
                b = a;
                blend = 0;
            }
            else if (blend == 255)
            {
                a = b;
                blend = 0;
            }

            return a | (b << 8) | (blend << 16) | (bits & 0xFF000000u);
        }

        /// <summary>True if two vertices show the same materials and blend (the tint is ignored).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool SameSurface(uint x, uint y) => ((x ^ y) & SurfaceMask) == 0;

        /// <summary>
        /// Re-expresses the three corners of a triangle in its two strongest materials (summed corner weights; ties go to
        /// the lower index). MatA becomes the dominant material and carries <see cref="DominantFlag"/>. A corner holding
        /// neither material gets blend 0 (the dominant one). Tints are kept per corner.
        /// </summary>
        public static unsafe void MergeTriangle(ref uint a, ref uint b, ref uint c)
        {
            uint* ids = stackalloc uint[6];
            int* weights = stackalloc int[6];
            int count = 0;
            Accumulate(a, ids, weights, ref count);
            Accumulate(b, ids, weights, ref count);
            Accumulate(c, ids, weights, ref count);

            int first = Strongest(ids, weights, count, -1);
            int second = Strongest(ids, weights, count, first);
            uint m1 = ids[first];
            uint m2 = second < 0 ? m1 : ids[second];
            a = Express(a, m1, m2);
            b = Express(b, m1, m2);
            c = Express(c, m1, m2);
        }

        /// <summary>
        /// Like <see cref="MergeTriangle(ref uint, ref uint, ref uint)"/> with the three strongest materials (T-42
        /// follow-up): where three materials meet, every corner keeps its own share instead of the third one snapping to
        /// the dominant material, which drew triangle-shaped seams. <c>Materials</c> keeps MatA (dominant, flagged), MatB
        /// and the weight of MatB; the second word (<see cref="TerrainVertex.Materials2"/>) holds MatC and its weight.
        /// MatA's weight is the rest.
        /// </summary>
        public static unsafe void MergeTriangle(ref uint a, ref uint b, ref uint c, ref uint a2, ref uint b2, ref uint c2)
        {
            uint* ids = stackalloc uint[9];
            int* weights = stackalloc int[9];
            int count = 0;
            Accumulate3(a, a2, ids, weights, ref count);
            Accumulate3(b, b2, ids, weights, ref count);
            Accumulate3(c, c2, ids, weights, ref count);

            int first = Strongest(ids, weights, count, -1);
            int second = Strongest(ids, weights, count, first);
            int third = second < 0 ? -1 : Strongest2(ids, weights, count, first, second);
            uint m1 = ids[first];
            uint m2 = second < 0 ? m1 : ids[second];
            uint m3 = third < 0 ? m1 : ids[third];
            Express3(ref a, ref a2, m1, m2, m3);
            Express3(ref b, ref b2, m1, m2, m3);
            Express3(ref c, ref c2, m1, m2, m3);
        }

        /// <summary>Weight (0 to 255) of a material in a vertex's two material words.</summary>
        public static int WeightOf(uint bits, uint bits2, uint material)
        {
            uint a = bits & 0x7F;
            uint b = (bits >> 8) & 0x7F;
            int wb = (int)((bits >> 16) & 0xFF);
            int wc = (int)((bits2 >> 8) & 0xFF);
            uint c = bits2 & 0x7F;
            int wa = 255 - wb - wc;
            int w = 0;
            if (a == material)
            {
                w += wa;
            }

            if (b == material && b != a)
            {
                w += wb;
            }
            else if (b == material)
            {
                w += wb;
            }

            if (wc > 0 && c == material)
            {
                w += wc;
            }

            return w;
        }

        private static unsafe void Accumulate3(uint bits, uint bits2, uint* ids, int* weights, ref int count)
        {
            int wb = (int)((bits >> 16) & 0xFF);
            int wc = (int)((bits2 >> 8) & 0xFF);
            Add(bits & 0x7F, 255 - wb - wc, ids, weights, ref count);
            Add((bits >> 8) & 0x7F, wb, ids, weights, ref count);
            if (wc > 0)
            {
                Add(bits2 & 0x7F, wc, ids, weights, ref count);
            }
        }

        private static unsafe int Strongest2(uint* ids, int* weights, int count, int exclude1, int exclude2)
        {
            int best = -1;
            for (int i = 0; i < count; i++)
            {
                if (i == exclude1 || i == exclude2 || weights[i] <= 0 || ids[i] == ids[exclude1] || ids[i] == ids[exclude2])
                {
                    continue;
                }

                if (best < 0 || weights[i] > weights[best] || (weights[i] == weights[best] && ids[i] < ids[best]))
                {
                    best = i;
                }
            }

            return best;
        }

        private static void Express3(ref uint bits, ref uint second, uint m1, uint m2, uint m3)
        {
            int w1 = WeightOf(bits, second, m1);
            int w2 = m2 == m1 ? 0 : WeightOf(bits, second, m2);
            int w3 = m3 == m1 || m3 == m2 ? 0 : WeightOf(bits, second, m3);
            int total = w1 + w2 + w3;
            uint b2 = 0, b3 = 0;
            if (total > 0)
            {
                b2 = (uint)((w2 * 255 + total / 2) / total);
                b3 = (uint)((w3 * 255 + total / 2) / total);
                if (b2 + b3 > 255)
                {
                    b3 = 255 - b2;
                }
            }

            second = m3 | (b3 << 8);
            bits = m1 | DominantFlag | (m2 << 8) | (b2 << 16) | (bits & 0xFF000000u);
        }

        /// <summary>Weight (0 to 255) of a material in canonical vertex bits.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int WeightOf(uint bits, uint material)
        {
            uint a = bits & 0x7F;
            uint b = (bits >> 8) & 0x7F;
            int blend = (int)((bits >> 16) & 0xFF);
            int w = 0;
            if (a == material)
            {
                w += 255 - blend;
            }

            if (b == material)
            {
                w += blend;
            }

            return w;
        }

        private static unsafe void Accumulate(uint bits, uint* ids, int* weights, ref int count)
        {
            uint a = bits & 0x7F;
            uint b = (bits >> 8) & 0x7F;
            int blend = (int)((bits >> 16) & 0xFF);
            Add(a, 255 - blend, ids, weights, ref count);
            Add(b, blend, ids, weights, ref count);
        }

        private static unsafe void Add(uint id, int weight, uint* ids, int* weights, ref int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (ids[i] == id)
                {
                    weights[i] += weight;
                    return;
                }
            }

            ids[count] = id;
            weights[count] = weight;
            count++;
        }

        private static unsafe int Strongest(uint* ids, int* weights, int count, int exclude)
        {
            int best = -1;
            for (int i = 0; i < count; i++)
            {
                if (i == exclude || weights[i] <= 0)
                {
                    continue;
                }

                if (best < 0 || weights[i] > weights[best] || (weights[i] == weights[best] && ids[i] < ids[best]))
                {
                    best = i;
                }
            }

            return best < 0 && exclude < 0 ? 0 : best;
        }

        private static uint Express(uint bits, uint m1, uint m2)
        {
            int w1 = WeightOf(bits, m1);
            int w2 = m2 == m1 ? 0 : WeightOf(bits, m2);
            uint blend = w1 + w2 > 0 ? (uint)((w2 * 255 + (w1 + w2) / 2) / (w1 + w2)) : 0u;
            return m1 | DominantFlag | (m2 << 8) | (blend << 16) | (bits & 0xFF000000u);
        }
    }
}
