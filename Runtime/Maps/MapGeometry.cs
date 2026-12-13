using System.Collections.Generic;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Maps
{
    /// <summary>Polygon helpers for the map's zone overlay.</summary>
    public static class MapGeometry
    {
        /// <summary>
        /// Ear-clipping triangulation of a simple polygon (either winding). Appends triangle corner indices to
        /// <paramref name="indices"/>; returns the number of triangles, or 0 for fewer than three points.
        /// </summary>
        public static int Triangulate(IReadOnlyList<float2> points, List<int> indices)
        {
            int n = points.Count;
            if (n < 3)
            {
                return 0;
            }

            var order = new List<int>(n);
            float area = 0f;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                area += (points[j].x - points[i].x) * (points[j].y + points[i].y);
            }

            bool ccw = area > 0f;
            for (int i = 0; i < n; i++)
            {
                order.Add(ccw ? i : n - 1 - i);
            }

            int added = 0;
            int guard = n * n;
            int at = 0;
            while (order.Count > 3 && guard-- > 0)
            {
                int m = order.Count;
                int i0 = order[(at + m - 1) % m], i1 = order[at % m], i2 = order[(at + 1) % m];
                if (IsEar(points, order, i0, i1, i2))
                {
                    indices.Add(i0);
                    indices.Add(i1);
                    indices.Add(i2);
                    added++;
                    order.RemoveAt(at % m);
                    at = at % order.Count;
                }
                else
                {
                    at = (at + 1) % m;
                }
            }

            if (order.Count == 3)
            {
                indices.Add(order[0]);
                indices.Add(order[1]);
                indices.Add(order[2]);
                added++;
            }

            return added;
        }

        private static bool IsEar(IReadOnlyList<float2> p, List<int> order, int a, int b, int c)
        {
            float2 pa = p[a], pb = p[b], pc = p[c];
            if (Cross(pb - pa, pc - pb) <= 0f)
            {
                return false; // reflex or flat corner
            }

            foreach (int k in order)
            {
                if (k == a || k == b || k == c)
                {
                    continue;
                }

                float2 q = p[k];
                if (Cross(pb - pa, q - pa) >= 0f && Cross(pc - pb, q - pb) >= 0f && Cross(pa - pc, q - pc) >= 0f)
                {
                    return false;
                }
            }

            return true;
        }

        private static float Cross(float2 a, float2 b) => a.x * b.y - a.y * b.x;
    }
}
