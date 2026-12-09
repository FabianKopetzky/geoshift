using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Terrain.Collision
{
    /// <summary>
    /// One terrain collision section (T-18, TC-30): a GameObject with a <see cref="MeshCollider"/>, its own positions-only
    /// mesh and the dominant palette material of every triangle (surface lookup, TC-32). Pooled by the collision layer.
    /// </summary>
    public sealed class TerrainSectionCollider
    {
        /// <summary>Cooking options used for <c>Physics.BakeMesh</c> and the collider (they must match to reuse the cooked data).</summary>
        /// <remarks>Without mesh cleaning: cleaning may drop triangles and break <c>RaycastHit.triangleIndex</c> → material.</remarks>
        public const MeshColliderCookingOptions CookingOptions = MeshColliderCookingOptions.CookForFasterSimulation | MeshColliderCookingOptions.UseFastMidphase;

        /// <summary>Creates a collider under <paramref name="parent"/> (inactive until shown).</summary>
        public TerrainSectionCollider(Transform parent, int layer, string tag, HideFlags hideFlags = HideFlags.None)
        {
            GameObject = new GameObject("LPW Collision") { layer = layer, hideFlags = hideFlags };
            if (!string.IsNullOrEmpty(tag) && tag != "Untagged")
            {
                GameObject.tag = tag;
            }

            GameObject.SetActive(false);
            GameObject.transform.SetParent(parent, false);
            Mesh = new Mesh { name = "LPW Collision", hideFlags = hideFlags };
            Collider = GameObject.AddComponent<MeshCollider>();
            Collider.cookingOptions = CookingOptions;
            TriangleMaterials = new NativeList<byte>(1024, Allocator.Persistent);
        }

        /// <summary>The section's GameObject.</summary>
        public GameObject GameObject { get; }

        /// <summary>The collision mesh (owned).</summary>
        public Mesh Mesh { get; }

        /// <summary>The collider.</summary>
        public MeshCollider Collider { get; }

        /// <summary>Dominant palette material per triangle of <see cref="Mesh"/>.</summary>
        public NativeList<byte> TriangleMaterials;

        /// <summary>Section coordinate currently shown.</summary>
        public int3 Section { get; private set; }

        /// <summary>Palette material of a triangle (from <c>RaycastHit.triangleIndex</c>), or -1.</summary>
        public int MaterialOfTriangle(int triangle) => triangle >= 0 && triangle < TriangleMaterials.Length ? TriangleMaterials[triangle] : -1;

        /// <summary>Assigns the cooked mesh and enables the collider at a local origin.</summary>
        internal void Show(int3 section, float3 origin)
        {
            Section = section;
            GameObject.transform.localPosition = origin;
            GameObject.SetActive(true);
            Collider.sharedMesh = Mesh;
        }

        /// <summary>Disables the collider and detaches the mesh (back to the pool).</summary>
        internal void Hide()
        {
            Collider.sharedMesh = null;
            GameObject.SetActive(false);
        }

        /// <summary>Destroys the GameObject and the mesh and frees the material table.</summary>
        internal void Destroy()
        {
            if (TriangleMaterials.IsCreated)
            {
                TriangleMaterials.Dispose();
            }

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
