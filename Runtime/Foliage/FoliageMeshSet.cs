using System;
using System.Collections.Generic;
using UnityEngine;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>One drawable piece of a foliage LOD: a submesh with its material and its transform relative to the prefab root.</summary>
    [Serializable]
    public struct FoliageMeshPart
    {
        /// <summary>The mesh.</summary>
        public Mesh Mesh;

        /// <summary>Submesh index.</summary>
        public int SubMesh;

        /// <summary>Material of the submesh.</summary>
        public Material Material;

        /// <summary>Renderer transform relative to the prefab root.</summary>
        public Matrix4x4 LocalToRoot;
    }

    /// <summary>One LOD level of a foliage prefab.</summary>
    [Serializable]
    public sealed class FoliageLod
    {
        /// <summary>LODGroup screen-relative transition height (the level is used above it); 0 for a prefab without a LODGroup.</summary>
        public float ScreenRelativeHeight;

        /// <summary>Cross-fade width of the LODGroup level.</summary>
        public float FadeTransitionWidth;

        /// <summary>The parts drawn at this level.</summary>
        public List<FoliageMeshPart> Parts = new List<FoliageMeshPart>();
    }

    /// <summary>
    /// Meshes, submeshes, materials and the LOD chain of a foliage prefab, as extracted by
    /// <see cref="FoliageMeshExtractor"/> (FO-01). Colliders and scripts are not part of it.
    /// </summary>
    [Serializable]
    public sealed class FoliageMeshSet
    {
        /// <summary>LOD levels, finest first. A prefab without a LODGroup has one level.</summary>
        public List<FoliageLod> Lods = new List<FoliageLod>();

        /// <summary>Bounds of LOD0 relative to the prefab root.</summary>
        public Bounds Bounds;

        /// <summary>True if the prefab has a LODGroup.</summary>
        public bool HasLodGroup;

        /// <summary>The LODGroup's size relative to the prefab root (screen-height LOD switches, T-24); 0 without a LODGroup.</summary>
        public float LodGroupSize;

        /// <summary>Number of LOD levels.</summary>
        public int LodCount => Lods.Count;

        /// <summary>True if no level has a part.</summary>
        public bool IsEmpty
        {
            get
            {
                foreach (FoliageLod lod in Lods)
                {
                    if (lod.Parts.Count > 0)
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }
}
