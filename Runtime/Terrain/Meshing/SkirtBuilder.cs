using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Meshing
{
    /// <summary>Lateral faces of a region (chunk borders) that get skirts.</summary>
    [System.Flags]
    public enum SkirtSides
    {
        /// <summary>No skirts.</summary>
        None = 0,

        /// <summary>The face at the region's minimum X.</summary>
        NegativeX = 1,

        /// <summary>The face at the region's maximum X.</summary>
        PositiveX = 2,

        /// <summary>The face at the region's minimum Z.</summary>
        NegativeZ = 4,

        /// <summary>The face at the region's maximum Z.</summary>
        PositiveZ = 8,

        /// <summary>All four lateral faces.</summary>
        All = NegativeX | PositiveX | NegativeZ | PositiveZ,
    }

    /// <summary>
    /// Builds skirts for LOD seams (T-19, TC-11, DECISIONS.md T19-1): every open mesh edge on a lateral border of a
    /// meshed region is extruded into the solid along its vertices' surface normals and flared one cell across the
    /// border. Where a neighbouring chunk is meshed at another LOD, its surface ends a little above or below, and the two
    /// boundaries can leave a narrow slot in plan view (up to one cell of the coarser level): the flared skirts of both
    /// chunks cross below it, so no view direction, not even straight down or along the border, looks through. Inside
    /// the terrain they are hidden. Burst compatible.
    /// </summary>
    public static class SkirtBuilder
    {
        /// <summary>
        /// Appends skirt vertices to <paramref name="vertices"/> and skirt triangles to <paramref name="skirtIndices"/>
        /// (cleared first). Positions are relative to the region origin.
        /// </summary>
        /// <param name="vertices">The region's vertices (skirt vertices are appended).</param>
        /// <param name="indices">The region's triangles.</param>
        /// <param name="cells">Region edge length in cells.</param>
        /// <param name="cellSize">Cell edge length in metres.</param>
        /// <param name="depth">How far skirts reach into the solid, in metres.</param>
        /// <param name="flare">How far each skirt vertex is moved outward across its border, in metres (one cell).</param>
        /// <param name="sides">Which lateral faces get skirts (none where no neighbour can exist).</param>
        /// <param name="skirtIndices">Output triangles.</param>
        public static void Build(NativeList<TerrainVertex> vertices, NativeList<uint> indices, int cells, float cellSize, float depth, float flare,
            SkirtSides sides, NativeList<uint> skirtIndices)
        {
            skirtIndices.Clear();
            int triangles = indices.Length / 3;
            if (triangles == 0 || sides == SkirtSides.None)
            {
                return;
            }

            int vertexCount = vertices.Length;
            int span = cells + 2;
            var cellKey = new NativeArray<int>(vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var plane = new NativeArray<byte>(vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            float inverse = 1f / cellSize;
            for (int i = 0; i < vertexCount; i++)
            {
                var c = (int3)math.floor(vertices[i].Position * inverse);
                cellKey[i] = (c.x + 1) + span * ((c.y + 1) + span * (c.z + 1));
                int flags = 0;
                flags |= c.x <= -1 ? (int)SkirtSides.NegativeX : 0;
                flags |= c.x >= cells - 1 ? (int)SkirtSides.PositiveX : 0;
                flags |= c.z <= -1 ? (int)SkirtSides.NegativeZ : 0;
                flags |= c.z >= cells - 1 ? (int)SkirtSides.PositiveZ : 0;
                plane[i] = (byte)(flags & (int)sides);
            }

            // Count edges by the cells of their ends (material-seam copies share a cell, so they count as one edge).
            var edgeCount = new NativeParallelHashMap<long, int>(triangles * 3, Allocator.Temp);
            for (int t = 0; t < triangles; t++)
            {
                for (int e = 0; e < 3; e++)
                {
                    int a = (int)indices[t * 3 + e];
                    int b = (int)indices[t * 3 + (e + 1) % 3];
                    if ((plane[a] & plane[b]) == 0)
                    {
                        continue;
                    }

                    long key = EdgeKey(cellKey[a], cellKey[b]);
                    edgeCount[key] = edgeCount.TryGetValue(key, out int n) ? n + 1 : 1;
                }
            }

            var skirtVertex = new NativeParallelHashMap<int, int>(64, Allocator.Temp);
            for (int t = 0; t < triangles; t++)
            {
                for (int e = 0; e < 3; e++)
                {
                    int a = (int)indices[t * 3 + e];
                    int b = (int)indices[t * 3 + (e + 1) % 3];
                    if ((plane[a] & plane[b]) == 0 || !edgeCount.TryGetValue(EdgeKey(cellKey[a], cellKey[b]), out int n) || n != 1)
                    {
                        continue;
                    }

                    // The open edge a→b continues across the border as the quad (b, a, a', b'), wound like the surface.
                    int sa = SkirtVertex(a, plane[a], vertices, depth, flare, skirtVertex);
                    int sb = SkirtVertex(b, plane[b], vertices, depth, flare, skirtVertex);
                    skirtIndices.Add((uint)b);
                    skirtIndices.Add((uint)a);
                    skirtIndices.Add((uint)sa);
                    skirtIndices.Add((uint)b);
                    skirtIndices.Add((uint)sa);
                    skirtIndices.Add((uint)sb);
                }
            }

            cellKey.Dispose();
            plane.Dispose();
            edgeCount.Dispose();
            skirtVertex.Dispose();
        }

        private static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        private static int SkirtVertex(int index, byte faces, NativeList<TerrainVertex> vertices, float depth, float flare, NativeParallelHashMap<int, int> map)
        {
            if (map.TryGetValue(index, out int existing))
            {
                return existing;
            }

            // Into the solid along the normal, then exactly one cell outward across each border of the vertex: on a
            // slope the normal alone can lean the skirt away from the border and leave the slot open.
            TerrainVertex v = vertices[index];
            float3 offset = -TerrainVertex.UnpackNormal(v.Normal) * depth;
            if (flare > 0f)
            {
                if ((faces & (int)SkirtSides.NegativeX) != 0) offset.x = -flare;
                if ((faces & (int)SkirtSides.PositiveX) != 0) offset.x = flare;
                if ((faces & (int)SkirtSides.NegativeZ) != 0) offset.z = -flare;
                if ((faces & (int)SkirtSides.PositiveZ) != 0) offset.z = flare;
            }
            v.Position += offset;
            vertices.Add(v);
            map.Add(index, vertices.Length - 1);
            return vertices.Length - 1;
        }
    }
}
