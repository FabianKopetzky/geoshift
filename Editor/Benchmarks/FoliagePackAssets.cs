using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Inspectors;
using LowPolyWorldbuilder.Foliage;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Editor.Benchmarks
{
    /// <summary>
    /// Foliage test content from the Low Poly Nature Pack - Lite (product owner 2026-12-09), for the foliage review gates
    /// and benchmarks: grass, bush and a tree with three LODs. The pack has no LODGroups, so the tree is built from
    /// <c>LP_Tree_01</c> (LOD0), <c>LP_Tree_01_NL</c> (LOD1) and a generated low mesh (LOD2, product owner 2026-12-10).
    /// Everything is created in a caller-given folder outside the tool.
    /// </summary>
    public static class FoliagePackAssets
    {
        /// <summary>The pack's prefab folder.</summary>
        public const string PackFolder = "Assets/PolyG/Low Poly Nature Pack - Lite/Prefabs";

        /// <summary>Grass prefab.</summary>
        public static GameObject Grass => AssetDatabase.LoadAssetAtPath<GameObject>(PackFolder + "/Vegetation/Grass_01.prefab");

        /// <summary>Bush prefab.</summary>
        public static GameObject Bush => AssetDatabase.LoadAssetAtPath<GameObject>(PackFolder + "/Vegetation/Plant_01.prefab");

        /// <summary>Tree prefab (detailed).</summary>
        public static GameObject Tree => AssetDatabase.LoadAssetAtPath<GameObject>(PackFolder + "/Trees/Trees_01/LP_Tree_01.prefab");

        /// <summary>Tree prefab (fewer leaves).</summary>
        public static GameObject TreeLow => AssetDatabase.LoadAssetAtPath<GameObject>(PackFolder + "/Trees/Trees_01/LP_Tree_01_NL.prefab");

        /// <summary>True if the pack is imported.</summary>
        public static bool Available => Grass != null && Bush != null && Tree != null && TreeLow != null;

        /// <summary>
        /// Builds (or rebuilds) a tree prefab with a LODGroup of three levels in <paramref name="folder"/>: the pack tree,
        /// its low version, and a generated crown-and-trunk mesh of a few dozen triangles.
        /// </summary>
        public static GameObject CreateThreeLodTree(string folder)
        {
            EnsureFolder(folder);
            Mesh low = CreateLowTreeMesh(Tree, folder + "/LPW Tree LOD2.asset");
            var root = new GameObject("LPW Tree 3 LOD");
            try
            {
                var a = (GameObject)PrefabUtility.InstantiatePrefab(Tree, root.transform);
                var b = (GameObject)PrefabUtility.InstantiatePrefab(TreeLow, root.transform);
                foreach (GameObject inner in new[] { a, b })
                {
                    // The pack trees carry their own one-level LODGroup; the new root group replaces it.
                    PrefabUtility.UnpackPrefabInstance(inner, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                    foreach (LODGroup nested in inner.GetComponentsInChildren<LODGroup>(true))
                    {
                        Object.DestroyImmediate(nested);
                    }
                }

                var c = new GameObject("LOD2");
                c.transform.SetParent(root.transform, false);
                c.AddComponent<MeshFilter>().sharedMesh = low;
                c.AddComponent<MeshRenderer>().sharedMaterial = a.GetComponentInChildren<MeshRenderer>().sharedMaterial;
                var group = root.AddComponent<LODGroup>();
                group.SetLODs(new[]
                {
                    new LOD(0.25f, a.GetComponentsInChildren<Renderer>()),
                    new LOD(0.08f, b.GetComponentsInChildren<Renderer>()),
                    new LOD(0.01f, c.GetComponentsInChildren<Renderer>()),
                });
                group.RecalculateBounds();
                return PrefabUtility.SaveAsPrefabAsset(root, folder + "/LPW Tree 3 LOD.prefab");
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        /// <summary>
        /// Creates grass, bush and three-LOD tree foliage types as assets in <paramref name="folder"/> (with the size
        /// defaults of <see cref="FoliageTypeCreator"/>), in that order.
        /// </summary>
        public static FoliageType[] CreateTypes(string folder)
        {
            EnsureFolder(folder);
            GameObject tree = CreateThreeLodTree(folder);
            FoliageType grass = FoliageTypeCreator.CreateFromPrefab(Grass, folder + "/Grass Foliage.asset");
            FoliageType bush = FoliageTypeCreator.CreateFromPrefab(Bush, folder + "/Bush Foliage.asset");
            FoliageType trees = FoliageTypeCreator.CreateFromPrefab(tree, folder + "/Tree Foliage.asset");
            trees.CastShadows = ShadowCastingMode.On;
            EditorUtility.SetDirty(trees);
            AssetDatabase.SaveAssets();
            return new[] { grass, bush, trees };
        }

        /// <summary>Creates the folder (and parents) if missing.</summary>
        public static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            string parent = System.IO.Path.GetDirectoryName(folder)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent))
            {
                EnsureFolder(parent);
            }

            AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(folder));
        }

        /// <summary>
        /// A low tree: an eight-sided cone crown on a four-sided trunk, sized from the source tree's bounds and coloured
        /// through UVs taken from the source mesh (its highest and lowest vertices).
        /// </summary>
        private static Mesh CreateLowTreeMesh(GameObject source, string path)
        {
            var filter = source.GetComponentInChildren<MeshFilter>();
            Mesh src = filter != null ? filter.sharedMesh : null;
            Bounds b = src != null ? src.bounds : new Bounds(new Vector3(0f, 3f, 0f), new Vector3(3f, 6f, 3f));
            Vector2 crownUv = new Vector2(0.5f, 0.5f), trunkUv = new Vector2(0.5f, 0.5f);
            if (src != null && src.isReadable)
            {
                Vector3[] v = src.vertices;
                Vector2[] uv = src.uv;
                int hi = 0, lo = 0;
                for (int i = 1; i < v.Length; i++)
                {
                    hi = v[i].y > v[hi].y ? i : hi;
                    lo = v[i].y < v[lo].y ? i : lo;
                }

                if (uv.Length == v.Length && v.Length > 0)
                {
                    crownUv = uv[hi];
                    trunkUv = uv[lo];
                }
            }

            float baseY = b.min.y, top = b.max.y, crownBase = Mathf.Lerp(baseY, top, 0.3f);
            float radius = Mathf.Max(b.extents.x, b.extents.z) * 0.9f, trunk = radius * 0.12f;
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            const int Sides = 8;
            for (int i = 0; i < Sides; i++)
            {
                float a0 = i * Mathf.PI * 2f / Sides, a1 = (i + 1) * Mathf.PI * 2f / Sides;
                AddTriangle(vertices, uvs, triangles, crownUv, new Vector3(Mathf.Cos(a0) * radius, crownBase, Mathf.Sin(a0) * radius), new Vector3(0f, top, 0f),
                    new Vector3(Mathf.Cos(a1) * radius, crownBase, Mathf.Sin(a1) * radius));
                AddTriangle(vertices, uvs, triangles, crownUv, new Vector3(0f, crownBase, 0f), new Vector3(Mathf.Cos(a0) * radius, crownBase, Mathf.Sin(a0) * radius),
                    new Vector3(Mathf.Cos(a1) * radius, crownBase, Mathf.Sin(a1) * radius));
            }

            for (int i = 0; i < 4; i++)
            {
                float a0 = i * Mathf.PI * 0.5f + Mathf.PI * 0.25f, a1 = a0 + Mathf.PI * 0.5f;
                var p0 = new Vector3(Mathf.Cos(a0) * trunk, baseY, Mathf.Sin(a0) * trunk);
                var p1 = new Vector3(Mathf.Cos(a1) * trunk, baseY, Mathf.Sin(a1) * trunk);
                var q0 = new Vector3(p0.x, crownBase, p0.z);
                var q1 = new Vector3(p1.x, crownBase, p1.z);
                AddTriangle(vertices, uvs, triangles, trunkUv, p0, q0, q1);
                AddTriangle(vertices, uvs, triangles, trunkUv, p0, q1, p1);
            }

            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            bool create = mesh == null;
            if (create)
            {
                mesh = new Mesh();
            }

            mesh.Clear();
            mesh.name = "LPW Tree LOD2";
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            if (create)
            {
                AssetDatabase.CreateAsset(mesh, path);
            }

            AssetDatabase.SaveAssets();
            return mesh;
        }

        private static void AddTriangle(List<Vector3> vertices, List<Vector2> uvs, List<int> triangles, Vector2 uv, Vector3 a, Vector3 b, Vector3 c)
        {
            // Flat-shaded low poly: three own vertices per triangle, wound clockwise seen from outside.
            int i = vertices.Count;
            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(c);
            uvs.Add(uv);
            uvs.Add(uv);
            uvs.Add(uv);
            triangles.Add(i);
            triangles.Add(i + 1);
            triangles.Add(i + 2);
        }
    }
}
