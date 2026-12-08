using LowPolyWorldbuilder.Terrain.Collision;
using LowPolyWorldbuilder.Terrain.Materials;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>The terrain surface under a raycast hit (TC-32).</summary>
    public readonly struct SurfaceInfo
    {
        internal SurfaceInfo(WorldInstance world, int material, PaletteEntry entry)
        {
            World = world;
            MaterialIndex = material;
            Entry = entry;
        }

        /// <summary>True if the hit was on streamed terrain.</summary>
        public bool IsTerrain => World != null;

        /// <summary>The world whose terrain was hit.</summary>
        public WorldInstance World { get; }

        /// <summary>Palette index of the dominant material of the hit triangle, or -1.</summary>
        public int MaterialIndex { get; }

        /// <summary>The palette entry (null if the world has no palette or the index is outside it).</summary>
        public PaletteEntry Entry { get; }

        /// <summary>The entry's surface type tag (for example "Grass"), or an empty string.</summary>
        public string Tag => Entry != null && Entry.SurfaceTag != null ? Entry.SurfaceTag : string.Empty;
    }

    /// <summary>
    /// Maps a physics hit on terrain to its palette material and surface tag (TC-32), for footsteps, impact effects and
    /// per-surface friction. Uses the dominant material per triangle stored in the bake (blob v2). No allocation.
    /// </summary>
    /// <example><code>
    /// if (Physics.Raycast(foot, Vector3.down, out RaycastHit hit, 2f) &amp;&amp; SurfaceLookup.TryGetSurface(hit, out SurfaceInfo s))
    ///     PlayFootstep(s.Tag);
    /// </code></example>
    public static class SurfaceLookup
    {
        /// <summary>The surface under a hit; <see cref="SurfaceInfo.IsTerrain"/> is false if the collider is not terrain.</summary>
        public static SurfaceInfo GetMaterial(RaycastHit hit)
        {
            TryGetSurface(hit, out SurfaceInfo info);
            return info;
        }

        /// <summary>Looks up the surface under a hit on any loaded world's terrain collider.</summary>
        public static bool TryGetSurface(RaycastHit hit, out SurfaceInfo info)
        {
            info = default;
            Collider collider = hit.collider;
            if (collider == null)
            {
                return false;
            }

            var worlds = WorldManager.Instances;
            for (int i = 0; i < worlds.Count; i++)
            {
                WorldInstance world = worlds[i];
                if (world.CollisionLayer == null || !world.CollisionLayer.TryGetSection(collider, out TerrainSectionCollider section))
                {
                    continue;
                }

                int material = section.MaterialOfTriangle(hit.triangleIndex);
                MaterialPalette palette = world.Asset != null ? world.Asset.Palette : null;
                PaletteEntry entry = palette != null && material >= 0 && material < palette.Count ? palette[material] : null;
                info = new SurfaceInfo(world, material, entry);
                return true;
            }

            return false;
        }
    }
}
