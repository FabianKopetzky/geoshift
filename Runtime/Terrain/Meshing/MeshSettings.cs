namespace LowPolyWorldbuilder.Terrain.Meshing
{
    /// <summary>Parameters of <see cref="SurfaceNetsMesher"/>. Blittable; passed into jobs by value.</summary>
    public struct MeshSettings
    {
        /// <summary>Largest jitter offset in voxels at <see cref="Jitter"/> = 1, before the vertex is projected back onto the surface.</summary>
        public const float MaxJitterVoxels = 0.45f;

        /// <summary>
        /// Spatial frequency of the jitter field per voxel. With <see cref="MaxJitterVoxels"/> it keeps the
        /// displacement's slope well below 1, so jitter never folds triangles over.
        /// </summary>
        public const float JitterFrequency = 0.4f;

        /// <summary>
        /// Organic irregularity (TC-05), 0 to 1: moves each vertex along a seeded smooth noise field and projects it
        /// back onto the surface, which breaks the regular grid look. 0 gives plain Surface Nets.
        /// </summary>
        public float Jitter;

        /// <summary>Seed of the jitter. The offset depends only on the seed and the position, so neighbouring regions agree.</summary>
        public uint Seed;

        /// <summary>Level of detail, reserved for T-19. Only 0 (the authored resolution) is supported now.</summary>
        public int Lod;

        /// <summary>
        /// Snaps each vertex to a grid of 1/<see cref="QuantizeSteps"/> voxel inside its cell (0 = off). The bake
        /// (T-16) stores positions as 16-bit values on this grid; snapping in the mesher makes the snapped offset a
        /// function of the cell alone, so vertices on section borders quantise identically in both sections
        /// (DECISIONS.md T16-3). Must be a power of two when set.
        /// </summary>
        public int QuantizeSteps;

        /// <summary>
        /// Chiseled rock facets of the Rocky shading style (off by default). Like the jitter it depends only on the
        /// position and its seed, so neighbouring regions, LOD levels and the bake agree.
        /// </summary>
        public RockFacets Rock;

        /// <summary>Default settings: no jitter, LOD 0.</summary>
        public static MeshSettings Default => new MeshSettings { Jitter = 0f, Seed = 0u, Lod = 0 };
    }
}
