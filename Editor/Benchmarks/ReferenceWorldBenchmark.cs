using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Debugging;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Elements;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Zones;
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
    /// T-43 reference world (requirements 6.1) and performance run. Generates a 4 × 4 km world at 1 m voxels with
    /// mountains, cliffs, overhangs, cave systems, 1.5 million foliage instances, 20,000 placed objects (rocks, trees,
    /// plants and lamp elements), 40 zones and map markers, bakes it (BK-09: full and incremental), measures the editor
    /// (NF-P06: World Scene open time, navigation frame time) and runs a Windows development player with a
    /// <see cref="WorldBenchmarkRecorder"/> that spawns 200 dynamic objects (NF-P01 to NF-P05, NF-P08). The report goes to
    /// <c>Docs/Benchmarks/T-43_ReferenceWorld.md</c>.
    /// </summary>
    /// <remarks>
    /// Run with <c>-executeMethod LowPolyWorldbuilder.Editor.Benchmarks.ReferenceWorldBenchmark.RunFromCommandLine -quit</c>
    /// (without <c>-nographics</c>), or create the world only with <see cref="CreateWorld"/> (the opt-in Play Mode audits
    /// use it). The world lives in <see cref="Folder"/>; delete the folder to remove it.
    /// </remarks>
    public static class ReferenceWorldBenchmark
    {
        /// <summary>Folder of the reference world, its scene and its assets.</summary>
        public const string Folder = PackagePaths.DefaultWorldDataFolder + "/LPW Reference World";

        /// <summary>World and scene name.</summary>
        public const string WorldName = "ReferenceWorld";

        /// <summary>The reference World Scene.</summary>
        public const string ScenePath = Folder + "/" + WorldName + ".unity";

        /// <summary>The reference world asset.</summary>
        public const string WorldPath = Folder + "/" + WorldName + ".asset";

        /// <summary>Grass per square metre within <see cref="GrassRadius"/> of the centre.</summary>
        public const float GrassDensity = 5f;

        /// <summary>Radius of the grass meadow around the centre.</summary>
        public const float GrassRadius = 235f;

        /// <summary>Bushes per square metre over the whole world.</summary>
        public const float BushDensity = 0.03f;

        /// <summary>Foliage trees per square metre over the whole world.</summary>
        public const float TreeDensity = 0.01f;

        /// <summary>Placed objects (rocks, trees, plants, lamps).</summary>
        public const int ObjectCount = 20000;

        /// <summary>Lamp elements (GameObject mode with a light) among the objects.</summary>
        public const int LampCount = 100;

        /// <summary>Zones: a 6 × 6 grid of regions and 4 cave zones.</summary>
        public const int ZoneCount = 40;

        /// <summary>Spherical caves under the surface (generator) and carved cave systems with entrances.</summary>
        public const int Caves = 30, CaveSystems = 24;

        /// <summary>Cliffs and rock overhangs.</summary>
        public const int Cliffs = 16, Overhangs = 30;

        private const uint Seed = 20261219u;
        private const int Tiles = 32;
        private const float Half = Tiles * 64f;

        /// <summary>Folder of the player and its raw report (<c>&lt;project&gt;/Logs/LPW/ReferenceWorld</c>).</summary>
        public static string OutputFolder => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", "LPW", "ReferenceWorld");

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

        /// <summary>Batch-mode entry point that only creates (and bakes) the reference world.</summary>
        public static void CreateFromCommandLine()
        {
            int code = 0;
            try
            {
                var log = new StringBuilder();
                WorldAsset world = CreateWorld(log);
                BakeStatistics full = Bake(world, true);
                code = full.Cancelled ? 1 : 0;
                Debug.Log("[Geoshift] Reference world created:\n" + log);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                code = 1;
            }

            EditorApplication.Exit(code);
        }

        /// <summary>Creates the world, bakes it, measures the editor, builds and runs the player and writes the report.</summary>
#if !GEOSHIFT_PACKAGE
        [MenuItem("Window/Geoshift/Development/Run Reference World Benchmark (T-43)")]
#endif
        public static bool Run()
        {
            if (!FoliagePackAssets.Available)
            {
                Debug.LogError("[Geoshift] Reference world: the Low Poly Nature Pack - Lite is not imported.");
                return false;
            }

            Directory.CreateDirectory(OutputFolder);
            var log = new StringBuilder();
            var ci = CultureInfo.InvariantCulture;
            var clock = Stopwatch.StartNew();
            WorldAsset world = CreateWorld(log);
            log.AppendLine("world created in " + Seconds(clock) + " s");

            // BK-09: full bake, then a single-chunk edit and the incremental bake.
            BakeStatistics full = Bake(world, true);
            string archive = ArchivePaths.EditorArchive(world.Guid);
            long archiveBytes = File.Exists(archive) ? new FileInfo(archive).Length : 0;
            int entries = 0;
            string problem = full.Cancelled ? "bake cancelled" : BakeCommand.Validate(archive, out entries);
            if (problem != null)
            {
                Debug.LogError("[Geoshift] Reference world: " + problem + "\n" + log);
                return false;
            }

            string fullRow = string.Format(ci, "| Full bake | {0:F1} s, {1:N0} chunks, {2:N0} triangles (hash {3:F1} s, mesh {4:F1} s, archive {5:F1} s) |",
                full.TotalSeconds, full.TotalChunks, full.Triangles, full.HashSeconds, full.MeshSeconds, full.AssembleSeconds);
            File.WriteAllText(Path.Combine(OutputFolder, "full_bake_row.md"), fullRow);
            log.AppendLine(string.Format(ci, "full bake {0:F1} s ({1} chunks), archive {2:F1} MB, {3} entries", full.TotalSeconds, full.TotalChunks, archiveBytes / 1048576.0, entries));
            return Measure(log, fullRow);
        }

        /// <summary>
        /// Batch-mode entry point that only builds and runs the player on the existing bake and logs its report (for
        /// iterating on runtime costs; the Markdown report is not rewritten).
        /// </summary>
        public static void PlayerFromCommandLine()
        {
            int code = 1;
            try
            {
                var log = new StringBuilder();
                string result = RunPlayer(log);
                Debug.Log("[Geoshift] Reference world player run:\n" + log + result);
                code = result.StartsWith("ERROR", StringComparison.Ordinal) ? 1 : 0;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            EditorApplication.Exit(code);
        }

        /// <summary>
        /// Batch-mode entry point that measures an existing reference world again (bakes after an edit, editor, player)
        /// and rewrites the report; the full bake row comes from the last full run.
        /// </summary>
        public static void MeasureFromCommandLine()
        {
            int code;
            try
            {
                EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                string row = Path.Combine(OutputFolder, "full_bake_row.md");
                code = Measure(new StringBuilder(), File.Exists(row) ? File.ReadAllText(row) : "| Full bake | not measured in this run |") ? 0 : 1;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                code = 1;
            }

            EditorApplication.Exit(code);
        }

        private static bool Measure(StringBuilder log, string fullRow)
        {
            var ci = CultureInfo.InvariantCulture;
            WorldAsset world = AssetDatabase.LoadAssetAtPath<WorldAsset>(WorldPath);
            string archive = ArchivePaths.EditorArchive(world.Guid);
            // NF-P06: World Scene open time and an editor navigation pass. First, so the bakes below find the field in
            // memory as they do while someone works in the editor (BK-09 measures the bake, not a cold disk read).
            EditorResult editor = MeasureEditor();
            log.AppendLine(string.Format(ci, "editor: scene {0:F2} s, world data {1:F2} s, first terrain {2:F2} s, field loaded {3:F2} s, all meshed {4:F2} s; navigation {5:F1} fps median, {6:F1} fps 1% low, {7} frames",
                editor.SceneSeconds, editor.ContextSeconds, editor.FirstSeconds, editor.LoadedSeconds, editor.OpenSeconds, editor.FpsMedian, editor.FpsLow, editor.Frames));

            var wall = Stopwatch.StartNew(); // BK-09 counts from the click: object collection and hashing included
            BakeStatistics again = Bake(world, false);
            double againWall = wall.Elapsed.TotalSeconds;
            double editMs = EditOneChunk(world);
            wall.Restart();
            BakeStatistics incremental = Bake(world, false);
            double incrementalWall = wall.Elapsed.TotalSeconds;
            long archiveBytes = File.Exists(archive) ? new FileInfo(archive).Length : 0;
            Debug.Log("[Geoshift] Reference world: bakes done");
            log.AppendLine(string.Format(ci, "bakes: unchanged {0:F2} s, one chunk edited {1:F2} s ({2} chunks); archive {3:F1} MB",
                againWall, incrementalWall, incremental.DirtyChunks, archiveBytes / 1048576.0));

            Debug.Log("[Geoshift] Reference world: editor measured. " + log);
            string result = RunPlayer(log);
            WriteReport(AssetDatabase.LoadAssetAtPath<WorldAsset>(WorldPath), fullRow, again, againWall, incremental, incrementalWall, editMs, archiveBytes, editor, result, log.ToString());
            Debug.Log("[Geoshift] Reference world benchmark:\n" + log + result);
            return !result.Contains("ERROR");
        }

        /// <summary>
        /// Creates (or recreates) the reference world: terrain, foliage, zones, the World Scene with its objects, lamps,
        /// markers and the benchmark recorder. Leaves the World Scene open.
        /// </summary>
        public static WorldAsset CreateWorld(StringBuilder log)
        {
            var clock = Stopwatch.StartNew();
            if (AssetDatabase.IsValidFolder(Folder))
            {
                AssetDatabase.DeleteAsset(Folder);
            }

            FoliagePackAssets.EnsureFolder(Folder);
            WorldAsset asset = WorldCreator.Create(new WorldCreationSettings
            {
                Name = WorldName, Folder = Folder, TileCount = new int2(Tiles, Tiles), TileSize = 128, StartState = WorldStartState.Empty, CreateScene = false,
            });
            string assetPath = AssetDatabase.GetAssetPath(asset);
            SyntheticTerrainSource source = Source(Allocator.Persistent);
            try
            {
                asset.GroundBrickY = source.GroundBrickY(asset.VoxelSize, FieldConstants.BrickSize);
                asset.LodLevels = 4;
                asset.FarTileChunks = 8;
                EditorUtility.SetDirty(asset);
                AssetDatabase.SaveAssets();
                using (var scope = new NativeScope("ReferenceWorld"))
                using (var storage = new WorldStorage(asset, new WorldDataStore(asset.GetDataFolderPath())))
                {
                    TerrainField field = storage.CreateField(scope, 1 << 20);
                    try
                    {
                        IntAabb all = source.BrickBounds(asset.VoxelSize, field.BrickSize);
                        int2 brickHalf = Tiles / 2 * new int2(asset.TileSizeBricks);
                        FieldGenerator.Generate(field, source, new IntAabb(new int3(-brickHalf.x, all.Min.y, -brickHalf.y), new int3(brickHalf.x - 1, all.Max.y, brickHalf.y - 1)));
                        log.AppendLine(string.Format(CultureInfo.InvariantCulture, "terrain generated: {0:N0} bricks ({1:N0} dense) in {2} s", field.BrickCount, field.DenseBrickCount, Seconds(clock)));
                        Sculpt(field, scope, source, log);
                        storage.SaveAll(field);
                    }
                    finally
                    {
                        field.Dispose();
                    }

                    ZoneSet zones = storage.LoadZones();
                    AddZones(zones, source);
                    storage.SaveZones(zones);
                }
            }
            finally
            {
                source.Dispose();
            }

            AssetDatabase.Refresh();
            asset = AssetDatabase.LoadAssetAtPath<WorldAsset>(assetPath);
            FoliageType[] types = FoliagePackAssets.CreateTypes(Folder + "/Foliage");
            types[0].DrawDistance = 180f;
            types[1].DrawDistance = 300f;
            types[2].DrawDistance = 1000f;
            foreach (FoliageType t in types)
            {
                EditorUtility.SetDirty(t);
                asset.RegisterFoliageType(t);
            }

            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            long foliage = GenerateFoliage(asset);
            log.AppendLine(string.Format(CultureInfo.InvariantCulture, "foliage: {0:N0} instances at {1} s", foliage, Seconds(clock)));

            Scene scene = WorldCreator.CreateScene(asset, ScenePath);
            int objects = PlaceObjects(scene);
            Camera camera = Camera.main;
            camera.transform.position = new Vector3(0f, GroundHeight(float2.zero) + 12f, 0f);
            camera.farClipPlane = 3000f;
            camera.gameObject.AddComponent<WorldBenchmarkRecorder>();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            log.AppendLine(string.Format(CultureInfo.InvariantCulture, "scene: {0:N0} objects (incl. {1} lamps), {2} zones, markers, at {3} s", objects, LampCount, ZoneCount, Seconds(clock)));
            Debug.Log("[Geoshift] Reference world: " + log);
            return AssetDatabase.LoadAssetAtPath<WorldAsset>(WorldPath);
        }

        /// <summary>The reference terrain source (hills up to 150 m, caves); dispose it.</summary>
        private static SyntheticTerrainSource Source(Allocator allocator)
        {
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(Seed, Half, Caves, allocator);
            source.SolidGround = true;
            source.GroundY = -8f;
            return source;
        }

        /// <summary>Ground height of the generated terrain before sculpting.</summary>
        public static float GroundHeight(float2 xz)
        {
            SyntheticTerrainSource source = Source(Allocator.Temp);
            try
            {
                return source.Height(xz);
            }
            finally
            {
                source.Dispose();
            }
        }

        /// <summary>Cliffs, overhangs (rock shelves on slopes) and cave systems with entrances.</summary>
        private static void Sculpt(TerrainField field, NativeScope scope, SyntheticTerrainSource source, StringBuilder log)
        {
            var clock = Stopwatch.StartNew();
            var rng = new Rng(Seed, 43u);
            int cliffs = 0, overhangs = 0, tunnels = 0;
            using (var runner = new FieldOpRunner(scope))
            {
                for (int i = 0; i < Cliffs; i++)
                {
                    float2 start = rng.NextFloat2() * (2f * Half - 400f) - (Half - 200f);
                    float2 dir = math.normalize(rng.NextFloat2() * 2f - 1f + new float2(0.01f, 0f));
                    var nodes = new float3[4];
                    var heights = new float[4];
                    for (int n = 0; n < nodes.Length; n++)
                    {
                        float2 xz = start + dir * (n * 35f) + new float2(-dir.y, dir.x) * rng.NextFloat(-8f, 8f);
                        nodes[n] = new float3(xz.x, source.Height(xz), xz.y);
                        heights[n] = rng.NextFloat(25f, 45f);
                    }

                    CliffShapeSettings shape = CliffShapeSettings.Default;
                    shape.Seed = rng.NextUInt();
                    CliffOp cliff = CliffOp.Create(nodes, heights, shape, CliffOpMode.Lift, field.VoxelSize);
                    if (cliff.FitToTerrain(field))
                    {
                        runner.Apply(field, cliff);
                        cliffs++;
                    }
                }

                for (int i = 0; i < Overhangs; i++)
                {
                    // A flat rock shelf sticking out of a slope: solid above air.
                    float2 xz = rng.NextFloat2() * (2f * Half - 200f) - (Half - 100f);
                    float2 downhill = new float2(source.Height(xz + new float2(1f, 0f)) - source.Height(xz - new float2(1f, 0f)),
                        source.Height(xz + new float2(0f, 1f)) - source.Height(xz - new float2(0f, 1f)));
                    downhill = math.lengthsq(downhill) > 1e-6f ? -math.normalize(downhill) : new float2(1f, 0f);
                    float y = source.Height(xz);
                    float3 center = new float3(xz.x + downhill.x * 6f, y + rng.NextFloat(3f, 6f), xz.y + downhill.y * 6f);
                    quaternion yaw = quaternion.RotateY(math.atan2(downhill.x, downhill.y));
                    EllipsoidOp shelf = EllipsoidOp.Create(center, new float3(rng.NextFloat(6f, 12f), rng.NextFloat(1.5f, 3f), rng.NextFloat(8f, 14f)), yaw,
                        CaveShapeSettings.Default, CaveOpMode.Add, field.VoxelSize);
                    runner.Apply(field, shelf);
                    overhangs++;
                }

                for (int i = 0; i < CaveSystems; i++)
                {
                    // An entrance in the surface, a tunnel winding down and a branch.
                    float2 xz = rng.NextFloat2() * (2f * Half - 300f) - (Half - 150f);
                    float3 p = new float3(xz.x, source.Height(xz) - 1f, xz.y);
                    float heading = rng.NextFloat(0f, 2f * math.PI);
                    var positions = new List<float3>();
                    var radii = new List<float>();
                    for (int n = 0; n < 8; n++)
                    {
                        positions.Add(p);
                        radii.Add(rng.NextFloat(3f, 5f));
                        heading += rng.NextFloat(-0.6f, 0.6f);
                        p += new float3(math.sin(heading) * 14f, -rng.NextFloat(2f, 6f), math.cos(heading) * 14f);
                    }

                    runner.Apply(field, CapsuleSweepOp.Create(positions, radii, CaveShapeSettings.Default, CaveOpMode.Subtract, field.VoxelSize));
                    var branch = new List<float3> { positions[4] };
                    var branchRadii = new List<float> { 3f };
                    float3 b = positions[4];
                    float branchHeading = heading + 1.6f;
                    for (int n = 0; n < 4; n++)
                    {
                        b += new float3(math.sin(branchHeading) * 12f, -2f, math.cos(branchHeading) * 12f);
                        branch.Add(b);
                        branchRadii.Add(rng.NextFloat(2.5f, 4f));
                    }

                    runner.Apply(field, CapsuleSweepOp.Create(branch, branchRadii, CaveShapeSettings.Default, CaveOpMode.Subtract, field.VoxelSize));
                    tunnels++;
                }
            }

            log.AppendLine(string.Format(CultureInfo.InvariantCulture, "sculpted: {0} cliffs, {1} overhangs, {2} cave systems (+{3} closed caves) in {4} s",
                cliffs, overhangs, tunnels, Caves, Seconds(clock)));
        }

        private static void AddZones(ZoneSet zones, SyntheticTerrainSource source)
        {
            float cell = 2f * Half / 6f;
            for (int z = 0; z < 6; z++)
            {
                for (int x = 0; x < 6; x++)
                {
                    float2 min = new float2(-Half + x * cell, -Half + z * cell);
                    var zone = new ZoneDefinition { Name = "Region " + (char)('A' + z) + (x + 1), Priority = 0, Feather = 8f };
                    zone.Shapes.Add(ZoneShape.CreatePolygon(new[] { min, min + new float2(cell, 0f), min + cell, min + new float2(0f, cell) }, -100f, 400f));
                    zones.Add(zone);
                }
            }

            for (int i = 0; i < 4; i++)
            {
                float2 xz = new float2(i % 2 == 0 ? -300f : 300f, i < 2 ? -300f : 300f);
                var cave = new ZoneDefinition { Name = "Cave " + (i + 1), Priority = 5, Feather = 2f };
                cave.Shapes.Add(ZoneShape.CreateBox(new float3(xz.x, source.Height(xz) - 25f, xz.y), new float3(60f, 30f, 60f), i * 20f));
                zones.Add(cave);
            }
        }

        private static long GenerateFoliage(WorldAsset world)
        {
            SyntheticTerrainSource source = Source(Allocator.Persistent);
            try
            {
                using (var scope = new NativeScope("ReferenceWorldFoliage"))
                using (var storage = new WorldStorage(world, new WorldDataStore(world.GetDataFolderPath())))
                using (FoliageGrid grid = storage.CreateFoliage(scope))
                {
                    var rng = new Rng(Seed, 7u);
                    uint seed = 1u;
                    Scatter(grid, source, ref rng, ref seed, 0, GrassDensity, GrassRadius);
                    Scatter(grid, source, ref rng, ref seed, 1, BushDensity, float.MaxValue);
                    Scatter(grid, source, ref rng, ref seed, 2, TreeDensity, float.MaxValue);
                    storage.SaveFoliage(grid);
                    return grid.Count;
                }
            }
            finally
            {
                source.Dispose();
            }
        }

        private static void Scatter(FoliageGrid grid, SyntheticTerrainSource source, ref Rng rng, ref uint seed, int type, float density, float radius)
        {
            float extent = math.min(radius, Half - 1f);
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
                float s = type == 2 ? rng.NextFloat(0.8f, 1.25f) : rng.NextFloat(0.7f, 1.3f);
                grid.Add(new float3(xz.x, y, xz.y), type, 0, quaternion.RotateY(rng.NextFloat(0f, 2f * math.PI)), new float3(s), normal, Hash.Hash32(seed++));
            }
        }

        /// <summary>Rocks, trees and plants from the nature pack over the whole world, lamps near the centre, map markers.</summary>
        private static int PlaceObjects(Scene scene)
        {
            string pack = FoliagePackAssets.PackFolder;
            var rocks = new[] { Load(pack + "/Rocks/LP_Rock_01.prefab"), Load(pack + "/Rocks/LP_Rock_02.prefab"), Load(pack + "/Rocks/LP_Rock_03.prefab") };
            var trees = new[] { Load(pack + "/Trees/Trees_01/LP_Tree_02.prefab"), Load(pack + "/Trees/Trees_01/LP_Tree_05.prefab"), Load(pack + "/Trees/Palm_Trees/LP_Palm_Tree_01.prefab") };
            var plants = new[] { Load(pack + "/Vegetation/Plant_02.prefab"), Load(pack + "/Vegetation/Plant_03.prefab") };
            GameObject lamp = CreateLampPrefab();
            var container = new GameObject("Reference Objects");
            SceneManager.MoveGameObjectToScene(container, scene);
            SyntheticTerrainSource source = Source(Allocator.Temp);
            var rng = new Rng(Seed, 20000u);
            int placed = 0;
            try
            {
                for (int i = 0; i < ObjectCount; i++)
                {
                    GameObject prefab;
                    float2 xz;
                    float sink = 0f;
                    if (i < LampCount)
                    {
                        prefab = lamp;
                        xz = (rng.NextFloat2() * 2f - 1f) * 400f;
                    }
                    else
                    {
                        int kind = i % 10;
                        prefab = kind < 6 ? rocks[i % rocks.Length] : kind < 9 ? trees[i % trees.Length] : plants[i % plants.Length];
                        // Denser near the centre: half of everything within 800 m.
                        float extent = i % 2 == 0 ? 800f : Half - 20f;
                        xz = (rng.NextFloat2() * 2f - 1f) * extent;
                        sink = kind < 6 ? 0.3f : 0f;
                    }

                    var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                    go.transform.SetParent(container.transform, false);
                    go.transform.SetPositionAndRotation(new Vector3(xz.x, source.Height(xz) - sink, xz.y), Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f));
                    float scale = rng.NextFloat(0.7f, 1.6f);
                    go.transform.localScale = new Vector3(scale, scale, scale);
                    go.AddComponent<WorldObject>().EnsureGuid();
                    placed++;
                }

                var markerType = ScriptableObject.CreateInstance<MapMarkerType>();
                AssetDatabase.CreateAsset(markerType, Folder + "/Reference Marker.asset");
                for (int i = 0; i < 24; i++)
                {
                    float2 xz = (rng.NextFloat2() * 2f - 1f) * (Half - 100f);
                    var marker = new GameObject("Marker " + (i + 1));
                    SceneManager.MoveGameObjectToScene(marker, scene);
                    marker.transform.position = new Vector3(xz.x, source.Height(xz), xz.y);
                    MapMarker m = marker.AddComponent<MapMarker>();
                    m.Type = markerType;
                    m.Text = "Place " + (i + 1);
                }
            }
            finally
            {
                source.Dispose();
            }

            return placed;
        }

        private static GameObject Load(string path)
        {
            GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (go == null)
            {
                throw new FileNotFoundException("Nature pack prefab missing: " + path);
            }

            return go;
        }

        private static GameObject CreateLampPrefab()
        {
            var root = new GameObject("LPW Reference Lamp");
            try
            {
                var light = root.AddComponent<Light>();
                light.type = LightType.Point;
                light.range = 10f;
                light.intensity = 2f;
                light.shadows = LightShadows.None;
                root.AddComponent<WorldElement>();
                return PrefabUtility.SaveAsPrefabAsset(root, Folder + "/LPW Reference Lamp.prefab");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static BakeStatistics Bake(WorldAsset world, bool clean)
        {
            // The scene and asset work above can leave a destroyed instance behind: bake the asset on disk.
            world = world != null ? world : AssetDatabase.LoadAssetAtPath<WorldAsset>(WorldPath);
            if (clean)
            {
                BakeService.Clean(world);
            }

            return BakeService.BakeNow(world);
        }

        /// <summary>Raises one voxel column in a chunk near the centre through the open world's authoring context.</summary>
        private static double EditOneChunk(WorldAsset asset)
        {
            WorldAuthoring authoring = UnityEngine.Object.FindAnyObjectByType<WorldAuthoring>();
            AuthoringContext context = EditorWorldHost.Refresh(authoring);
            if (context == null)
            {
                throw new InvalidOperationException("The reference World Scene is not open.");
            }

            var clock = Stopwatch.StartNew();
            var voxel = new int3(20, 0, 20);
            voxel.y = (int)math.floor(GroundHeight(new float2(voxel.x, voxel.z))) + 1;
            context.Field.SetVoxel(voxel, Voxel.FromDistance(-0.9f, 2));
            context.Field.CommitEdits();
            return clock.Elapsed.TotalMilliseconds;
        }

        private struct EditorResult
        {
            public double OpenSeconds, SceneSeconds, ContextSeconds, FirstSeconds, LoadedSeconds, FpsMedian, FpsLow;
            public int Frames;
        }

        /// <summary>
        /// Opens the World Scene from an empty scene and waits until the terrain around the viewer is meshed (open time),
        /// then moves a camera 1.2 km across the world, updating the editor's terrain and foliage views and rendering at
        /// 1920 × 1080 each step (a batch-mode stand-in for Scene view navigation).
        /// </summary>
        private static EditorResult MeasureEditor()
        {
            var result = new EditorResult();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorUtility.UnloadUnusedAssetsImmediate();
            GC.Collect();
            var clock = Stopwatch.StartNew();
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            result.SceneSeconds = clock.Elapsed.TotalSeconds;
            WorldAuthoring authoring = UnityEngine.Object.FindAnyObjectByType<WorldAuthoring>();
            float3 viewer = new float3(0f, GroundHeight(float2.zero) + 30f, 0f);
            AuthoringContext context = EditorWorldHost.Refresh(authoring);
            result.ContextSeconds = clock.Elapsed.TotalSeconds;
            EditorFoliageView foliage = EditorWorldHost.FoliageViewOf(context);
            foliage.Visible = true;
            int guard = 0;
            long meshedAtStart = context.MeshView.TotalSectionsMeshed;
            do
            {
                context.Update(viewer);
                foliage.Update(viewer);
                if (result.FirstSeconds == 0 && context.MeshView.TotalSectionsMeshed - meshedAtStart >= 64)
                {
                    result.FirstSeconds = clock.Elapsed.TotalSeconds; // the terrain around the viewer is visible
                }

                if (result.LoadedSeconds == 0 && !context.IsLoading)
                {
                    result.LoadedSeconds = clock.Elapsed.TotalSeconds; // every tile in memory (lazy loading, T-43)
                }
            }
            while ((context.MeshView.PendingCount > 0 || context.IsBusy || context.IsLoading) && ++guard < 1000000);

            result.OpenSeconds = clock.Elapsed.TotalSeconds;

            var cameraObject = new GameObject("LPW Editor Benchmark Camera");
            var target = new RenderTexture(1920, 1080, 24);
            try
            {
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.farClipPlane = 3000f;
                camera.targetTexture = target;
                var frames = new List<double>();
                for (int i = 0; i < 400; i++)
                {
                    float x = i * 3f;
                    viewer = new float3(x, GroundHeight(new float2(x, 0f)) + 30f, 0f);
                    var frame = Stopwatch.StartNew();
                    context.Update(viewer);
                    foliage.Update(viewer);
                    camera.transform.SetPositionAndRotation(viewer, Quaternion.Euler(20f, 90f + 30f * math.sin(i * 0.05f), 0f));
                    camera.Render();
                    frames.Add(frame.Elapsed.TotalMilliseconds);
                }

                frames.Sort();
                result.Frames = frames.Count;
                result.FpsMedian = 1000.0 / frames[frames.Count / 2];
                result.FpsLow = 1000.0 / frames[frames.Count - 1 - frames.Count / 100];
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(cameraObject);
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
            }

            return result;
        }

        private static string RunPlayer(StringBuilder log)
        {
            string playerFolder = Path.Combine(OutputFolder, "Player");
            string exe = Path.Combine(playerFolder, "LPWReferenceWorld.exe");
            bool frameTiming = PlayerSettings.enableFrameTimingStats;
            PlayerSettings.enableFrameTimingStats = true;
            BuildReport report;
            try
            {
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    locationPathName = exe,
                    target = BuildTarget.StandaloneWindows64,
                    targetGroup = BuildTargetGroup.Standalone,
                    options = BuildOptions.Development, // render counters and GC per frame need a development player
                });
            }
            finally
            {
                PlayerSettings.enableFrameTimingStats = frameTiming;
            }

            if (report == null || report.summary.result != BuildResult.Succeeded)
            {
                return "ERROR build failed\n";
            }

            log.AppendLine("player build " + report.summary.totalTime.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
            string reportPath = Path.Combine(OutputFolder, "player_report.txt");
            if (File.Exists(reportPath))
            {
                File.Delete(reportPath);
            }

            var start = new ProcessStartInfo(exe, "-screen-width 1920 -screen-height 1080 -screen-fullscreen 0 " + WorldBenchmarkRecorder.ReportArgument + " \"" +
                                                  reportPath + "\" -logFile \"" + Path.Combine(OutputFolder, "player.log") + "\"")
            {
                UseShellExecute = false,
            };
            using (Process player = Process.Start(start))
            {
                if (player == null || !player.WaitForExit(15 * 60 * 1000))
                {
                    player?.Kill();
                    return "ERROR the player did not finish\n";
                }
            }

            return File.Exists(reportPath) ? File.ReadAllText(reportPath) : "ERROR no report\n";
        }

        private static void WriteReport(WorldAsset world, string fullRow, BakeStatistics again, double againWall, BakeStatistics incremental, double incrementalWall, double editMs, long archiveBytes,
            EditorResult editor, string player, string log)
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("# T-43 Reference world benchmark");
            sb.AppendLine();
            sb.AppendLine("Generated by `ReferenceWorldBenchmark` (" + DateTime.Now.ToString("yyyy-MM-dd HH:mm", ci) + "). Summary and pass/fail: `PERFORMANCE.md`.");
            sb.AppendLine();
            sb.AppendLine("## World (requirements 6.1)");
            sb.AppendLine();
            sb.AppendLine("| Content | Amount |");
            sb.AppendLine("|---|---|");
            sb.AppendLine("| Terrain | 4 × 4 km (32 × 32 tiles of 128 m), 1 m voxels, 64 m chunks, " + world.LodLevels + " LODs, distant terrain tiles of " + world.FarTileChunks + " chunks |");
            sb.AppendLine("| Relief | noise mountains up to 150 m, " + Cliffs + " cliffs (25 to 45 m, ledges), " + Overhangs + " rock overhangs |");
            sb.AppendLine("| Caves | " + CaveSystems + " cave systems with entrances (tunnel and branch), " + Caves + " closed caves |");
            sb.AppendLine(string.Format(ci, "| Foliage | grass {0}/m² within {1} m (draw 180 m), bushes {2}/m² (draw 300 m), trees {3}/m² (3 LODs, draw 1000 m) |",
                GrassDensity, GrassRadius, BushDensity, TreeDensity));
            sb.AppendLine(string.Format(ci, "| Objects | {0:N0} placed: rocks, trees, plants (nature pack) and {1} lamp elements |", ObjectCount, LampCount));
            sb.AppendLine("| Zones, markers | " + ZoneCount + " zones (36 regions, 4 cave boxes), 24 map markers |");
            sb.AppendLine("| Dynamics | 200 rigidbodies spawned and registered by the player recorder |");
            sb.AppendLine();
            sb.AppendLine("## Bake (BK-09) and editor (NF-P06)");
            sb.AppendLine();
            sb.AppendLine("| Measurement | Result |");
            sb.AppendLine("|---|---|");
            sb.AppendLine(fullRow);
            sb.AppendLine(string.Format(ci, "| Bake again, nothing changed | {0:F2} s from the start (baker {1:F2} s: hash {2:F2} s) |", againWall, again.TotalSeconds, again.HashSeconds));
            sb.AppendLine(string.Format(ci, "| Incremental bake after a single-chunk edit | {0:F2} s from the start, {1} chunk(s) (baker {2:F2} s: hash {3:F2} s, mesh {4:F2} s, archive {5:F2} s; edit {6:F1} ms) |",
                incrementalWall, incremental.DirtyChunks, incremental.TotalSeconds, incremental.HashSeconds, incremental.MeshSeconds, incremental.AssembleSeconds, editMs));
            sb.AppendLine(string.Format(ci, "| Baked data on disk | {0:F1} MB (all layers and LODs, LZ4 per chunk) |", archiveBytes / 1048576.0));
            sb.AppendLine(string.Format(ci, "| World Scene open: scene loaded / world data loaded / first terrain shown | {0:F2} s / {1:F2} s / {2:F2} s |",
                editor.SceneSeconds, editor.ContextSeconds, editor.FirstSeconds));
            sb.AppendLine(string.Format(ci, "| Whole field loaded in the background (nearest tiles first) | {0:F2} s after opening |", editor.LoadedSeconds));
            sb.AppendLine(string.Format(ci, "| Everything within the editor view distance meshed | {0:F2} s after opening |", editor.OpenSeconds));
            sb.AppendLine(string.Format(ci, "| Editor navigation (terrain and foliage views + 1080p render per step) | {0:F1} fps median, {1:F1} fps 1% low |", editor.FpsMedian, editor.FpsLow));
            sb.AppendLine();
            sb.AppendLine("## Player (NF-P01 to NF-P04, NF-P08)");
            sb.AppendLine();
            sb.AppendLine("Windows development player, 1920 × 1080 windowed, VSync off, default radii (terrain 1500 m, collision 150 m,");
            sb.AppendLine("foliage 600 m). Steady state: the camera turns once around 12 m above the centre in 20 s (nothing loads). Walk: the");
            sb.AppendLine("camera moves 400 m at 10 m/s and streams. World cost = world tick + instanced culling callbacks (main thread).");
            sb.AppendLine();
            sb.AppendLine("```");
            sb.Append(player);
            sb.AppendLine("```");
            sb.AppendLine();
            sb.AppendLine("Run log:");
            sb.AppendLine();
            sb.AppendLine("```");
            sb.Append(log);
            sb.AppendLine("```");
            File.WriteAllText(PackagePaths.BenchmarkFolder + "/T-43_ReferenceWorld.md", sb.ToString());
        }

        private static string Seconds(Stopwatch clock) => clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
    }
}
