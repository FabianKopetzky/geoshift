using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Wind;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Inspectors
{
    /// <summary>
    /// Creates <see cref="FoliageType"/> assets from prefabs (FO-01): <i>Assets &gt; Create &gt; Low Poly Worldbuilder &gt;
    /// Foliage Type from Prefab</i> makes one type per selected prefab, next to it, with defaults guessed from its size.
    /// </summary>
    public static class FoliageTypeCreator
    {
        private const string MenuPath = "Assets/Create/Low Poly Worldbuilder/Foliage Type from Prefab";

        /// <summary>
        /// Creates a foliage type for a prefab, extracts its meshes and picks defaults by size: below 0.8 m grass, up to
        /// 3 m a bush, taller or with a LODGroup a tree.
        /// </summary>
        /// <param name="prefab">The prefab asset.</param>
        /// <param name="assetPath">Where to save the type; null creates it in memory only.</param>
        public static FoliageType CreateFromPrefab(GameObject prefab, string assetPath = null)
        {
            var type = ScriptableObject.CreateInstance<FoliageType>();
            type.name = prefab != null ? prefab.name : "Foliage Type";
            type.AddVariant(prefab);
            ApplySizeDefaults(type, type.Variants[0].Meshes);
            if (!string.IsNullOrEmpty(assetPath))
            {
                AssetDatabase.CreateAsset(type, AssetDatabase.GenerateUniqueAssetPath(assetPath));
                AssetDatabase.SaveAssets();
            }

            return type;
        }

        /// <summary>Sets density, spacing, wind mode, tilt and draw distance from the size of the extracted meshes.</summary>
        public static void ApplySizeDefaults(FoliageType type, FoliageMeshSet meshes)
        {
            float height = meshes != null ? meshes.Bounds.size.y : 0f;
            if (meshes != null && (meshes.HasLodGroup || height > 3f))
            {
                type.WindMode = WindMode.Tree;
                type.Density = 0.02f;
                type.MinSpacing = Mathf.Max(2f, meshes.Bounds.extents.x + meshes.Bounds.extents.z);
                type.Variation.MaxTilt = 3f;
                type.Variation.ScaleRange = new Vector2(0.8f, 1.2f);
                type.Variation.AlignToNormal = 0f;
                type.DrawDistance = 1000f;
                type.Collision = FoliageCollisionMode.Capsule;
            }
            else if (height > 0.8f)
            {
                type.WindMode = WindMode.Bush;
                type.Density = 0.3f;
                type.MinSpacing = 1f;
                type.Variation.MaxTilt = 8f;
                type.Variation.ScaleRange = new Vector2(0.8f, 1.2f);
                type.Variation.AlignToNormal = 0.3f;
                type.DrawDistance = 300f;
            }
            else
            {
                type.WindMode = WindMode.Grass;
                type.Density = 4f;
                type.MinSpacing = 0.25f;
                type.Variation.MaxTilt = 10f;
                type.Variation.ScaleRange = new Vector2(0.7f, 1.3f);
                type.Variation.AlignToNormal = 0.8f;
                type.DrawDistance = 120f;
                type.CastShadows = UnityEngine.Rendering.ShadowCastingMode.Off;
                type.GroundBlend = 0.6f;
            }
        }

        [MenuItem(MenuPath, false, 22)]
        private static void CreateFromSelection()
        {
            var created = new List<Object>();
            foreach (GameObject prefab in SelectedPrefabs())
            {
                string folder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(prefab)) ?? "Assets";
                string path = Path.Combine(folder, prefab.name + " Foliage.asset").Replace('\\', '/');
                created.Add(CreateFromPrefab(prefab, path));
            }

            if (created.Count > 0)
            {
                Selection.objects = created.ToArray();
            }
        }

        [MenuItem(MenuPath, true)]
        private static bool CanCreateFromSelection() => SelectedPrefabs().Count > 0;

        private static List<GameObject> SelectedPrefabs()
        {
            var list = new List<GameObject>();
            foreach (GameObject go in Selection.GetFiltered<GameObject>(SelectionMode.Assets))
            {
                if (PrefabUtility.IsPartOfPrefabAsset(go) && go.transform.parent == null)
                {
                    list.Add(go);
                }
            }

            return list;
        }
    }
}
