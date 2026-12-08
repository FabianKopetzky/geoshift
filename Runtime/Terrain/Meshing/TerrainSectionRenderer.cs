using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Terrain.Meshing
{
    /// <summary>
    /// One rendered section of a <see cref="FieldMeshView"/>: a GameObject with a MeshFilter, a MeshRenderer and its own
    /// Mesh. Pooled by the view; created with the host's <see cref="HideFlags"/>.
    /// </summary>
    public sealed class TerrainSectionRenderer
    {
        /// <summary>Creates a renderer under <paramref name="parent"/>.</summary>
        public TerrainSectionRenderer(Transform parent, Material material, HideFlags hideFlags, int layer, ShadowCastingMode shadows)
        {
            GameObject = new GameObject("LPW Section") { hideFlags = hideFlags, layer = layer };
            GameObject.transform.SetParent(parent, false);
            Mesh = new Mesh { name = "LPW Section", hideFlags = hideFlags };
            Mesh.MarkDynamic();
            Filter = GameObject.AddComponent<MeshFilter>();
            Filter.hideFlags = hideFlags;
            Filter.sharedMesh = Mesh;
            Renderer = GameObject.AddComponent<MeshRenderer>();
            Renderer.hideFlags = hideFlags;
            Renderer.sharedMaterial = material;
            Renderer.shadowCastingMode = shadows;
            GameObject.SetActive(false);
        }

        /// <summary>The section's GameObject.</summary>
        public GameObject GameObject { get; }

        /// <summary>The section's mesh (owned by this renderer).</summary>
        public Mesh Mesh { get; }

        /// <summary>The mesh filter.</summary>
        public MeshFilter Filter { get; }

        /// <summary>The mesh renderer.</summary>
        public MeshRenderer Renderer { get; }

        /// <summary>Section coordinate currently shown.</summary>
        public int3 Section { get; private set; }

        /// <summary>Shows a section at a local origin.</summary>
        internal void Show(int3 section, float3 origin)
        {
            Section = section;
            GameObject.transform.localPosition = origin;
            if (!GameObject.activeSelf)
            {
                GameObject.SetActive(true);
            }
        }

        /// <summary>Hides the renderer but keeps its mesh (free it later with <see cref="ClearMesh"/>).</summary>
        internal void Deactivate()
        {
            GameObject.SetActive(false);
        }

        /// <summary>Frees the mesh's data.</summary>
        internal void ClearMesh()
        {
            Mesh.Clear();
        }

        /// <summary>Hides the renderer and clears its mesh (back to the pool).</summary>
        internal void Hide()
        {
            GameObject.SetActive(false);
            Mesh.Clear();
        }

        /// <summary>Destroys the GameObject and the mesh.</summary>
        internal void Destroy()
        {
            DestroyObject(Mesh);
            DestroyObject(GameObject);
        }

        private static void DestroyObject(Object obj)
        {
            if (obj == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Object.Destroy(obj);
            }
            else
            {
                Object.DestroyImmediate(obj);
            }
        }
    }
}
