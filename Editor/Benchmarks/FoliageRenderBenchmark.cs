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
using LowPolyWorldbuilder.Foliage;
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
    /// T-24 review gate (FO-32): builds a hilly 1 × 1 km World Scene with mixed foliage from the nature pack (dense grass
    /// around the centre, bushes, trees with three LODs), bakes it, builds a Windows player and runs it windowed at
    /// 1920 × 1080 with a <see cref="FoliageBenchmarkRecorder"/> that turns the camera once around. The report goes to
    /// <c>Docs/Benchmarks/T-24_Foliage.md</c>.
    /// </summary>
    /// <remarks>
    /// Run with <c>-executeMethod LowPolyWorldbuilder.Editor.Benchmarks.FoliageRenderBenchmark.RunFromCommandLine -quit</c>
    /// (without <c>-nographics</c>). The world lives in the project's data folder; delete <see cref="Folder"/> to remove it.
    /// </remarks>
    public static class FoliageRenderBenchmark
    {
        /// <summary>Folder of the benchmark world, scene and foliage types.</summary>
        public const string Folder = PackagePaths.DefaultWorldDataFolder + "/LPW Foliage Benchmark";

        /// <summary>World and scene name.</summary>
        public const string WorldName = "FoliageBenchWorld";

        /// <summary>The benchmark scene.</summary>
        public const string ScenePath = Folder + "/" + WorldName + ".unity";

        /// <summary>The benchmark world asset.</summary>
        public const string WorldPath = Folder + "/" + WorldName + ".asset";

        /// <summary>Grass instances per square metre within <see cref="GrassRadius"/>.</summary>
        public const float GrassDensity = 28f;

        /// <summary>Radius of the grass disc around the centre.</summary>
        public const float GrassRadius = 180f;

        /// <summary>Bushes per square metre within <see cref="BushRadius"/>.</summary>
        public const float BushDensity = 0.8f;

        /// <summary>Radius of the bush disc.</summary>
        public const float BushRadius = 420f;

        /// <summary>Trees per square metre over the whole world.</summary>
        public const float TreeDensity = 0.04f;

        private static readonly string[] TypePaths =
        {
            Folder + "/Foliage/Grass Foliage.asset", Folder + "/Foliage/Bush Foliage.asset", Folder + "/Foliage/Tree Foliage.asset",
        };

        private const uint Seed = 20261210u;
        private const float Hills = 18f;
        private const int Tiles = 8;

        /// <summary>Folder of the report and the player (<c>&lt;project&gt;/Logs/LPW/FoliageBenchmark</c>).</summary>
        public static string OutputFolder => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", "LPW", "FoliageBenchmark");

        /// <summary>Batch-mode entry point.</summary>
        public static void RunFromCommandLine()
        {
            int code;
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

        /// <summary>Creates the world, bakes, builds and runs the player and writes the report. True on success.</summary>
#if !GEOSHIFT_PACKAGE
        [MenuItem("Window/Geoshift/Development/Run Foliage Render Benchmark (T-24)")]
#endif
        public static bool Run()
        {
            if (!FoliagePackAssets.Available)
            {
                Debug.LogError("[Geoshift] Foliage benchmark: the Low Poly Nature Pack - Lite is not imported.");
                return false;
            }

            Directory.CreateDirectory(OutputFolder);
            var log = new StringBuilder();
            var clock = Stopwatch.StartNew();
            CreateScene(out long instances, out FoliageType[] types);
            log.AppendLine("scene ready " + Seconds(clock) + " s, " + instances.ToString("N0", CultureInfo.InvariantCulture) + " instances");

            int bake = BakeCommand.RunWithArgs(new[] { "-lpwWorld", WorldPath, "-lpwClean" });
            log.AppendLine("BakeCommand exit code " + bake + " at " + Seconds(clock) + " s");
            if (bake != 0)
            {
                Debug.LogError("[Geoshift] Foliage benchmark: bake failed.\n" + log);
                return false;
            }

            string playerFolder = Path.Combine(OutputFolder, "Player");
            string exe = Path.Combine(playerFolder, "LPWFoliageBenchmark.exe");
            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = exe,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None,
            });
            if (report == null || report.summary.result != BuildResult.Succeeded)
            {
                Debug.LogError("[Geoshift] Foliage benchmark: build failed.\n" + log);
                return false;
            }

            log.AppendLine("build " + report.summary.totalTime.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
            string reportPath = Path.Combine(OutputFolder, "player_report.txt");
            if (File.Exists(reportPath))
            {
                File.Delete(reportPath);
            }

            var start = new ProcessStartInfo(exe, "-screen-width 1920 -screen-height 1080 -screen-fullscreen 0 " + FoliageBenchmarkRecorder.ReportArgument + " \"" + reportPath +
                                                  "\" -logFile \"" + Path.Combine(OutputFolder, "player.log") + "\"")
            {
                UseShellExecute = false,
            };
            using (Process player = Process.Start(start))
            {
                if (player == null || !player.WaitForExit(8 * 60 * 1000))
                {
                    player?.Kill();
                    Debug.LogError("[Geoshift] Foliage benchmark: the player did not finish.\n" + log);
                    return false;
                }
            }

            string result = File.Exists(reportPath) ? File.ReadAllText(reportPath) : "ERROR no report";
            for (int i = 0; i < types.Length; i++)
            {
                // Reload after the scene switch and the bake unloaded unused assets.
                types[i] = AssetDatabase.LoadAssetAtPath<FoliageType>(TypePaths[i]);
            }

            WriteReport(result, instances, types, log.ToString());
            Debug.Log("[Geoshift] Foliage benchmark:\n" + log + result);
            return !result.Contains("ERROR");
        }

        /// <summary>Creates (or recreates) the benchmark world with its foliage and its World Scene with the recorder.</summary>
        public static WorldAsset CreateScene(out long instances, out FoliageType[] types)
        {
            if (AssetDatabase.IsValidFolder(Folder))
            {
                AssetDatabase.DeleteAsset(Folder);
            }

            WorldAsset world = PlayerStreamingCheck.CreateHillyWorld(Folder, WorldName, new int2(Tiles, Tiles), Hills, Seed, lodLevels: 3, farTileChunks: 4);
            types = FoliagePackAssets.CreateTypes(Folder + "/Foliage");
            types[0].DrawDistance = 150f;
            types[1].DrawDistance = 300f;
            types[2].DrawDistance = 1000f;
            foreach (FoliageType t in types)
            {
                EditorUtility.SetDirty(t);
                world.RegisterFoliageType(t);
            }

            var settings = ScriptableObject.CreateInstance<WorldSettings>();
            settings.Values.Radii = new LayerRadii { TerrainVisual = 1200f, TerrainCollision = 64f, Foliage = 1100f };
            settings.Values.FarDistance = 2000f;
            settings.Values.Foliage.ShadowDistance = 80f;
            AssetDatabase.CreateAsset(settings, Folder + "/FoliageBenchSettings.asset");
            world.SettingsOverride = settings;
            EditorUtility.SetDirty(world);
            AssetDatabase.SaveAssets();
            instances = GenerateFoliage(world);

            Scene scene = WorldCreator.CreateScene(world, ScenePath);
            Camera camera = Camera.main;
            camera.transform.position = new Vector3(0f, GroundHeight(float2.zero) + 10f, 0f);
            camera.farClipPlane = 2500f;
            camera.gameObject.AddComponent<FoliageBenchmarkRecorder>();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            return world;
        }

        /// <summary>The synthetic ground height (same source as <see cref="PlayerStreamingCheck.CreateHillyWorld"/>).</summary>
        public static float GroundHeight(float2 xz)
        {
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(Seed, Tiles * 64f, 0, Allocator.Temp);
            try
            {
                source.SolidGround = true;
                source.GroundY = -8f;
                source.HillAmplitude = Hills;
                return source.Height(xz);
            }
            finally
            {
                source.Dispose();
            }
        }

        private static long GenerateFoliage(WorldAsset world)
        {
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(Seed, Tiles * 64f, 0, Allocator.Persistent);
            source.SolidGround = true;
            source.GroundY = -8f;
            source.HillAmplitude = Hills;
            try
            {
                using (var scope = new NativeScope("FoliageBenchmark"))
                using (var storage = new WorldStorage(world, new WorldDataStore(world.GetDataFolderPath())))
                using (FoliageGrid grid = storage.CreateFoliage(scope))
                {
                    float half = Tiles * 64f - 1f;
                    var rng = new Rng(Seed, 7u);
                    uint seed = 1u;
                    Scatter(grid, source, ref rng, ref seed, 0, GrassDensity, math.min(GrassRadius, half), half);
                    Scatter(grid, source, ref rng, ref seed, 1, BushDensity, math.min(BushRadius, half), half);
                    Scatter(grid, source, ref rng, ref seed, 2, TreeDensity, float.MaxValue, half);
                    storage.SaveFoliage(grid);
                    return grid.Count;
                }
            }
            finally
            {
                source.Dispose();
            }
        }

        private static void Scatter(FoliageGrid grid, SyntheticTerrainSource source, ref Rng rng, ref uint seed, int type, float density, float radius, float half)
        {
            float extent = math.min(radius, half);
            long count = (long)(density * 4f * extent * extent);
            for (long i = 0; i < count; i++)
            {
                float2 xz = rng.NextFloat2() * (2f * extent) - extent;
                if (math.lengthsq(xz) > radius * radius)
                {
                    continue;
                }

                float y = source.Height(xz);
                float3 normal = math.normalize(new float3(source.Height(xz - new float2(0.5f, 0f)) - source.Height(xz + new float2(0.5f, 0f)), 1f,
                    source.Height(xz - new float2(0f, 0.5f)) - source.Height(xz + new float2(0f, 0.5f))));
                quaternion rotation = quaternion.RotateY(rng.NextFloat(0f, 2f * math.PI));
                float s = type == 2 ? rng.NextFloat(0.8f, 1.25f) : rng.NextFloat(0.7f, 1.3f);
                grid.Add(new float3(xz.x, y, xz.y), type, 0, rotation, new float3(s), normal, Hash.Hash32(seed++));
            }
        }

        private static void WriteReport(string result, long instances, FoliageType[] types, string log)
        {
            string docs = Path.Combine(Application.dataPath, "LowPolyWorldbuilder", "Docs", "Benchmarks", "T-24_Foliage.md");
            var sb = new StringBuilder();
            sb.AppendLine("# T-24 Foliage rendering benchmark");
            sb.AppendLine();
            sb.AppendLine("Generated by `FoliageRenderBenchmark` (" + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "). Windows player,");
            sb.AppendLine("1920 × 1080 windowed, VSync off. The camera stands 10 m above the centre of a hilly 1 × 1 km world and turns once around in 30 s.");
            sb.AppendLine();
            sb.AppendLine("| Type | Prefab | Instances per m² | Area | Draw distance | Shadows | LODs |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            sb.AppendLine(Row(types[0], GrassDensity, "disc r " + GrassRadius + " m"));
            sb.AppendLine(Row(types[1], BushDensity, "disc r " + BushRadius + " m"));
            sb.AppendLine(Row(types[2], TreeDensity, "whole world"));
            sb.AppendLine();
            sb.AppendLine("Total instances: " + instances.ToString("N0", CultureInfo.InvariantCulture) + ". Foliage shadow distance 80 m.");
            sb.AppendLine();
            sb.AppendLine("```");
            sb.Append(result);
            sb.AppendLine("```");
            sb.AppendLine();
            sb.AppendLine("Run log:");
            sb.AppendLine();
            sb.AppendLine("```");
            sb.Append(log);
            sb.AppendLine("```");
            File.WriteAllText(docs, sb.ToString());
        }

        private static string Row(FoliageType t, float density, string area)
        {
            FoliageMeshSet m = t.Variants[0].Meshes;
            int tris = 0;
            foreach (FoliageMeshPart p in m.Lods[0].Parts)
            {
                tris += p.Mesh != null ? (int)p.Mesh.GetIndexCount(p.SubMesh) / 3 : 0;
            }

            return "| " + t.name + " | " + t.Variants[0].Prefab.name + " (" + tris + " triangles at LOD0) | " + density.ToString(CultureInfo.InvariantCulture) + " | " + area +
                   " | " + t.DrawDistance + " m | " + t.CastShadows + " | " + m.LodCount + " |";
        }

        private static string Seconds(Stopwatch clock) => clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
    }
}
