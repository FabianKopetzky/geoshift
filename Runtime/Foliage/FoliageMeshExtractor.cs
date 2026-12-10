using System.Collections.Generic;
using UnityEngine;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// Builds a <see cref="FoliageMeshSet"/> from a prefab (FO-01): every enabled <see cref="MeshRenderer"/> with a mesh,
    /// grouped by the prefab's LODGroup if it has one. Colliders, scripts and other components are ignored; skinned
    /// meshes are skipped. The prefab is only read.
    /// </summary>
    public static class FoliageMeshExtractor
    {
        /// <summary>Extracts the meshes of a prefab; an empty set for null.</summary>
        public static FoliageMeshSet Extract(GameObject prefab)
        {
            var set = new FoliageMeshSet();
            if (prefab == null)
            {
                return set;
            }

            Matrix4x4 rootInverse = prefab.transform.worldToLocalMatrix;
            var group = prefab.GetComponentInChildren<LODGroup>(true);
            if (group != null && group.lodCount > 0)
            {
                set.HasLodGroup = true;
                set.LodGroupSize = group.size * MaxAbs(prefab.transform.InverseTransformVector(group.transform.TransformVector(Vector3.one)));
                Matrix4x4 groupInverse = rootInverse;
                LOD[] lods = group.GetLODs();
                foreach (LOD lod in lods)
                {
                    var level = new FoliageLod { ScreenRelativeHeight = lod.screenRelativeTransitionHeight, FadeTransitionWidth = lod.fadeTransitionWidth };
                    if (lod.renderers != null)
                    {
                        foreach (Renderer r in lod.renderers)
                        {
                            AddRenderer(level, r as MeshRenderer, groupInverse, prefab.transform);
                        }
                    }

                    set.Lods.Add(level);
                }
            }
            else
            {
                var level = new FoliageLod();
                foreach (MeshRenderer r in prefab.GetComponentsInChildren<MeshRenderer>(true))
                {
                    AddRenderer(level, r, rootInverse, prefab.transform);
                }

                set.Lods.Add(level);
            }

            set.Bounds = ComputeBounds(set.Lods.Count > 0 ? set.Lods[0] : null);
            return set;
        }

        private static float MaxAbs(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Max(Mathf.Abs(v.y), Mathf.Abs(v.z)));

        private static void AddRenderer(FoliageLod level, MeshRenderer renderer, Matrix4x4 rootInverse, Transform root)
        {
            if (renderer == null || !renderer.enabled || !IsActiveUnder(renderer.transform, root))
            {
                return;
            }

            var filter = renderer.GetComponent<MeshFilter>();
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null)
            {
                return;
            }

            Matrix4x4 local = rootInverse * renderer.transform.localToWorldMatrix;
            Material[] materials = renderer.sharedMaterials;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                Material material = materials.Length == 0 ? null : materials[Mathf.Min(s, materials.Length - 1)];
                level.Parts.Add(new FoliageMeshPart { Mesh = mesh, SubMesh = s, Material = material, LocalToRoot = local });
            }
        }

        // activeInHierarchy is false for every object of a prefab asset, so walk the activeSelf chain instead.
        private static bool IsActiveUnder(Transform t, Transform root)
        {
            for (; t != null; t = t.parent)
            {
                if (!t.gameObject.activeSelf)
                {
                    return false;
                }

                if (t == root)
                {
                    break;
                }
            }

            return true;
        }

        private static Bounds ComputeBounds(FoliageLod level)
        {
            if (level == null || level.Parts.Count == 0)
            {
                return default;
            }

            bool first = true;
            var bounds = new Bounds();
            var seen = new HashSet<(Mesh, Matrix4x4)>();
            foreach (FoliageMeshPart part in level.Parts)
            {
                if (!seen.Add((part.Mesh, part.LocalToRoot)))
                {
                    continue;
                }

                Bounds b = part.Mesh.bounds;
                Vector3 min = b.min, max = b.max;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) != 0 ? max.x : min.x, (i & 2) != 0 ? max.y : min.y, (i & 4) != 0 ? max.z : min.z);
                    Vector3 p = part.LocalToRoot.MultiplyPoint3x4(corner);
                    if (first)
                    {
                        bounds = new Bounds(p, Vector3.zero);
                        first = false;
                    }
                    else
                    {
                        bounds.Encapsulate(p);
                    }
                }
            }

            return bounds;
        }
    }
}
