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
        private static readonly int LodFadeId = Shader.PropertyToID("_LPW_LodFade");
        private bool _fading;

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

        /// <summary>
        /// Sets the LOD cross-fade of this renderer (T-19): 0 off, f in (0, 1) fading in, -f fading out. A property block
        /// is used only while fading (the renderer then leaves the SRP Batcher for those frames). <paramref name="block"/> is
        /// shared by the layer's renderers (the renderer copies its values), so fading allocates nothing (T-43).
        /// </summary>
        internal void SetLodFade(float fade, MaterialPropertyBlock block)
        {
            if (fade == 0f)
            {
                if (_fading)
                {
                    Renderer.SetPropertyBlock(null);
                    _fading = false;
                }

                return;
            }

            block.SetFloat(LodFadeId, fade);
            Renderer.SetPropertyBlock(block);
            _fading = true;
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
