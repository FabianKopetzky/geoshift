using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Elements;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Streaming.Assets;
using LowPolyWorldbuilder.Streaming.Colliders;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace LowPolyWorldbuilder.Editor.Objects
{
    /// <summary>
    /// Gathers the placed objects of a world at bake time (T-29, PO-02, PO-05): every active <see cref="WorldObject"/> in
    /// the scenes that hold the world becomes an <see cref="ObjectRecord"/>; objects with the same content share one
    /// <see cref="ObjectPrototype"/>; <see cref="ObjectBatchMode.Auto"/> is resolved with the PO-05 heuristic.
    /// </summary>
    public static class ObjectCollector
    {
        /// <summary>Auto objects whose prototype is used at least this often are Instanced; rarer ones are Merged.</summary>
        public const int InstancedThreshold = 4;

        /// <summary>True if a loaded scene holds the world (a World Authoring component with the asset).</summary>
        public static bool IsWorldOpen(WorldAsset asset) => WorldScenes(asset).Count > 0;

        /// <summary>The loaded scenes that hold the world.</summary>
        public static List<Scene> WorldScenes(WorldAsset asset)
        {
            var scenes = new List<Scene>();
            if (asset == null)
            {
                return scenes;
            }

            foreach (WorldAuthoring a in UnityEngine.Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Include))
            {
                if (a.Asset == asset && a.gameObject.scene.IsValid() && !scenes.Contains(a.gameObject.scene))
                {
                    scenes.Add(a.gameObject.scene);
                }
            }

            return scenes;
        }

        /// <summary>The placed objects of the world's scenes (outermost World Objects only; nested ones belong to their parent).</summary>
        public static List<WorldObject> FindObjects(WorldAsset asset)
        {
            var result = new List<WorldObject>();
            foreach (Scene scene in WorldScenes(asset))
            {
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    foreach (WorldObject o in root.GetComponentsInChildren<WorldObject>(true))
                    {
                        if (o.transform.parent == null || o.transform.parent.GetComponentInParent<WorldObject>(true) == null)
                        {
                            result.Add(o);
                        }
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Builds records and prototypes of <paramref name="objects"/> into <paramref name="target"/>. Inactive objects are
        /// skipped; objects without a GUID get one.
        /// </summary>
        /// <param name="objects">The placed objects.</param>
        /// <param name="grid">The world's chunk grid (objects spanning chunks are never merged).</param>
        /// <param name="target">The registry to fill.</param>
        /// <param name="prefabs">
        /// Resolves the prefabs of GameObject-mode objects and elements (T-30); null leaves them unstreamed.
        /// </param>
        /// <param name="globals">Receives the By distance and Always placements (T-30); may be null.</param>
        public static void Collect(IReadOnlyList<WorldObject> objects, ChunkGrid grid, WorldObjectRegistry target, PrefabResolver prefabs = null,
            List<GlobalPlacement> globals = null)
        {
            if (target == null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            var prototypes = new List<ObjectPrototype>();
            var byHash = new Dictionary<string, int>();
            var uses = new List<int>();
            var pending = new List<(WorldObject obj, ObjectRecord record, bool plain)>();
            var seen = new HashSet<string>();
            foreach (WorldObject obj in objects)
            {
                // Inactive roots are kept as inactive GameObject-mode objects (T-30); objects under an inactive parent are not.
                if (obj == null || !obj.enabled || (obj.transform.parent != null && !obj.transform.parent.gameObject.activeInHierarchy))
                {
                    continue;
                }

                if (obj.EnsureGuid())
                {
                    EditorUtility.SetDirty(obj);
                }

                if (!seen.Add(obj.Guid))
                {
                    obj.RegenerateGuid(); // a duplicate the editor has not fixed yet
                    seen.Add(obj.Guid);
                    EditorUtility.SetDirty(obj);
                }

                GameObject go = obj.gameObject;
                ObjectPrototype proto = ExtractPrototype(go, obj.CullDistance);
                int index = -1;
                if (proto.Lods.Count > 0 || proto.Colliders.Count > 0)
                {
                    if (!byHash.TryGetValue(proto.Hash, out index))
                    {
                        index = prototypes.Count;
                        byHash.Add(proto.Hash, index);
                        prototypes.Add(proto);
                        uses.Add(0);
                    }

                    uses[index]++;
                }

                pending.Add((obj, new ObjectRecord
                {
                    Guid = obj.Guid,
                    Prototype = index,
                    Mode = obj.BatchMode,
                    LocalToWorld = go.transform.localToWorldMatrix,
                    Bounds = WorldBounds(go),
                    PrefabIndex = -1,
                    TagIndex = -1,
                    Active = go.activeSelf,
                    Layer = go.layer,
                    Tag = go.tag,
                }, IsPlain(go)));
            }

            var records = new List<ObjectRecord>(pending.Count);
            foreach ((WorldObject obj, ObjectRecord record, bool plain) in pending)
            {
                ObjectRecord r = record;
                var element = obj.GetComponent<WorldElement>();
                r.Mode = element != null || !r.Active ? ObjectBatchMode.GameObject
                    : Resolve(r.Mode, r.Prototype >= 0 ? prototypes[r.Prototype] : null, r.Prototype >= 0 ? uses[r.Prototype] : 0, plain, Spans(grid, r.Bounds));
                if (r.Mode == ObjectBatchMode.GameObject)
                {
                    r.LoadRule = element != null ? element.LoadRule : ElementLoadRule.WithChunk;
                    r.LoadDistance = element != null ? element.LoadDistance : 0f;
                    if (prefabs != null)
                    {
                        r.PrefabIndex = prefabs.Resolve(obj.gameObject);
                        r.TagIndex = prefabs.TagIndex(r.Tag);
                    }

                    if (r.LoadRule != ElementLoadRule.WithChunk && r.PrefabIndex >= 0)
                    {
                        globals?.Add(new GlobalPlacement
                        {
                            Key = r.Key, Prefab = r.PrefabIndex, LocalToWorld = r.LocalToWorld, Bounds = r.Bounds, Rule = r.LoadRule, LoadDistance = r.LoadDistance,
                            Layer = r.Layer, Tag = r.TagIndex, Active = r.Active,
                        });
                    }
                }

                records.Add(r);
            }

            globals?.Sort((a, b) => a.Key.CompareTo(b.Key));

            records.Sort((a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : string.CompareOrdinal(a.Guid, b.Guid));
            var materials = new List<Material>();
            foreach (ObjectRecord r in records)
            {
                if (r.Mode != ObjectBatchMode.Merged)
                {
                    continue;
                }

                foreach (ObjectMeshPart part in prototypes[r.Prototype].Lods[0].Parts)
                {
                    if (part.Material != null && !materials.Contains(part.Material))
                    {
                        materials.Add(part.Material);
                    }
                }
            }

            target.SetContent(prototypes, records, materials, HashOf(prototypes, records, materials));
        }

        /// <summary>
        /// The PO-05 decision: GameObject for objects with anything beyond mesh renderers, LOD groups and colliders (or
        /// nothing to draw or collide); Instanced for repeated prototypes, LOD groups, cull distances and meshes that cannot
        /// be merged; Merged otherwise. A requested Merged becomes Instanced where merging cannot honour it (LODs, cull
        /// distance, unreadable meshes, objects spanning chunks).
        /// </summary>
        public static ObjectBatchMode Resolve(ObjectBatchMode requested, ObjectPrototype proto, int uses, bool plain, bool spansChunks)
        {
            if (proto == null || requested == ObjectBatchMode.GameObject || (requested == ObjectBatchMode.Auto && !plain))
            {
                return ObjectBatchMode.GameObject;
            }

            bool needsInstancing = proto.HasLodGroup || proto.CullDistance > 0f || !proto.Mergeable || spansChunks || proto.Lods.Count == 0;
            if (requested == ObjectBatchMode.Instanced || needsInstancing)
            {
                return ObjectBatchMode.Instanced;
            }

            return requested == ObjectBatchMode.Merged || uses < InstancedThreshold ? ObjectBatchMode.Merged : ObjectBatchMode.Instanced;
        }

        /// <summary>True if the object has only Transform, MeshFilter, MeshRenderer, LODGroup, collider and World Object components.</summary>
        public static bool IsPlain(GameObject root)
        {
            foreach (Component c in root.GetComponentsInChildren<Component>(true))
            {
                if (c == null)
                {
                    return false; // missing script
                }

                if (!(c is Transform || c is MeshFilter || c is MeshRenderer || c is LODGroup || c is BoxCollider || c is SphereCollider || c is CapsuleCollider ||
                      c is MeshCollider || c is WorldObject))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Meshes, materials, LODs, colliders and render settings of an object, relative to its root.</summary>
        public static ObjectPrototype ExtractPrototype(GameObject root, float cullDistance = 0f)
        {
            var proto = new ObjectPrototype { Name = root.name, CullDistance = Mathf.Max(0f, cullDistance), Layer = root.layer };
            Matrix4x4 toRoot = root.transform.worldToLocalMatrix;
            LODGroup group = root.GetComponentInChildren<LODGroup>(false);
            var placed = new HashSet<Renderer>();
            MeshRenderer first = null;
            if (group != null && group.enabled && group.lodCount > 0)
            {
                proto.HasLodGroup = true;
                Matrix4x4 m = toRoot * group.transform.localToWorldMatrix;
                float scale = Mathf.Max(m.GetColumn(0).magnitude, Mathf.Max(m.GetColumn(1).magnitude, m.GetColumn(2).magnitude));
                proto.LodSize = group.size * scale;
                foreach (LOD lod in group.GetLODs())
                {
                    var level = new ObjectLod { ScreenRelativeHeight = lod.screenRelativeTransitionHeight };
                    foreach (Renderer r in lod.renderers)
                    {
                        if (r is MeshRenderer mr && AddParts(mr, toRoot, level.Parts))
                        {
                            placed.Add(mr);
                            first ??= mr;
                        }
                    }

                    proto.Lods.Add(level);
                }
            }

            var loose = new List<ObjectMeshPart>();
            foreach (MeshRenderer mr in root.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!placed.Contains(mr) && mr.enabled && AddParts(mr, toRoot, loose))
                {
                    first ??= mr;
                }
            }

            if (proto.Lods.Count == 0 && loose.Count > 0)
            {
                proto.Lods.Add(new ObjectLod());
            }

            foreach (ObjectLod level in proto.Lods)
            {
                level.Parts.AddRange(loose);
            }

            if (first != null)
            {
                proto.Shadows = first.shadowCastingMode;
                proto.ReceiveShadows = first.receiveShadows;
            }

            var bounds = new Bounds();
            bool any = false;
            if (proto.Lods.Count > 0)
            {
                foreach (ObjectMeshPart part in proto.Lods[0].Parts)
                {
                    Bounds b = Transform(part.Mesh.bounds, part.LocalToRoot);
                    if (any)
                    {
                        bounds.Encapsulate(b);
                    }
                    else
                    {
                        bounds = b;
                        any = true;
                    }

                    proto.Mergeable &= (part.Mesh.isReadable || Application.isEditor) && part.Mesh.GetTopology(part.SubMesh) == MeshTopology.Triangles;
                }
            }

            proto.Bounds = bounds;
            ColliderTemplate.Extract(root, proto.Colliders);
            proto.Hash = HashOf(proto);
            return proto;
        }

        /// <summary>World bounds of an object's enabled renderers (colliders if it has none, else its position).</summary>
        public static Bounds WorldBounds(GameObject root)
        {
            var bounds = new Bounds(root.transform.position, Vector3.zero);
            bool any = false;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled)
                {
                    continue;
                }

                if (any)
                {
                    bounds.Encapsulate(r.bounds);
                }
                else
                {
                    bounds = r.bounds;
                    any = true;
                }
            }

            // Elements (T-30): a light's range and a reflection probe's box belong to the chunks they reach.
            foreach (Light light in root.GetComponentsInChildren<Light>(false))
            {
                if (light.type == LightType.Point || light.type == LightType.Spot)
                {
                    bounds.Encapsulate(new Bounds(light.transform.position, Vector3.one * (2f * light.range)));
                    any = true;
                }
            }

            foreach (ReflectionProbe probe in root.GetComponentsInChildren<ReflectionProbe>(false))
            {
                bounds.Encapsulate(probe.bounds);
                any = true;
            }

            if (any)
            {
                return bounds;
            }

            foreach (Collider c in root.GetComponentsInChildren<Collider>(false))
            {
                if (any)
                {
                    bounds.Encapsulate(c.bounds);
                }
                else
                {
                    bounds = c.bounds;
                    any = true;
                }
            }

            return bounds;
        }

        /// <summary>True if a bounds overlaps more than one chunk.</summary>
        public static bool Spans(ChunkGrid grid, Bounds bounds)
        {
            ObjectChunkBaker.ChunkRange(grid, bounds, out Unity.Mathematics.int2 min, out Unity.Mathematics.int2 max);
            return min.x != max.x || min.y != max.y;
        }

        private static bool AddParts(MeshRenderer renderer, Matrix4x4 toRoot, List<ObjectMeshPart> parts)
        {
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null || !renderer.gameObject.activeInHierarchy)
            {
                return false;
            }

            Material[] materials = renderer.sharedMaterials;
            Matrix4x4 local = toRoot * renderer.transform.localToWorldMatrix;
            bool added = false;
            for (int s = 0; s < mesh.subMeshCount && s < materials.Length; s++)
            {
                if (materials[s] == null)
                {
                    continue;
                }

                parts.Add(new ObjectMeshPart { Mesh = mesh, SubMesh = s, Material = materials[s], LocalToRoot = local });
                added = true;
            }

            return added;
        }

        private static Bounds Transform(Bounds b, Matrix4x4 m)
        {
            Vector3 min = b.min, max = b.max;
            var result = new Bounds(m.MultiplyPoint3x4(min), Vector3.zero);
            for (int i = 1; i < 8; i++)
            {
                result.Encapsulate(m.MultiplyPoint3x4(new Vector3((i & 1) != 0 ? max.x : min.x, (i & 2) != 0 ? max.y : min.y, (i & 4) != 0 ? max.z : min.z)));
            }

            return result;
        }

        private static string HashOf(ObjectPrototype proto)
        {
            var hash = new Hash128();
            hash.Append(proto.Lods.Count);
            foreach (ObjectLod lod in proto.Lods)
            {
                hash.Append(lod.ScreenRelativeHeight);
                hash.Append(lod.Parts.Count);
                foreach (ObjectMeshPart part in lod.Parts)
                {
                    hash.Append(IdentityOf(part.Mesh));
                    hash.Append(part.SubMesh);
                    hash.Append(IdentityOf(part.Material));
                    for (int i = 0; i < 16; i++)
                    {
                        hash.Append(Quantize(part.LocalToRoot[i]));
                    }
                }
            }

            hash.Append(proto.HasLodGroup ? 1 : 0);
            hash.Append(Quantize(proto.LodSize));
            hash.Append(proto.CullDistance);
            hash.Append((int)proto.Shadows);
            hash.Append(proto.ReceiveShadows ? 1 : 0);
            hash.Append(proto.Layer);
            hash.Append(proto.Mergeable ? 1 : 0);
            hash.Append(proto.Colliders.Count);
            foreach (ColliderTemplate c in proto.Colliders)
            {
                c.AppendTo(ref hash);
                hash.Append(IdentityOf(c.Mesh));
            }

            return hash.ToString();
        }

        /// <summary>A transform value rounded to 1e-4 (copies differ by float round-off, and -0 must equal 0).</summary>
        private static int Quantize(float value) => (int)Mathf.Round(value * 1e4f);

        private static string HashOf(List<ObjectPrototype> prototypes, List<ObjectRecord> records, List<Material> materials)
        {
            var hash = new Hash128();
            hash.Append(ObjectChunkBaker.Revision);
            foreach (ObjectPrototype p in prototypes)
            {
                hash.Append(p.Hash);
            }

            foreach (ObjectRecord r in records)
            {
                hash.Append(r.Guid);
                hash.Append(r.Prototype);
                hash.Append((int)r.Mode);
                for (int i = 0; i < 16; i++)
                {
                    hash.Append(r.LocalToWorld[i]);
                }

                hash.Append(r.Bounds.center.x);
                hash.Append(r.Bounds.center.y);
                hash.Append(r.Bounds.center.z);
                hash.Append(r.Bounds.size.x);
                hash.Append(r.Bounds.size.y);
                hash.Append(r.Bounds.size.z);
                hash.Append(r.Layer);
                hash.Append(r.Tag ?? "");
                hash.Append(r.PrefabIndex);
                hash.Append(r.TagIndex);
                hash.Append(r.Active ? 1 : 0);
                hash.Append((int)r.LoadRule);
                hash.Append(r.LoadDistance);
            }

            foreach (Material m in materials)
            {
                hash.Append(IdentityOf(m));
            }

            return hash.ToString();
        }

        /// <summary>A stable identity of an asset (GUID, file ID and import hash), or the instance ID of a scene object.</summary>
        private static string IdentityOf(UnityEngine.Object obj)
        {
            if (obj == null)
            {
                return "-";
            }

            if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string guid, out long fileId) && !string.IsNullOrEmpty(guid))
            {
                string path = AssetDatabase.GetAssetPath(obj);
                return guid + ":" + fileId + ":" + AssetDatabase.GetAssetDependencyHash(path);
            }

            return obj.name + "#" + obj.GetEntityId() + (obj is Mesh mesh ? ":" + mesh.vertexCount + ":" + mesh.bounds : "");
        }
    }
}
