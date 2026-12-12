using System.Collections.Generic;
using LowPolyWorldbuilder.Objects;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LowPolyWorldbuilder.Editor.Objects
{
    /// <summary>
    /// Editor auto-adoption of placed objects (T-29, PO-02): a GameObject with renderers dropped anywhere in a World Scene
    /// gets a <see cref="WorldObject"/> and moves under the world's <c>Objects</c> child, with a short notice. Children of
    /// <c>Objects</c> get the component where they stay. Cameras, lights, Low Poly Worldbuilder components (managers,
    /// zones, volumes) and objects without renderers are left alone. Duplicated objects get a new GUID. Undoable.
    /// </summary>
    [InitializeOnLoad]
    public static class ObjectAdoption
    {
        /// <summary>Name of the child of the World root that holds placed objects.</summary>
        public const string ObjectsRootName = "Objects";

        private const string UndoName = "Adopt Placed Object";

        static ObjectAdoption()
        {
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
        }

        /// <summary>True while automatic adoption is on (Project Settings may turn it off later; tests switch it off).</summary>
        public static bool Enabled
        {
            get => SessionState.GetBool("LPW.ObjectAdoption", true);
            set => SessionState.SetBool("LPW.ObjectAdoption", value);
        }

        /// <summary>
        /// Adopts the objects of one scene if it is a World Scene; returns how many objects got a World Object.
        /// </summary>
        /// <param name="scene">The scene.</param>
        /// <param name="notices">Receives one line per adopted object (optional).</param>
        public static int Adopt(Scene scene, List<string> notices = null)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return 0;
            }

            WorldAuthoring world = FindWorld(scene);
            if (world == null)
            {
                return 0;
            }

            int adopted = 0;
            Transform objectsRoot = world.transform.Find(ObjectsRootName);
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == world.gameObject || !IsCandidate(root))
                {
                    continue;
                }

                if (objectsRoot == null)
                {
                    var go = new GameObject(ObjectsRootName);
                    Undo.RegisterCreatedObjectUndo(go, UndoName);
                    Undo.SetTransformParent(go.transform, world.transform, UndoName);
                    go.transform.localPosition = Vector3.zero;
                    go.transform.localRotation = Quaternion.identity;
                    go.transform.localScale = Vector3.one;
                    objectsRoot = go.transform;
                }

                if (root.GetComponent<WorldObject>() == null)
                {
                    Undo.AddComponent<WorldObject>(root).EnsureGuid();
                }

                Undo.SetTransformParent(root.transform, objectsRoot, UndoName);
                adopted++;
                notices?.Add("'" + root.name + "' is now a placed object (moved under " + world.name + "/" + ObjectsRootName + ").");
            }

            if (objectsRoot != null)
            {
                for (int i = 0; i < objectsRoot.childCount; i++)
                {
                    GameObject child = objectsRoot.GetChild(i).gameObject;
                    if (child.GetComponent<WorldObject>() != null || (child.hideFlags & HideFlags.DontSave) != 0)
                    {
                        continue;
                    }

                    Undo.AddComponent<WorldObject>(child).EnsureGuid();
                    adopted++;
                    notices?.Add("'" + child.name + "' is now a placed object.");
                }
            }

            FixDuplicateGuids(scene);
            return adopted;
        }

        /// <summary>
        /// True if a root object should be adopted: it has a renderer, no camera or light, no Low Poly Worldbuilder
        /// component other than World Object, and is a normal saved object.
        /// </summary>
        public static bool IsCandidate(GameObject root)
        {
            if (root == null || root.hideFlags != HideFlags.None || root.CompareTag("EditorOnly") || root.GetComponentInChildren<Renderer>(true) == null ||
                root.GetComponentInChildren<Camera>(true) != null || root.GetComponentInChildren<Light>(true) != null ||
                root.GetComponentInChildren<ReflectionProbe>(true) != null)
            {
                return false;
            }

            foreach (MonoBehaviour b in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (b != null && !(b is WorldObject) && b.GetType().Namespace != null && b.GetType().Namespace.StartsWith("LowPolyWorldbuilder", System.StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Gives every World Object after the first with the same GUID (in hierarchy order) a new one.</summary>
        public static int FixDuplicateGuids(Scene scene)
        {
            var seen = new HashSet<string>();
            int fixedCount = 0;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (WorldObject o in root.GetComponentsInChildren<WorldObject>(true))
                {
                    if (string.IsNullOrEmpty(o.Guid))
                    {
                        Undo.RecordObject(o, UndoName);
                        o.EnsureGuid();
                        fixedCount++;
                    }
                    else if (seen.Contains(o.Guid))
                    {
                        Undo.RecordObject(o, UndoName);
                        o.RegenerateGuid();
                        fixedCount++;
                    }

                    seen.Add(o.Guid);
                }
            }

            return fixedCount;
        }

        private static WorldAuthoring FindWorld(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                var world = root.GetComponent<WorldAuthoring>();
                if (world != null)
                {
                    return world;
                }
            }

            return null;
        }

        private static void OnHierarchyChanged()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !Enabled || PrefabStageUtility.GetCurrentPrefabStage() != null)
            {
                return;
            }

            // Adopting changes the hierarchy again; that second event finds nothing left to adopt.
            var notices = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!string.IsNullOrEmpty(scene.path)) // World Scenes are saved; untitled scenes (tests, previews) are left alone
                {
                    Adopt(scene, notices);
                }
            }

            if (notices.Count == 0)
            {
                return;
            }

            foreach (string notice in notices)
            {
                Debug.Log("[LPW] " + notice);
            }

            SceneView view = SceneView.lastActiveSceneView;
            if (view != null)
            {
                view.ShowNotification(new GUIContent(notices.Count == 1 ? notices[0] : notices.Count + " objects are now placed objects."), 2.0);
            }
        }
    }
}
