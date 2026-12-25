using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Debugging;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace LowPolyWorldbuilder.Editor.Benchmarks
{
    /// <summary>
    /// T-22 review gate (RT-18, BK-06): builds a hilly 1 × 1 km World Scene under <see cref="Folder"/>, bakes it, builds a
    /// Windows player of that scene (the build adds the archive and turns the World Scene into a streamed one), runs the
    /// player headless along a fixed path with a <see cref="StreamingTraceRecorder"/> and keeps its trace. The PlayMode test
    /// <c>PlayerParityPlayModeTests</c> then runs the same scene in Editor Play Mode and compares both traces.
    /// </summary>
    /// <remarks>
    /// Run with <c>-executeMethod LowPolyWorldbuilder.Editor.Benchmarks.PlayerStreamingCheck.RunFromCommandLine -quit</c>
    /// (about 3 to 6 minutes). The world lives in the project's data folder (not in the tool repository); delete
    /// <see cref="Folder"/> to remove it.
    /// </remarks>
    public static class PlayerStreamingCheck
    {
        /// <summary>Folder of the check world and scene.</summary>
        public const string Folder = PackagePaths.DefaultWorldDataFolder + "/LPW Player Check";

        /// <summary>World and scene name.</summary>
        public const string WorldName = "PlayerCheckWorld";

        /// <summary>The check scene.</summary>
        public const string ScenePath = Folder + "/" + WorldName + ".unity";

        /// <summary>The fixed path (x, z) the recorder visits.</summary>
        public static readonly float2[] Path =
        {
            new float2(0f, 0f), new float2(-380f, -380f), new float2(-380f, 360f), new float2(390f, 360f), new float2(390f, -370f),
            new float2(60f, -90f), new float2(0f, 0f),
        };

        /// <summary>Folder of the traces and player log (<c>&lt;project&gt;/Logs/LPW/PlayerCheck</c>).</summary>
        public static string OutputFolder => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", "LPW", "PlayerCheck");

        /// <summary>The player's trace.</summary>
        public static string PlayerTracePath => System.IO.Path.Combine(OutputFolder, "player_trace.txt");

        /// <summary>The editor's trace (written by the PlayMode test).</summary>
        public static string EditorTracePath => System.IO.Path.Combine(OutputFolder, "editor_trace.txt");

        /// <summary>Batch-mode entry point.</summary>
        public static void RunFromCommandLine()
        {
            int code = 0;
            try
            {
                code = Run() ? 0 : 1;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                code = 1;
            }

            EditorApplication.Exit(code);
        }

        /// <summary>Creates the world and scene, bakes, builds the player and records its trace. True on success.</summary>
#if !GEOSHIFT_PACKAGE
        [MenuItem("Window/Geoshift/Development/Run Player Streaming Check (T-22)")]
#endif
        public static bool Run()
        {
            Directory.CreateDirectory(OutputFolder);
            var log = new StringBuilder();
            var clock = Stopwatch.StartNew();
            WorldAsset world = CreateCheckScene();
            log.AppendLine("scene ready " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");

            // Command-line bake (the CI path) produces and validates the archive.
            int bake = BakeCommand.RunWithArgs(new[] { "-lpwWorld", AssetDatabase.GetAssetPath(world), "-lpwClean" });
            log.AppendLine("BakeCommand exit code " + bake + " at " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
            if (bake != 0)
            {
                Debug.LogError("[Geoshift] Player check: bake failed.");
                return false;
            }

            // Unity refuses build paths inside Library; the player goes next to the traces (Logs is not imported).
            string playerFolder = System.IO.Path.Combine(OutputFolder, "Player");
            string exe = System.IO.Path.Combine(playerFolder, "LPWPlayerCheck.exe");
            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = exe,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None,
            });
            if (report == null)
            {
                Debug.LogError("[Geoshift] Player check: the build did not start.\n" + log);
                return false;
            }

            log.AppendLine("build " + report.summary.result + " in " + report.summary.totalTime.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s, " +
                           (report.summary.totalSize / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB");
            if (report.summary.result != BuildResult.Succeeded)
            {
                Debug.LogError("[Geoshift] Player check: build failed.\n" + log);
                return false;
            }

            string archive = System.IO.Path.Combine(playerFolder, "LPWPlayerCheck_Data", "StreamingAssets", WorldBuildProcessor.PlayerArchivePath(world));
            log.AppendLine("archive in the build: " + File.Exists(archive));
            if (File.Exists(PlayerTracePath))
            {
                File.Delete(PlayerTracePath);
            }

            var start = new ProcessStartInfo(exe, "-batchmode -nographics " + StreamingTraceRecorder.TraceArgument + " \"" + PlayerTracePath + "\" -logFile \"" +
                                                  System.IO.Path.Combine(OutputFolder, "player.log") + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            var run = Stopwatch.StartNew();
            using (Process player = Process.Start(start))
            {
                if (player == null || !player.WaitForExit(10 * 60 * 1000))
                {
                    player?.Kill();
                    Debug.LogError("[Geoshift] Player check: the player did not finish.\n" + log);
                    return false;
                }

                log.AppendLine("player exit code " + player.ExitCode + " after " + run.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
            }

            bool ok = File.Exists(PlayerTracePath) && !File.ReadAllText(PlayerTracePath).Contains("ERROR") && !File.ReadAllText(PlayerTracePath).Contains("TIMEOUT");
            log.AppendLine("player trace " + (ok ? "written" : "missing or failed") + ": " + PlayerTracePath);
            File.WriteAllText(System.IO.Path.Combine(OutputFolder, "check.log"), log.ToString());
            Debug.Log("[Geoshift] Player streaming check:\n" + log);
            return ok;
        }

        /// <summary>Creates (or recreates) the check world, its settings and its World Scene with the recorder.</summary>
        public static WorldAsset CreateCheckScene()
        {
            if (AssetDatabase.IsValidFolder(Folder))
            {
                AssetDatabase.DeleteAsset(Folder);
            }

            WorldAsset world = CreateHillyWorld(Folder, WorldName, new int2(8, 8), 35f, 20261209u, lodLevels: 3, farTileChunks: 4);

            // Streaming settings that make the path load, switch LODs and unload: 220 m view, 64 m collision.
            var settings = ScriptableObject.CreateInstance<WorldSettings>();
            settings.Values.Radii = new LayerRadii { TerrainVisual = 220f, TerrainCollision = 64f };
            settings.Values.Lod.Lod1Distance = 90f;
            settings.Values.Lod.Lod2Distance = 160f;
            settings.Values.FarDistance = 1500f;
            AssetDatabase.CreateAsset(settings, Folder + "/PlayerCheckSettings.asset");
            world.SettingsOverride = settings;
            EditorUtility.SetDirty(world);
            AssetDatabase.SaveAssets();

            // A World Scene as the wizard makes it (no World Bootstrap: the build adds one), plus the recorder on the camera.
            Scene scene = WorldCreator.CreateScene(world, ScenePath);
            Camera camera = Camera.main;
            var recorder = camera.gameObject.AddComponent<StreamingTraceRecorder>();
            foreach (float2 p in Path)
            {
                recorder.Checkpoints.Add(new Vector3(p.x, 60f, p.y));
            }

            camera.farClipPlane = 2000f;
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            return AssetDatabase.LoadAssetAtPath<WorldAsset>(Folder + "/" + WorldName + ".asset");
        }

        /// <summary>
        /// Creates a world asset with synthetic hills over <paramref name="tiles"/> tiles of 128 m (tests and checks).
        /// </summary>
        public static WorldAsset CreateHillyWorld(string folder, string name, int2 tiles, float hills, uint seed, int lodLevels = 1, int farTileChunks = 0)
        {
            WorldAsset asset = WorldCreator.Create(new WorldCreationSettings
            {
                Name = name,
                Folder = folder,
                TileCount = tiles,
                TileSize = 128,
                StartState = WorldStartState.Empty,
                CreateScene = false,
            });
            string assetPath = AssetDatabase.GetAssetPath(asset);
            float half = math.cmax(tiles) * 64f;
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(seed, half, 0, Allocator.Persistent);
            try
            {
                source.SolidGround = true;
                source.GroundY = -8f;
                source.HillAmplitude = hills;
                asset.GroundBrickY = source.GroundBrickY(asset.VoxelSize, FieldConstants.BrickSize);
                asset.LodLevels = lodLevels;
                asset.FarTileChunks = farTileChunks;
                EditorUtility.SetDirty(asset);
                AssetDatabase.SaveAssets();
                using (var scope = new NativeScope("CreateHillyWorld"))
                using (var storage = new WorldStorage(asset, new WorldDataStore(asset.GetDataFolderPath())))
                {
                    TerrainField field = storage.CreateField(scope, 1 << 16);
                    try
                    {
                        IntAabb all = source.BrickBounds(asset.VoxelSize, field.BrickSize);
                        int2 brickHalf = tiles / 2 * asset.TileSizeBricks;
                        var bounds = new IntAabb(new int3(-brickHalf.x, all.Min.y, -brickHalf.y), new int3(brickHalf.x - 1, all.Max.y, brickHalf.y - 1));
                        FieldGenerator.Generate(field, source, bounds);
                        storage.SaveAll(field);
                    }
                    finally
                    {
                        field.Dispose();
                    }
                }
            }
            finally
            {
                source.Dispose();
            }

            AssetDatabase.Refresh();
            return AssetDatabase.LoadAssetAtPath<WorldAsset>(assetPath);
        }
    }
}
