using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Objects;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// Player builds (T-22, BK-06, RT-05): before the build, bakes the worlds its scenes use (incremental) and adds each
    /// archive to the build's <c>StreamingAssets/LowPolyWorldbuilder/&lt;guid&gt;.lpwa</c>, without copying anything into the
    /// project. While scenes are built, World Authoring components are stripped; a World Scene without a World Bootstrap
    /// gets one (as in Play Mode) when <see cref="WorldEditorSettings.StreamWorldScenes"/> is on.
    /// </summary>
    /// <remarks>
    /// Uses <see cref="BuildPlayerProcessor.PrepareForBuild"/> instead of <c>IPreprocessBuildWithReport</c>: it can add
    /// files to StreamingAssets of the build directly (DECISIONS T22-3).
    /// </remarks>
    public sealed class WorldBuildProcessor : BuildPlayerProcessor, IProcessSceneWithReport
    {
        /// <inheritdoc/>
        public override int callbackOrder => 0;

        /// <inheritdoc/>
        public override void PrepareForBuild(BuildPlayerContext buildPlayerContext)
        {
            string[] scenes = buildPlayerContext.BuildPlayerOptions.scenes;
            if (scenes == null || scenes.Length == 0)
            {
                scenes = EnabledBuildScenes();
            }

            List<WorldAsset> worlds = WorldsUsedBy(scenes);
            if (worlds.Count > 0 && BuildRequirements.KeepInstancingVariants())
            {
                WorldLog.Info("Build", "Set Project Settings > Graphics > BatchRendererGroup Variants to Keep All: without it, foliage and instanced objects are invisible in builds.");
            }

            foreach (WorldAsset world in worlds)
            {
                string archive = PrepareArchive(world, WorldEditorSettings.instance.BakeOnBuild);
                buildPlayerContext.AddAdditionalPathToStreamingAssets(archive, PlayerArchivePath(world));
                WorldLog.Info("Build", "Added " + world.name + " (" + (new FileInfo(archive).Length / 1048576.0).ToString("0.0") + " MB) to StreamingAssets.", world);
            }
        }

        /// <summary>Path of a world's archive inside StreamingAssets (matches <c>ArchivePaths.PlayerArchive</c>).</summary>
        public static string PlayerArchivePath(WorldAsset world) => ArchivePaths.StreamingFolder + "/" + world.Guid + ".lpwa";

        /// <summary>
        /// Bakes a world if <paramref name="bake"/> (incremental), checks that its archive is complete and returns its path.
        /// </summary>
        /// <exception cref="BuildFailedException">The bake was cancelled or the archive is missing or invalid.</exception>
        public static string PrepareArchive(WorldAsset world, bool bake)
        {
            if (bake)
            {
                if (BakeService.instance.IsRunning)
                {
                    BakeService.instance.Cancel();
                }

                BakeStatistics stats = BakeService.BakeNow(world, null, Application.isBatchMode ? null
                    : (System.Func<float, string, bool>)((p, phase) => EditorUtility.DisplayCancelableProgressBar("Baking " + world.name + " for the build", phase, p)));
                EditorUtility.ClearProgressBar();
                if (stats.Cancelled)
                {
                    throw new BuildFailedException("Geoshift: the bake of " + world.name + " was cancelled.");
                }
            }

            string archive = ArchivePaths.EditorArchive(world.Guid);
            string problem = BakeCommand.Validate(archive, out int entries);
            if (problem != null)
            {
                throw new BuildFailedException("Geoshift: world " + world.name + ": " + problem +
                                               (bake ? "" : " Bake it (Tools > Geoshift > Bake) or turn on Bake On Build."));
            }

            return archive;
        }

        /// <summary>The worlds referenced (directly or through dependencies) by the given scenes.</summary>
        public static List<WorldAsset> WorldsUsedBy(IEnumerable<string> scenePaths)
        {
            var worlds = new List<WorldAsset>();
            var paths = new List<string>(scenePaths);
            if (paths.Count == 0)
            {
                return worlds;
            }

            foreach (string dependency in AssetDatabase.GetDependencies(paths.ToArray(), true))
            {
                if (AssetDatabase.GetMainAssetTypeAtPath(dependency) == typeof(WorldAsset))
                {
                    var world = AssetDatabase.LoadAssetAtPath<WorldAsset>(dependency);
                    if (world != null && !worlds.Contains(world))
                    {
                        worlds.Add(world);
                    }
                }
            }

            worlds.Sort((a, b) => string.CompareOrdinal(a.Guid, b.Guid));
            return worlds;
        }

        /// <inheritdoc/>
        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null && !BuildPipeline.isBuildingPlayer)
            {
                return; // entering Play Mode: WorldPlayModeBridge handles it
            }

            ProcessForBuild(scene, WorldEditorSettings.instance.StreamWorldScenes);
        }

        /// <summary>
        /// Strips the authoring components of a scene being built (RT-05); with <paramref name="addBootstraps"/>, a world
        /// without a World Bootstrap gets one on the authoring object. Returns the number of stripped components.
        /// </summary>
        public static int ProcessForBuild(Scene scene, bool addBootstraps)
        {
            var bootstraps = new List<WorldBootstrap>();
            var authoring = new List<WorldAuthoring>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                bootstraps.AddRange(root.GetComponentsInChildren<WorldBootstrap>(true));
                authoring.AddRange(root.GetComponentsInChildren<WorldAuthoring>(true));
            }

            foreach (WorldAuthoring a in authoring)
            {
                WorldAsset world = a.Asset;
                GameObject go = a.gameObject;
                bool streamed = bootstraps.Exists(b => b.World == world);
                a.ReleaseContext();
                Object.DestroyImmediate(a);
                if (addBootstraps && world != null && !streamed && go.activeInHierarchy)
                {
                    bootstraps.Add(go.AddComponent<WorldBootstrap>());
                    bootstraps[bootstraps.Count - 1].World = world;
                    streamed = true;
                }

                if (streamed && world != null)
                {
                    // Merged and Instanced objects come from the baked chunks (T-29); their authoring copies are not built.
                    foreach (var o in ObjectRegistryStore.BakedObjectsIn(scene, ObjectRegistryStore.BakedGuids(world)))
                    {
                        if (o != null)
                        {
                            Object.DestroyImmediate(o.gameObject);
                        }
                    }

                    // Spawned dynamic objects come from spawn records (T-32).
                    foreach (var d in ObjectRegistryStore.SpawnedObjectsIn(scene))
                    {
                        if (d != null)
                        {
                            Object.DestroyImmediate(d.gameObject);
                        }
                    }
                }
            }

            return authoring.Count;
        }

        private static string[] EnabledBuildScenes()
        {
            var list = new List<string>();
            foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes)
            {
                if (s.enabled)
                {
                    list.Add(s.path);
                }
            }

            return list.ToArray();
        }
    }
}
