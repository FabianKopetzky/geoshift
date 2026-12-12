using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Objects;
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

        /// <summary>
        /// Collects the world's objects if a loaded scene holds the world and updates (or creates) the registry asset.
        /// Returns the registry to bake, or null if the world has no objects.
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

            WorldObjectRegistry fresh = Collect(asset);
            if (existing != null && existing.Hash == fresh.Hash)
            {
                Object.DestroyImmediate(fresh);
                return existing;
            }

            if (existing == null && fresh.Records.Count == 0)
            {
                Object.DestroyImmediate(fresh);
                return null;
            }

            if (existing != null && AssetDatabase.Contains(existing))
            {
                existing.CopyFrom(fresh);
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
                asset.ObjectRegistry = fresh;
                return fresh;
            }

            fresh.name = Path.GetFileNameWithoutExtension(AssetName);
            AssetDatabase.CreateAsset(fresh, folder + "/" + AssetName);
            asset.ObjectRegistry = fresh;
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssetIfDirty(asset);
            return fresh;
        }

        /// <summary>The content hash of the world's objects as they are in the open scene, or null if no scene holds the world.</summary>
        public static string SceneHash(WorldAsset asset)
        {
            if (asset == null || !ObjectCollector.IsWorldOpen(asset))
            {
                return null;
            }

            WorldObjectRegistry fresh = Collect(asset);
            string hash = fresh.Hash;
            Object.DestroyImmediate(fresh);
            return hash;
        }

        /// <summary>A new in-memory registry with the world's objects as they are in the open scenes.</summary>
        public static WorldObjectRegistry Collect(WorldAsset asset)
        {
            var registry = ScriptableObject.CreateInstance<WorldObjectRegistry>();
            registry.hideFlags = HideFlags.DontSave;
            ObjectCollector.Collect(ObjectCollector.FindObjects(asset), asset.CreateChunkGrid(), registry);
            registry.hideFlags = HideFlags.None;
            return registry;
        }

        /// <summary>
        /// The GUIDs of objects drawn from baked chunks (Merged and Instanced records of the world's registry): the authoring
        /// objects that step aside in Play Mode and are stripped from builds.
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
                if (r.Mode == ObjectBatchMode.Merged || r.Mode == ObjectBatchMode.Instanced)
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
