using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LowPolyWorldbuilder.Streaming
{
    /// <summary>Where a loaded world's runtime objects live (RT-04).</summary>
    public enum WorldContainerMode
    {
        /// <summary>A dedicated additive scene created for the world and unloaded with it (default).</summary>
        AdditiveScene = 0,

        /// <summary>A root object in the active scene (or under a given parent).</summary>
        ActiveScene = 1,
    }

    /// <summary>
    /// The runtime root of a loaded world (RT-04): a dedicated additive scene with one root object, or a root object in
    /// the active scene. Game scene objects are never touched; disposing removes everything the world created.
    /// </summary>
    public sealed class RuntimeContainer : IDisposable
    {
        private bool _disposed;

        private RuntimeContainer(GameObject root, Scene scene, bool ownsScene)
        {
            Root = root;
            Scene = scene;
            OwnsScene = ownsScene;
        }

        /// <summary>Root object of the world's runtime content.</summary>
        public GameObject Root { get; }

        /// <summary>The scene holding the root.</summary>
        public Scene Scene { get; }

        /// <summary>True if the container created (and will unload) its scene.</summary>
        public bool OwnsScene { get; }

        /// <summary>
        /// Creates a container. <see cref="WorldContainerMode.AdditiveScene"/> needs Play Mode or a player;
        /// <see cref="WorldContainerMode.ActiveScene"/> also works in Edit Mode (the editor's Streaming Preview, with
        /// <paramref name="hideFlags"/> DontSave).
        /// </summary>
        public static RuntimeContainer Create(string worldName, WorldContainerMode mode, Transform parent = null, HideFlags hideFlags = HideFlags.None)
        {
            string name = "LPW World " + worldName;
            if (mode == WorldContainerMode.AdditiveScene)
            {
                Scene scene = SceneManager.CreateScene(UniqueSceneName(name));
                var root = new GameObject(name);
                SceneManager.MoveGameObjectToScene(root, scene);
                return new RuntimeContainer(root, scene, true);
            }

            var go = new GameObject(name) { hideFlags = hideFlags };
            if (parent != null)
            {
                go.transform.SetParent(parent, false);
            }

            return new RuntimeContainer(go, go.scene, false);
        }

        /// <summary>Removes the root (and unloads the scene if the container owns it). Returns the unload operation, if any.</summary>
        public AsyncOperation Release()
        {
            if (_disposed)
            {
                return null;
            }

            _disposed = true;
            if (Root != null)
            {
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(Root);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(Root);
                }
            }

            if (OwnsScene && Scene.IsValid() && Scene.isLoaded)
            {
                return SceneManager.UnloadSceneAsync(Scene);
            }

            return null;
        }

        /// <summary>Same as <see cref="Release"/>, ignoring the operation.</summary>
        public void Dispose() => Release();

        private static string UniqueSceneName(string name)
        {
            string candidate = name;
            for (int i = 2; SceneManager.GetSceneByName(candidate).IsValid(); i++)
            {
                candidate = name + " (" + i + ")";
            }

            return candidate;
        }
    }
}
