using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Dynamics;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Streaming.Assets;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LowPolyWorldbuilder.Editor.Objects
{
    /// <summary>
    /// Keeps a world's <see cref="WorldObjectRegistry"/> asset (<c>&lt;data folder&gt;/Objects.asset</c>) in step with its
    /// scene before a bake (T-29). The asset is only rewritten when the objects changed, and only created once the world
    /// has objects. Without an open World Scene the last registry is baked again.
    /// </summary>
    public static class ObjectRegistryStore
    {
        /// <summary>File name of the registry in the world's data folder.</summary>
        public const string AssetName = "Objects.asset";

        /// <summary>File name of the prefab registry in the world's data folder (T-30).</summary>
        public const string PrefabAssetName = "Prefabs.asset";

        /// <summary>
        /// Collects the world's objects if a loaded scene holds the world and updates (or creates) the object registry and
        /// the prefab registry (T-30), generating prefab variants and one-off prefabs as needed. Returns the object registry
        /// to bake, or null if the world has no objects.
        /// </summary>
        public static WorldObjectRegistry Update(WorldAsset asset)
        {
            if (asset == null)
            {
                return null;
            }

            WorldObjectRegistry existing = asset.ObjectRegistry;
            if (!ObjectCollector.IsWorldOpen(asset))
            {
                return existing;
            }

            // Nothing changed since the last collection: bake the registry again (T-43, BK-09).
            List<WorldObject> objects = ObjectCollector.FindObjects(asset);
            ObjectRegistryCache cache = ObjectRegistryCache.instance;
            if (existing != null && cache.IsCurrent(asset, objects))
            {
                return existing;
            }

            var prefabs = ScriptableObject.CreateInstance<WorldPrefabRegistry>();
            prefabs.hideFlags = HideFlags.DontSave;
            WorldObjectRegistry fresh = Collect(asset, prefabs, true);
            prefabs.hideFlags = HideFlags.None;
            bool any = fresh.Records.Count > 0;
            WorldPrefabRegistry oldPrefabs = asset.PrefabRegistry;
            asset.PrefabRegistry = Store(asset, oldPrefabs, prefabs, PrefabAssetName, prefabs.Prefabs.Count > 0, (a, b) => a.Hash == b.Hash, (a, b) => a.CopyFrom(b));
            asset.ObjectRegistry = Store(asset, existing, fresh, AssetName, any, (a, b) => a.Hash == b.Hash, (a, b) => a.CopyFrom(b));
            if ((asset.PrefabRegistry != oldPrefabs || asset.ObjectRegistry != existing) && AssetDatabase.Contains(asset))
            {
                EditorUtility.SetDirty(asset);
                AssetDatabase.SaveAssetIfDirty(asset);
            }

            cache.Remember(asset, objects);
            return asset.ObjectRegistry;
        }

        /// <summary>The content hash of the world's objects as they are in the open scene, or null if no scene holds the world.</summary>
        public static string SceneHash(WorldAsset asset)
        {
            if (asset == null || !ObjectCollector.IsWorldOpen(asset))
            {
                return null;
            }

            var prefabs = ScriptableObject.CreateInstance<WorldPrefabRegistry>();
            WorldObjectRegistry fresh = Collect(asset, prefabs, false);
            string hash = fresh.Hash + "/" + prefabs.Hash;
            Object.DestroyImmediate(fresh);
            Object.DestroyImmediate(prefabs);
            return hash;
        }

        /// <summary>A new in-memory registry with the world's objects as they are in the open scenes.</summary>
        public static WorldObjectRegistry Collect(WorldAsset asset) => Collect(asset, null, false);

        /// <summary>
        /// A new in-memory registry with the world's objects as they are in the open scenes; fills <paramref name="prefabs"/>
        /// with the prefabs of GameObject-mode objects and elements (generated ones only when <paramref name="write"/>).
        /// </summary>
        public static WorldObjectRegistry Collect(WorldAsset asset, WorldPrefabRegistry prefabs, bool write)
        {
            var registry = ScriptableObject.CreateInstance<WorldObjectRegistry>();
            registry.hideFlags = HideFlags.DontSave;
            PrefabResolver resolver = prefabs != null ? new PrefabResolver(() => DataFolderAssetPath(asset), write) : null;
            var globals = prefabs != null ? new List<GlobalPlacement>() : null;
            ObjectCollector.Collect(ObjectCollector.FindObjects(asset), asset.CreateChunkGrid(), registry, resolver, globals);
            if (resolver != null)
            {
                List<SpawnRecord> spawns = CollectSpawns(asset, resolver);
                prefabs.SetSpawns(spawns);
                resolver.DeleteStale();
                var hash = new Hash128();
                foreach (string key in resolver.Keys)
                {
                    hash.Append(key);
                }

                foreach (string tag in resolver.Tags)
                {
                    hash.Append(tag);
                }

                foreach (GlobalPlacement g in globals)
                {
                    hash.Append(g.Key);
                    hash.Append(g.Prefab);
                    hash.Append((int)g.Rule);
                    hash.Append(g.LoadDistance);
                }

                foreach (SpawnRecord r in spawns)
                {
                    hash.Append(r.Guid);
                    hash.Append(r.Prefab);
                    hash.Append(r.Parameters ?? "");
                    for (int c = 0; c < 16; c++)
                    {
                        hash.Append(r.LocalToWorld[c]);
                    }
                }

                prefabs.SetContent(resolver.Prefabs, resolver.Tags, globals, hash.ToString());
            }

            registry.hideFlags = HideFlags.None;
            return registry;
        }

        /// <summary>
        /// The Spawned dynamic objects of the world's open scenes as spawn records (T-32, DY-02), sorted by GUID; their
        /// prefabs (variants, one-off prefabs) come from the same resolver as GameObject-mode objects.
        /// </summary>
        public static List<SpawnRecord> CollectSpawns(WorldAsset asset, PrefabResolver resolver)
        {
            var spawns = new List<SpawnRecord>();
            foreach (WorldDynamic d in SpawnedObjects(asset))
            {
                if (d.EnsureGuid())
                {
                    EditorUtility.SetDirty(d);
                }

                int prefab = resolver.Resolve(d.gameObject);
                if (prefab < 0)
                {
                    continue;
                }

                spawns.Add(new SpawnRecord
                {
                    Guid = d.Guid, Prefab = prefab, LocalToWorld = d.transform.localToWorldMatrix, Layer = d.gameObject.layer,
                    Tag = resolver.TagIndex(d.gameObject.tag), Parameters = d.Parameters,
                });
            }

            spawns.Sort((a, b) => string.CompareOrdinal(a.Guid, b.Guid));
            return spawns;
        }

        /// <summary>The active Spawned World Dynamic objects in the world's open scenes (outermost only).</summary>
        public static List<WorldDynamic> SpawnedObjects(WorldAsset asset)
        {
            var result = new List<WorldDynamic>();
            foreach (Scene scene in ObjectCollector.WorldScenes(asset))
            {
                result.AddRange(SpawnedObjectsIn(scene));
            }

            return result;
        }

        /// <summary>The Spawned World Dynamic objects of a scene (they step aside in Play Mode and are stripped from builds).</summary>
        public static List<WorldDynamic> SpawnedObjectsIn(Scene scene)
        {
            var result = new List<WorldDynamic>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (WorldDynamic d in root.GetComponentsInChildren<WorldDynamic>(false))
                {
                    if (d.Mode == DynamicMode.Spawned && (d.transform.parent == null || d.transform.parent.GetComponentInParent<WorldDynamic>() == null))
                    {
                        result.Add(d);
                    }
                }
            }

            return result;
        }

        private static T Store<T>(WorldAsset asset, T existing, T fresh, string fileName, bool wanted, System.Func<T, T, bool> same, System.Action<T, T> copy)
            where T : ScriptableObject
        {
            if (existing != null && same(existing, fresh))
            {
                Object.DestroyImmediate(fresh);
                return existing;
            }

            if (existing == null && !wanted)
            {
                Object.DestroyImmediate(fresh);
                return null;
            }

            if (existing != null && AssetDatabase.Contains(existing))
            {
                copy(existing, fresh);
                Object.DestroyImmediate(fresh);
                EditorUtility.SetDirty(existing);
                AssetDatabase.SaveAssetIfDirty(existing);
                return existing;
            }

            if (existing != null)
            {
                Object.DestroyImmediate(existing); // an in-memory registry of an unsaved world
            }

            string folder = DataFolderAssetPath(asset);
            if (folder == null)
            {
                fresh.hideFlags = HideFlags.DontSave; // unsaved world (tests): keep it in memory
                return fresh;
            }

            fresh.name = Path.GetFileNameWithoutExtension(fileName);
            AssetDatabase.CreateAsset(fresh, folder + "/" + fileName);
            return fresh;
        }

        /// <summary>
        /// The GUIDs of objects the runtime streams (Merged and Instanced records, and GameObject-mode records with a prefab,
        /// T-30): the authoring objects that step aside in Play Mode and are stripped from builds.
        /// </summary>
        public static HashSet<string> BakedGuids(WorldAsset asset)
        {
            var guids = new HashSet<string>();
            WorldObjectRegistry registry = asset != null ? asset.ObjectRegistry : null;
            if (registry == null)
            {
                return guids;
            }

            foreach (ObjectRecord r in registry.Records)
            {
                if (r.Mode == ObjectBatchMode.Merged || r.Mode == ObjectBatchMode.Instanced || (r.Mode == ObjectBatchMode.GameObject && r.PrefabIndex >= 0))
                {
                    guids.Add(r.Guid);
                }
            }

            return guids;
        }

        /// <summary>
        /// The world objects of a scene whose GUID is in <paramref name="guids"/> (outermost World Objects of the scene).
        /// </summary>
        public static List<WorldObject> BakedObjectsIn(Scene scene, HashSet<string> guids)
        {
            var result = new List<WorldObject>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (WorldObject o in root.GetComponentsInChildren<WorldObject>(true))
                {
                    if (guids.Contains(o.Guid))
                    {
                        result.Add(o);
                    }
                }
            }

            return result;
        }

        private static string DataFolderAssetPath(WorldAsset asset)
        {
            string assetPath = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(assetPath) || asset.GetDataFolderPath() == null)
            {
                return null;
            }

            string parent = (Path.GetDirectoryName(assetPath) ?? "Assets").Replace('\\', '/');
            string folder = parent + "/" + asset.DataFolderName;
            if (!AssetDatabase.IsValidFolder(folder))
            {
                if (Directory.Exists(asset.GetDataFolderPath()))
                {
                    AssetDatabase.ImportAsset(folder);
                }
                else
                {
                    AssetDatabase.CreateFolder(parent, asset.DataFolderName);
                }
            }

            return AssetDatabase.IsValidFolder(folder) ? folder : null;
        }
    }
}
