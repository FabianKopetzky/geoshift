using LowPolyWorldbuilder.Core;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Keeps every enabled <see cref="WorldAuthoring"/> loaded in Edit Mode and Play Mode (T-07): creates its
    /// <see cref="AuthoringContext"/>, drives meshing from the scene view camera (Edit Mode) or the main camera
    /// (Play Mode), saves changed tiles when the scene is saved, and releases everything before a domain reload.
    /// This is the only place that distinguishes Edit Mode from Play Mode. It holds no state of its own: each
    /// context lives on its <see cref="WorldAuthoring"/>.
    /// </summary>
    [InitializeOnLoad]
    public static class EditorWorldHost
    {
        static EditorWorldHost()
        {
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += SaveAndReleaseAll;
            EditorApplication.quitting += ReleaseAll;
            EditorSceneManager.sceneSaved += OnSceneSaved;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        /// <summary>Loads, updates or releases the contexts of all world roots. Runs every editor update.</summary>
        public static void Tick()
        {
            foreach (WorldAuthoring world in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Exclude))
            {
                Refresh(world);
            }
        }

        /// <summary>
        /// Makes sure a world root has a current context and advances its meshing by one step.
        /// </summary>
        /// <returns>The context, or null if the world cannot be loaded (no asset, or the asset is not saved yet).</returns>
        public static AuthoringContext Refresh(WorldAuthoring world)
        {
            if (world == null || !world.isActiveAndEnabled)
            {
                return null;
            }

            if (world.Context != null && world.ContextAsset != world.Asset)
            {
                world.ReleaseContext();
            }

            // In Play Mode a World Bootstrap for the same world (or the one the Play Mode bridge adds, T-22) streams the
            // baked data; the authoring view steps aside so the terrain is not drawn twice (DECISIONS.md T17-6).
            if (Application.isPlaying && (RuntimeStreams(world.Asset) || Baking.WorldPlayModeBridge.StreamsInPlayMode(world.Asset)))
            {
                SaveIfChanged(world); // Edit Mode reloads the world from disk afterwards
                world.ReleaseContext();
                return null;
            }

            if (world.Context == null)
            {
                string folder = world.Asset != null ? world.Asset.GetDataFolderPath() : null;
                if (folder == null)
                {
                    return null;
                }

                world.SetContext(new AuthoringContext(world.Asset, folder, world.transform, WorldResources.Load().TerrainShader), world.Asset);
                StrokeJournal.OnWorldLoaded(world.Context); // T-42: crash recovery
                ExtentUndoSync.Of(world.Context); // undo and redo of added or removed tiles
            }

            AuthoringContext context = world.Context;
            if (StreamingPreview.IsPreviewing(world.Asset))
            {
                context.MeshView.Visible = false; // the preview shows the baked world instead (T-22)
            }

            long before = context.MeshView.TotalSectionsMeshed;
            float3 viewer = ViewerPosition();
            context.Update(viewer);
            EditorFoliageView foliage = FoliageViewOf(context);
            foliage.Visible = (foliage.LayerVisible || Application.isPlaying) && !StreamingPreview.IsPreviewing(world.Asset);
            bool foliageChanged = foliage.Update(viewer);
            if (!Application.isPlaying && (context.MeshView.TotalSectionsMeshed != before || foliageChanged))
            {
                SceneView.RepaintAll();
            }

            return context;
        }

        /// <summary>The world's foliage view (T-24), created on first use.</summary>
        public static EditorFoliageView FoliageViewOf(AuthoringContext context) => context.GetOrCreateService(c => new EditorFoliageView(c));

        /// <summary>Releases every loaded world (unsaved changes are lost; scene saves write them first).</summary>
        public static void ReleaseAll()
        {
            foreach (WorldAuthoring world in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Include))
            {
                world.ReleaseContext();
            }
        }

        /// <summary>
        /// Saves changed tiles, then releases every world. Runs before a domain reload (script changes, entering Play
        /// Mode), which would otherwise discard unsaved terrain and foliage edits.
        /// </summary>
        public static void SaveAndReleaseAll()
        {
            foreach (WorldAuthoring world in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Include))
            {
                SaveIfChanged(world);
                world.ReleaseContext();
            }
        }

        /// <summary>
        /// Saves the changed tiles (terrain and foliage) of every loaded world. Runs when Play Mode is entered: with
        /// domain reload disabled (Enter Play Mode Options) no reload saves them, and Play Mode releases the editor copy
        /// of a streamed world, so Edit Mode reloads it from disk afterwards.
        /// </summary>
        public static void SaveAll()
        {
            foreach (WorldAuthoring world in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Include))
            {
                SaveIfChanged(world);
            }
        }

        private static void SaveIfChanged(WorldAuthoring world)
        {
            if (world.Context != null && world.Context.HasUnsavedChanges)
            {
                world.Context.Save();
                StrokeJournal.Discard(world.Asset);
            }

            SaveAssetIfDirty(world);
        }

        /// <summary>Writes the world asset when it changed (its tile list after adding or removing tiles), with the data.</summary>
        private static void SaveAssetIfDirty(WorldAuthoring world)
        {
            if (world.Asset != null && !Application.isPlaying && EditorUtility.IsDirty(world.Asset))
            {
                AssetDatabase.SaveAssetIfDirty(world.Asset);
            }
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode)
            {
                SaveAll();
            }
        }

        private static bool RuntimeStreams(WorldAsset asset)
        {
            foreach (WorldBootstrap bootstrap in Object.FindObjectsByType<WorldBootstrap>(FindObjectsInactive.Exclude))
            {
                if (bootstrap.isActiveAndEnabled && bootstrap.World == asset)
                {
                    return true;
                }
            }

            return false;
        }

        private static float3 ViewerPosition()
        {
            if (Application.isPlaying && Camera.main != null)
            {
                return Camera.main.transform.position;
            }

            SceneView view = SceneView.lastActiveSceneView;
            return view != null && view.camera != null ? (float3)view.camera.transform.position : float3.zero;
        }

        private static void OnSceneSaved(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (WorldAuthoring world in root.GetComponentsInChildren<WorldAuthoring>())
                {
                    if (world.Context != null)
                    {
                        world.Context.Save();
                        StrokeJournal.Discard(world.Asset);
                    }

                    SaveAssetIfDirty(world);
                }
            }
        }
    }
}
