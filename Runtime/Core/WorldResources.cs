using UnityEngine;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Central references to shaders, default materials and other assets the tool needs at runtime.
    /// One instance lives at <c>Resources/LowPolyWorldbuilder/WorldResources.asset</c> inside the tool folder,
    /// so references survive the move to a package and are included in player builds.
    /// </summary>
    /// <remarks>Fields are added by later tickets (terrain shader in T-05, palette defaults in T-13, ...).</remarks>
    public sealed class WorldResources : ScriptableObject
    {
        /// <summary>The terrain shader <c>LowPolyWorldbuilder/Terrain</c> (T-05). Referenced here so player builds include it.</summary>
        public Shader TerrainShader;

        /// <summary>
        /// The foliage shader <c>LowPolyWorldbuilder/FoliageLit</c> (T-24): DOTS instancing for the batch renderer group.
        /// Foliage materials are converted to it in memory.
        /// </summary>
        public Shader FoliageShader;

        /// <summary>Loads the shared resources asset. The caller should cache the result; this method does not.</summary>
        /// <returns>The asset, or null if it is missing (an error is logged).</returns>
        public static WorldResources Load()
        {
            var resources = Resources.Load<WorldResources>(PackagePaths.WorldResourcesPath);
            if (resources == null)
            {
                WorldLog.Error(null, "WorldResources asset not found at Resources/" + PackagePaths.WorldResourcesPath +
                                     ". Reimport the Low Poly Worldbuilder folder.");
            }

            return resources;
        }
    }
}
