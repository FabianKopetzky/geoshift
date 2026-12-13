using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Objects;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// Play Mode flow (T-22, BK-05, RT-05): before Play Mode starts, bakes the changed chunks of every world in the open
    /// scenes (with a cancellable progress bar; cancelling stays in Edit Mode). In Play Mode, World Scenes without a World
    /// Bootstrap get one, so the baked world streams around the main camera exactly as in a player (RT-18) and the
    /// authoring view steps aside. Both are options on <i>Project Settings &gt; Low Poly Worldbuilder</i>.
    /// </summary>
    [InitializeOnLoad]
    public static class WorldPlayModeBridge
    {
        /// <summary>Name of the object that carries an added World Bootstrap.</summary>
        public const string BootstrapObjectName = "LPW Play Mode Streaming";

        static WorldPlayModeBridge()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        /// <summary>Seconds the last Play Mode bake check took (all worlds), or -1.</summary>
        public static double LastBakeSeconds => SessionState.GetFloat("LPW.PlayModeBakeSeconds", -1f);

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            WorldEditorSettings settings = WorldEditorSettings.instance;
            if (change == PlayModeStateChange.ExitingEditMode && settings.BakeBeforePlayMode)
            {
                List<WorldAsset> worlds = WorldsInOpenScenes();
                if (worlds.Count > 0 && !BakeChanged(worlds, true, out double seconds))
                {
                    Debug.Log("[LPW] Play Mode cancelled: the bake was cancelled or failed.");
                    EditorApplication.isPlaying = false;
                }
            }
            else if (change == PlayModeStateChange.EnteredPlayMode && settings.StreamWorldScenes)
            {
                AddBootstraps();
                HideBakedObjects();
            }
        }

        /// <summary>The worlds of enabled World Authoring and World Bootstrap components in the open scenes.</summary>
        public static List<WorldAsset> WorldsInOpenScenes()
        {
            var worlds = new List<WorldAsset>();
            foreach (WorldAuthoring a in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Exclude))
            {
                if (a.isActiveAndEnabled && a.Asset != null && !worlds.Contains(a.Asset))
                {
                    worlds.Add(a.Asset);
                }
            }

            foreach (WorldBootstrap b in Object.FindObjectsByType<WorldBootstrap>(FindObjectsInactive.Exclude))
            {
                if (b.isActiveAndEnabled && b.World != null && !worlds.Contains(b.World))
                {
                    worlds.Add(b.World);
                }
            }

            return worlds;
        }

        /// <summary>
        /// Bakes the changed chunks of each world (incremental; an unchanged world only hashes its chunks). A background
        /// bake is cancelled first. Returns false if the user cancelled or a bake failed.
        /// </summary>
        /// <param name="worlds">The worlds.</param>
        /// <param name="showProgress">Show a cancellable progress bar.</param>
        /// <param name="seconds">Total time.</param>
        public static bool BakeChanged(IReadOnlyList<WorldAsset> worlds, bool showProgress, out double seconds)
        {
            var clock = Stopwatch.StartNew();
            if (BakeService.instance.IsRunning)
            {
                BakeService.instance.Cancel();
            }

            bool ok = true;
            try
            {
                for (int i = 0; i < worlds.Count && ok; i++)
                {
                    WorldAsset world = worlds[i];
                    string fingerprint = SourceFingerprint.Compute(world);
                    if (fingerprint != null && fingerprint == SourceFingerprint.Read(world))
                    {
                        WorldLog.Info("Bake", "Play Mode: " + world.name + " unchanged since its last bake (source files, settings and archive).", world);
                        continue;
                    }

                    string title = "Baking " + world.name + " for Play Mode";
                    BakeStatistics stats = BakeService.BakeNow(world, null, showProgress
                        ? (p, phase) => EditorUtility.DisplayCancelableProgressBar(title, phase, p)
                        : (System.Func<float, string, bool>)null);
                    ok = !stats.Cancelled;
                    if (ok)
                    {
                        SourceFingerprint.Write(world, SourceFingerprint.Compute(world));
                    }

                    WorldLog.Info("Bake", "Play Mode: " + world.name + " " + stats.DirtyChunks + " of " + stats.TotalChunks + " chunks rebaked in " +
                                          stats.TotalSeconds.ToString("0.00") + " s", world);
                }
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                ok = false;
            }
            finally
            {
                if (showProgress)
                {
                    EditorUtility.ClearProgressBar();
                }
            }

            seconds = clock.Elapsed.TotalSeconds;
            SessionState.SetFloat("LPW.PlayModeBakeSeconds", (float)seconds);
            if (ok && worlds.Count > 0)
            {
                Debug.Log("[LPW] Play Mode bake check: " + worlds.Count + " world(s) in " + seconds.ToString("0.00") + " s");
            }

            return ok;
        }

        /// <summary>
        /// True if <paramref name="asset"/> streams from its bake in this Play Mode session: the option is on and the world
        /// has an archive. The authoring view then stays unloaded (see <c>EditorWorldHost</c>).
        /// </summary>
        public static bool StreamsInPlayMode(WorldAsset asset) =>
            Application.isPlaying && asset != null && WorldEditorSettings.instance.StreamWorldScenes && File.Exists(ArchivePaths.EditorArchive(asset.Guid));

        /// <summary>
        /// Adds a World Bootstrap for every World Authoring of the loaded scenes whose world has no bootstrap yet and has
        /// been baked. Returns how many were added.
        /// </summary>
        public static int AddBootstraps()
        {
            int added = 0;
            var bootstraps = Object.FindObjectsByType<WorldBootstrap>(FindObjectsInactive.Include);
            foreach (WorldAuthoring a in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Exclude))
            {
                if (!a.isActiveAndEnabled || a.Asset == null || HasBootstrap(bootstraps, a.Asset) || !File.Exists(ArchivePaths.EditorArchive(a.Asset.Guid)))
                {
                    continue;
                }

                var go = new GameObject(BootstrapObjectName);
                SceneManager.MoveGameObjectToScene(go, a.gameObject.scene);
                go.AddComponent<WorldBootstrap>().World = a.Asset;
                added++;
            }

            return added;
        }

        /// <summary>
        /// Deactivates the authoring copies of placed objects that stream from the bake (Merged and Instanced, T-29) in the
        /// worlds that stream in this Play Mode session, so they are not drawn twice. Play Mode changes are reverted on exit.
        /// Returns how many were hidden.
        /// </summary>
        public static int HideBakedObjects()
        {
            int hidden = 0;
            foreach (WorldAuthoring a in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Exclude))
            {
                if (!a.isActiveAndEnabled || !StreamsInPlayMode(a.Asset))
                {
                    continue;
                }

                foreach (var o in ObjectRegistryStore.BakedObjectsIn(a.gameObject.scene, ObjectRegistryStore.BakedGuids(a.Asset)))
                {
                    if (o.gameObject.activeSelf)
                    {
                        o.gameObject.SetActive(false);
                        hidden++;
                    }
                }

                foreach (var d in ObjectRegistryStore.SpawnedObjectsIn(a.gameObject.scene))
                {
                    d.gameObject.SetActive(false); // spawned from its record when the home chunk loads (T-32)
                    hidden++;
                }
            }

            return hidden;
        }

        private static bool HasBootstrap(WorldBootstrap[] bootstraps, WorldAsset asset)
        {
            foreach (WorldBootstrap b in bootstraps)
            {
                if (b != null && b.World == asset && b.enabled)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
