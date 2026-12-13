using System.Collections.Generic;
using LowPolyWorldbuilder.Elements;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Streaming.Assets;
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

                objectsRoot ??= ObjectsRoot(world, true);

                if (root.GetComponent<WorldObject>() == null)
                {
                    Undo.AddComponent<WorldObject>(root).EnsureGuid();
                }

                AddElement(root);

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
                    AddElement(child);
                    adopted++;
                    notices?.Add("'" + child.name + "' is now a placed object.");
                }
            }

            FixDuplicateGuids(scene);
            return adopted;
        }

        /// <summary>The world's <c>Objects</c> child, created (undoably) if <paramref name="create"/> is set; else null if missing.</summary>
        public static Transform ObjectsRoot(WorldAuthoring world, bool create)
        {
            Transform root = world != null ? world.transform.Find(ObjectsRootName) : null;
            if (root != null || !create || world == null)
            {
                return root;
            }

            var go = new GameObject(ObjectsRootName);
            Undo.RegisterCreatedObjectUndo(go, UndoName);
            Undo.SetTransformParent(go.transform, world.transform, UndoName);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            return go.transform;
        }

        /// <summary>
        /// True if a root object should be adopted: it has a renderer or is a world element (T-30, <see cref="IsElement"/>),
        /// has no camera or directional light, no Low Poly Worldbuilder component other than World Object and World Element,
        /// and is a normal saved object.
        /// </summary>
        public static bool IsCandidate(GameObject root)
        {
            if (root == null || root.hideFlags != HideFlags.None || root.CompareTag("EditorOnly") || root.GetComponentInChildren<Camera>(true) != null ||
                (root.GetComponentInChildren<Renderer>(true) == null && !IsElement(root)))
            {
                return false;
            }

            foreach (Light light in root.GetComponentsInChildren<Light>(true))
            {
                if (light.type == LightType.Directional)
                {
                    return false; // the sun stays a scene-wide object
                }
            }

            foreach (MonoBehaviour b in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (b != null && !(b is WorldObject) && !(b is WorldElement) && b.GetType().Namespace != null &&
                    b.GetType().Namespace.StartsWith("LowPolyWorldbuilder", System.StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// True if an object holds a world element (WE-01): a point, spot or area light, particle system, VFX graph,
        /// volume, audio source or reverb zone, reflection or light probe, or decal projector.
        /// </summary>
        public static bool IsElement(GameObject root)
        {
            foreach (Component c in root.GetComponentsInChildren<Component>(true))
            {
                if (c is Light light ? light.type != LightType.Directional : c != null && s_ElementTypes.Contains(c.GetType().FullName))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Gives an element its World Element with rule defaults: a global volume loads Always, looping ambient audio loads
        /// By distance at its audible range; everything else loads With chunk. Returns false if the object is no element.
        /// </summary>
        public static bool AddElement(GameObject root)
        {
            if (root.GetComponent<WorldElement>() != null || !IsElement(root))
            {
                return false;
            }

            var element = Undo.AddComponent<WorldElement>(root);
            foreach (Component c in root.GetComponentsInChildren<Component>(true))
            {
                if (c != null && c.GetType().FullName == "UnityEngine.Rendering.Volume" && c.GetType().GetProperty("isGlobal")?.GetValue(c) is bool global && global)
                {
                    element.LoadRule = ElementLoadRule.Always;
                    return true;
                }

                if (c is AudioSource audio && audio.loop)
                {
                    element.LoadRule = ElementLoadRule.ByDistance;
                    element.LoadDistance = audio.maxDistance;
                }
            }

            return true;
        }

        private static readonly HashSet<string> s_ElementTypes = new HashSet<string>
        {
            "UnityEngine.ParticleSystem", "UnityEngine.AudioSource", "UnityEngine.AudioReverbZone", "UnityEngine.ReflectionProbe", "UnityEngine.LightProbeGroup",
            "UnityEngine.Rendering.Volume", "UnityEngine.Rendering.Universal.DecalProjector", "UnityEngine.VFX.VisualEffect",
        };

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
