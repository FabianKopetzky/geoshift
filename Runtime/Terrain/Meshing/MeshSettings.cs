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

        /// <summary>Default settings: no jitter, LOD 0.</summary>
        public static MeshSettings Default => new MeshSettings { Jitter = 0f, Seed = 0u, Lod = 0 };
    }
}
