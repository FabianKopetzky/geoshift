using System.Collections.Generic;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Objects;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Objects
{
    /// <summary>
    /// Finds the prefab a GameObject-mode object is streamed as (T-30, PO-09, PO-10, decision T30-0): an unmodified prefab
    /// instance uses its prefab; an instance with content overrides uses a generated prefab variant, one per distinct
    /// override set; a one-off GameObject uses a generated prefab, one per distinct content. Root position, rotation,
    /// scale, name, active state, layer and tag are record data and never count as overrides. Generated prefabs go to a
    /// folder in the world's data folder; in dry mode (scene hashing) nothing is written.
    /// </summary>
    public sealed class PrefabResolver
    {
        /// <summary>Folder name of generated prefabs in the world's data folder.</summary>
        public const string FolderName = "Prefabs";

        private static readonly HashSet<string> s_RootProperties = new HashSet<string>
        {
            "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z", "m_LocalRotation.x", "m_LocalRotation.y", "m_LocalRotation.z", "m_LocalRotation.w",
            "m_LocalScale.x", "m_LocalScale.y", "m_LocalScale.z", "m_LocalEulerAnglesHint.x", "m_LocalEulerAnglesHint.y", "m_LocalEulerAnglesHint.z",
            "m_Name", "m_IsActive", "m_Layer", "m_TagString", "m_StaticEditorFlags", "m_RootOrder",
        };

        private readonly System.Func<string> _folder;
        private readonly bool _write;
        private readonly Dictionary<string, int> _byKey = new Dictionary<string, int>();
        private readonly HashSet<string> _written = new HashSet<string>();
        private string _resolvedFolder;

        /// <summary>Creates a resolver.</summary>
        /// <param name="dataFolder">Returns the world's data folder asset path (null for an unsaved world); asked only when a prefab must be generated.</param>
        /// <param name="write">False for dry runs: keys are computed but no prefab is generated.</param>
        public PrefabResolver(System.Func<string> dataFolder, bool write)
        {
            _folder = dataFolder;
            _write = write;
        }

        /// <summary>Prefabs by index (null entries in dry mode or where generation was impossible).</summary>
        public List<GameObject> Prefabs { get; } = new List<GameObject>();

        /// <summary>Identity keys by index (asset GUIDs and content hashes): the registry's content hash input.</summary>
        public List<string> Keys { get; } = new List<string>();

        /// <summary>Tags in use (index order).</summary>
        public List<string> Tags { get; } = new List<string>();

        /// <summary>The tag index of a tag (-1 for Untagged).</summary>
        public int TagIndex(string tag)
        {
            if (string.IsNullOrEmpty(tag) || tag == "Untagged")
            {
                return -1;
            }

            int i = Tags.IndexOf(tag);
            if (i < 0)
            {
                i = Tags.Count;
                Tags.Add(tag);
            }

            return i;
        }

        /// <summary>The prefab index of an object, or -1 if it cannot be streamed (a one-off object of an unsaved world).</summary>
        public int Resolve(GameObject go)
        {
            if (PrefabUtility.IsOutermostPrefabInstanceRoot(go))
            {
                GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(go);
                string sourceGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(source));
                string overrides = OverridesOf(go);
                if (overrides.Length == 0)
                {
                    return Index("p:" + sourceGuid, () => source);
                }

                string hash = Hash128.Compute(sourceGuid + "\n" + overrides).ToString();
                return Index("v:" + hash, () => Generate(go, "v_" + Safe(source.name) + "_" + hash.Substring(0, 8), true));
            }

            string content = Hash128.Compute(ContentOf(go)).ToString();
            return Index("o:" + content, () => Generate(go, "o_" + Safe(go.name) + "_" + content.Substring(0, 8), false));
        }

        /// <summary>Deletes generated prefabs of earlier bakes that this run did not use (write mode only).</summary>
        public void DeleteStale()
        {
            if (!_write || _resolvedFolder == null || !AssetDatabase.IsValidFolder(_resolvedFolder))
            {
                return;
            }

            foreach (string guid in AssetDatabase.FindAssets("t:GameObject", new[] { _resolvedFolder }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!_written.Contains(path) && Path.GetDirectoryName(path)?.Replace('\\', '/') == _resolvedFolder)
                {
                    AssetDatabase.DeleteAsset(path);
                }
            }
        }

        /// <summary>
        /// The content overrides of a prefab instance as sorted text: property changes (without the root's per-object
        /// data and World Object GUIDs), added and removed components and GameObjects. Empty if there are none.
        /// </summary>
        public static string OverridesOf(GameObject instance)
        {
            var lines = new List<string>();
            GameObject sourceRoot = PrefabUtility.GetCorrespondingObjectFromSource(instance);
            Transform sourceTransform = sourceRoot != null ? sourceRoot.transform : null;
            foreach (PropertyModification m in PrefabUtility.GetPropertyModifications(instance) ?? new PropertyModification[0])
            {
                if (m.target == null || m.target is WorldObject)
                {
                    continue;
                }

                bool root = m.target == sourceRoot || m.target == sourceTransform;
                if (root && s_RootProperties.Contains(m.propertyPath))
                {
                    continue;
                }

                lines.Add("m " + Identity(m.target) + " " + m.propertyPath + "=" + m.value + "|" + Identity(m.objectReference));
            }

            foreach (var added in PrefabUtility.GetAddedComponents(instance))
            {
                if (!(added.instanceComponent is WorldObject))
                {
                    lines.Add("+c " + PathOf(added.instanceComponent.transform, instance.transform) + " " + EditorJsonUtility.ToJson(added.instanceComponent));
                }
            }

            foreach (var removed in PrefabUtility.GetRemovedComponents(instance))
            {
                lines.Add("-c " + Identity(removed.assetComponent));
            }

            foreach (var added in PrefabUtility.GetAddedGameObjects(instance))
            {
                lines.Add("+g " + PathOf(added.instanceGameObject.transform, instance.transform) + " " + ContentOf(added.instanceGameObject));
            }

            foreach (var removed in PrefabUtility.GetRemovedGameObjects(instance))
            {
                lines.Add("-g " + Identity(removed.assetGameObject));
            }

            lines.Sort(System.StringComparer.Ordinal);
            return string.Join("\n", lines);
        }

        /// <summary>The content of a one-off object as text: every component below the root except the root's transform and its World Object.</summary>
        public static string ContentOf(GameObject root)
        {
            var sb = new StringBuilder();
            foreach (Component c in root.GetComponentsInChildren<Component>(true))
            {
                if (c == null || c is WorldObject || c == root.transform)
                {
                    continue;
                }

                sb.Append(PathOf(c.transform, root.transform)).Append(' ').Append(c.GetType().FullName).Append(' ');
                if (c is Transform)
                {
                    sb.Append(c.gameObject.activeSelf).Append(c.gameObject.layer).Append(c.gameObject.tag);
                }

                sb.Append(EditorJsonUtility.ToJson(c)).Append('\n');
            }

            return sb.ToString();
        }

        private int Index(string key, System.Func<GameObject> create)
        {
            if (_byKey.TryGetValue(key, out int index))
            {
                return index;
            }

            GameObject prefab = _write || key.StartsWith("p:", System.StringComparison.Ordinal) ? create() : null;
            if (_write && prefab == null)
            {
                return -1;
            }

            index = Prefabs.Count;
            Prefabs.Add(prefab);
            Keys.Add(key);
            _byKey.Add(key, index);
            return index;
        }

        private GameObject Generate(GameObject go, string fileName, bool variant)
        {
            string folder = Folder();
            if (folder == null)
            {
                return null;
            }

            string path = folder + "/" + fileName + ".prefab";
            _written.Add(path);
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (existing != null)
            {
                return existing; // the file name carries the content hash
            }

            if (variant)
            {
                // Saving an instance root as a new asset makes a variant of its prefab with the instance's overrides.
                return PrefabUtility.SaveAsPrefabAsset(go, path, out bool ok) is GameObject saved && ok ? saved : null;
            }

            GameObject copy = Object.Instantiate(go);
            try
            {
                copy.name = go.name;
                copy.hideFlags = HideFlags.None;
                copy.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                copy.transform.localScale = Vector3.one;
                copy.SetActive(true);
                return PrefabUtility.SaveAsPrefabAsset(copy, path, out bool ok) is GameObject saved && ok ? saved : null;
            }
            finally
            {
                Object.DestroyImmediate(copy);
            }
        }

        private string Folder()
        {
            if (_resolvedFolder != null)
            {
                return _resolvedFolder;
            }

            string data = _folder?.Invoke();
            if (data == null)
            {
                return null;
            }

            string folder = data + "/" + FolderName;
            if (!AssetDatabase.IsValidFolder(folder))
            {
                AssetDatabase.CreateFolder(data, FolderName);
            }

            _resolvedFolder = folder;
            return folder;
        }

        private static string Identity(Object obj)
        {
            if (obj == null)
            {
                return "-";
            }

            return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string guid, out long fileId) ? guid + ":" + fileId : obj.name + ":" + obj.GetType().Name;
        }

        private static string PathOf(Transform t, Transform root)
        {
            var sb = new StringBuilder();
            for (Transform p = t; p != null && p != root; p = p.parent)
            {
                sb.Insert(0, "/" + p.name + "#" + p.GetSiblingIndex());
            }

            return sb.ToString();
        }

        private static string Safe(string name)
        {
            var sb = new StringBuilder(name.Length);
            foreach (char ch in name)
            {
                sb.Append(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' ? ch : '_');
            }

            return sb.Length > 0 ? sb.ToString() : "Object";
        }
    }
}
