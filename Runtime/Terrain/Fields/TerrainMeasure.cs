using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>
    /// Measurements on the terrain (T-39, ST-24): the surface height of a column, the slope angle at a point and the
    /// distance between two points, as the Measure tool shows them.
    /// </summary>
    public static class TerrainMeasure
    {
        /// <summary>Slope angle in degrees (0 flat, 90 vertical) of a surface with the given normal.</summary>
        public static float SlopeDegrees(float3 normal)
        {
            float3 n = math.normalizesafe(normal, new float3(0f, 1f, 0f));
            return math.degrees(math.acos(math.clamp(n.y, -1f, 1f)));
        }

        /// <summary>Height of the top surface at a world x and z, searching downwards from <paramref name="searchTop"/> metres.</summary>
        /// <returns>False if the column has no surface within <paramref name="searchMetres"/>.</returns>
        public static bool TryHeight(TerrainField field, float2 xz, float searchTop, float searchMetres, out float height)
        {
            // The surface of a column at fractional x and z: interpolate between the four surrounding voxel columns.
            float2 v = xz / field.VoxelSize;
            float2 cell = math.floor(v);
            float2 f = v - cell;
            var c = (int2)cell;
            int search = (int)math.ceil(searchMetres / field.VoxelSize);
            height = 0f;
            float h00, h10, h01, h11;
            if (!TileOperations.TrySurfaceHeight(field, c, searchTop, search, out h00)
                || !TileOperations.TrySurfaceHeight(field, c + new int2(1, 0), searchTop, search, out h10)
                || !TileOperations.TrySurfaceHeight(field, c + new int2(0, 1), searchTop, search, out h01)
                || !TileOperations.TrySurfaceHeight(field, c + new int2(1, 1), searchTop, search, out h11))
            {
                return false;
            }

            height = math.lerp(math.lerp(h00, h10, f.x), math.lerp(h01, h11, f.x), f.y);
            return true;
        }

        /// <summary>Slope angle in degrees of the surface at a world x and z, from the height differences around it (half a metre apart or one voxel).</summary>
        public static bool TrySlope(TerrainField field, float2 xz, float searchTop, float searchMetres, out float degrees)
        {
            float s = math.max(field.VoxelSize, 0.5f);
            degrees = 0f;
            if (!TryHeight(field, xz + new float2(s, 0f), searchTop, searchMetres, out float hx1)
                || !TryHeight(field, xz - new float2(s, 0f), searchTop, searchMetres, out float hx0)
                || !TryHeight(field, xz + new float2(0f, s), searchTop, searchMetres, out float hz1)
                || !TryHeight(field, xz - new float2(0f, s), searchTop, searchMetres, out float hz0))
            {
                return false;
            }

            float2 grad = new float2(hx1 - hx0, hz1 - hz0) / (2f * s);
            degrees = math.degrees(math.atan(math.length(grad)));
            return true;
        }

        /// <summary>Distance between two points: straight, horizontal, height difference and grade (rise over run, in percent).</summary>
        public static void Distance(float3 a, float3 b, out float straight, out float horizontal, out float rise, out float gradePercent)
        {
            float3 d = b - a;
            straight = math.length(d);
            horizontal = math.length(d.xz);
            rise = d.y;
            gradePercent = horizontal > 1e-6f ? 100f * rise / horizontal : (rise == 0f ? 0f : float.PositiveInfinity * math.sign(rise));
        }
    }
}
