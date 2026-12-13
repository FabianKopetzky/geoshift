using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>
    /// Helpers of the advanced terraform ops (T-38) that treat the terrain as a height function near its top surface:
    /// the surface height of a voxel column and the weight that confines an op to the voxels around the surface.
    /// </summary>
    public static class SurfaceColumn
    {
        /// <summary>How far above and below a voxel the column search looks, in voxels.</summary>
        public const int SearchVoxels = 12;

        /// <summary>
        /// Height of the highest air-to-solid crossing of the column through voxel (<paramref name="x"/>, <paramref name="z"/>)
        /// between <paramref name="yTop"/> and <paramref name="yBottom"/>, in voxel units (linear interpolation).
        /// </summary>
        /// <returns>False if the column has no such crossing inside the region.</returns>
        public static bool TryHeight(in FieldRegion region, int x, int z, int yTop, int yBottom, out float height)
        {
            yTop = math.min(yTop, region.Max.y);
            yBottom = math.max(yBottom, region.Min.y);
            height = 0f;
            if (yTop <= yBottom)
            {
                return false;
            }

            float above = region.Distance(new int3(x, yTop, z));
            for (int y = yTop - 1; y >= yBottom; y--)
            {
                float below = region.Distance(new int3(x, y, z));
                if (above > 0f && below <= 0f)
                {
                    height = y + (-below) / (above - below);
                    return true;
                }

                above = below;
            }

            return false;
        }

        /// <summary>
        /// True if the surface in the column through (<paramref name="x"/>, <paramref name="z"/>) at height
        /// <paramref name="height"/> (voxels) faces up (normal y above 0.2): slopes, tops and floors, not walls or ceilings.
        /// Distances saturate two voxels from the surface, so the gradient is read at the surface voxel of the column.
        /// </summary>
        public static bool FacesUp(in FieldRegion region, int x, float height, int z)
        {
            float3 g = region.Gradient(new int3(x, (int)math.round(height), z));
            float len = math.length(g);
            return len > 1e-4f && g.y / len > 0.2f;
        }
    }
}
