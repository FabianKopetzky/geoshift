using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Benchmarks
{
    /// <summary>
    /// T-16 benchmark (BK-01, BK-04, BK-09, CH-02): bakes the synthetic 4 × 4 km world at 1 m voxels, switches the chunk
    /// size from 64 m to 128 m and back (source files must stay byte-identical, the archive must come back identical),
    /// edits a single brick and rebakes. Writes <c>Docs/Benchmarks/T-16_Bake.md</c>.
    /// </summary>
    public static class BakeBenchmark
    {
        private const float HalfExtent = 2000f;
        private const uint Seed = 20261207u;

        /// <summary>Runs the benchmark and writes the report.</summary>
#if !GEOSHIFT_PACKAGE
        [MenuItem("Window/Geoshift/Development/Run Bake Benchmark (T-16)")]
#endif
        public static void RunAndReport()
        {
            string root = Path.Combine(Path.GetTempPath(), "LPW_T16_Bench_" + Guid.NewGuid().ToString("N"));
            var lines = new List<string>();
            var ci = CultureInfo.InvariantCulture;
            var sw = Stopwatch.StartNew();
            var asset = ScriptableObject.CreateInstance<WorldAsset>();
            using (var scope = new NativeScope("BakeBenchmark"))
            {
                SyntheticTerrainSource source = SyntheticTerrainSource.Create(Seed, HalfExtent, 50, Allocator.Persistent);
                source.SolidGround = true;
                source.GroundY = -8f;
                var field = new TerrainField(scope, 1f, FieldConstants.BrickShift, 1 << 20, source.GroundBrickY(1f, FieldConstants.BrickSize),
                    SyntheticTerrainSource.RockMaterial);
                TileExtent extent = TileExtent.Create(16, Allocator.Persistent, 2048);
                try
                {
                    FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                    double generateSeconds = sw.Elapsed.TotalSeconds;
                    for (int z = -16; z < 16; z++)
                    {
                        for (int x = -16; x < 16; x++)
                        {
                            extent.Tiles.Add(new int2(x, z));
                        }
                    }

                    // Source files, as the editor stores them.
                    asset.TileSize = 128;
                    asset.GroundBrickY = field.GroundBrickY;
                    string data = Path.Combine(root, "Bench.worlddata");
                    using (var storage = new WorldStorage(asset, new WorldDataStore(data)))
                    {
                        storage.SaveAll(field);
                    }

                    Dictionary<string, uint> sources = HashFiles(data);
                    string cache = Path.Combine(root, "cache");
                    string archive = Path.Combine(cache, ArchivePaths.ArchiveFileName);

                    BakeStatistics full64 = Bake(field, extent, 64f, cache);
                    uint archive64 = Crc(archive);
                    BakeStatistics full128 = Bake(field, extent, 128f, cache);
                    BakeStatistics back64 = Bake(field, extent, 64f, cache);
                    bool sameArchive = Crc(archive) == archive64;
                    BakeStatistics none = Bake(field, extent, 64f, cache);
                    bool sameAgain = Crc(archive) == archive64;

                    // A single brick inside a chunk.
                    var voxel = new int3(100, 0, 100);
                    voxel.y = (int)math.floor(source.Height(new float2(voxel.x, voxel.z)));
                    field.SetVoxel(voxel, Voxel.FromDistance(-0.9f, 3));
                    field.CommitEdits();
                    BakeStatistics edit = Bake(field, extent, 64f, cache);

                    Dictionary<string, uint> after = HashFiles(data);
                    bool sourcesSame = after.Count == sources.Count;
                    foreach (KeyValuePair<string, uint> pair in sources)
                    {
                        sourcesSame &= after.TryGetValue(pair.Key, out uint crc) && crc == pair.Value;
                    }

                    lines.Add("# T-16 Benchmark: terrain bake");
                    lines.Add("");
                    lines.Add("Synthetic 4 × 4 km world (noise hills up to 150 m, 50 caves), 1 m voxels, 8³ bricks, implicit ground,");
                    lines.Add(string.Format(ci, "extent of 32 × 32 tiles of 128 m. {0:N0} bricks ({1:N0} dense), generated in {2:F1} s; {3:N0} source tile files.",
                        field.BrickCount, field.DenseBrickCount, generateSeconds, sources.Count));
                    lines.Add("Bakes run through `WorldBaker.RunToCompletion` (Burst jobs on all worker threads, LZ4, per-chunk cache, archive assembly).");
                    lines.Add("");
                    lines.Add("Gates: BK-09 full bake of the 4 × 4 km reference world under 10 minutes; incremental bake after a single-chunk");
                    lines.Add("edit under 5 s (the Play Mode part follows with T-17/T-22). T-16: chunk size 64 → 128 → 64 m leaves source files");
                    lines.Add("byte-identical; a single brick rebakes only its chunks; two bakes of the same data are byte-identical.");
                    lines.Add("");
                    lines.Add("| Bake | Chunks changed / total | Triangles baked | Time |");
                    lines.Add("|---|---:|---:|---:|");
                    lines.Add(Row("Full, 64 m chunks", full64));
                    lines.Add(Row("Chunk size 128 m", full128));
                    lines.Add(Row("Back to 64 m", back64));
                    lines.Add(Row("Again, nothing changed", none));
                    lines.Add(Row("One brick edited", edit));
                    lines.Add("");
                    lines.Add("| Check | Result |");
                    lines.Add("|---|---|");
                    lines.Add(string.Format(ci, "| Full bake (BK-09, < 600 s) | **{0:F1} s** (hash {1:F1} s, mesh {2:F1} s, archive {3:F1} s) |",
                        full64.TotalSeconds, full64.HashSeconds, full64.MeshSeconds, full64.AssembleSeconds));
                    lines.Add(string.Format(ci, "| Incremental bake, one brick (< 5 s) | **{0:F2} s**, {1} chunk(s) |", edit.TotalSeconds, edit.DirtyChunks));
                    lines.Add(string.Format(ci, "| Source files after 64 → 128 → 64 m and the edit | {0} |", sourcesSame ? "byte-identical" : "**CHANGED**"));
                    lines.Add(string.Format(ci, "| Archive after 64 → 128 → 64 m equals the first bake | {0} |", sameArchive ? "byte-identical" : "**DIFFERENT**"));
                    lines.Add(string.Format(ci, "| Two consecutive bakes | {0} |", sameAgain ? "byte-identical" : "**DIFFERENT**"));
                    lines.Add(string.Format(ci, "| Archive size (64 m) | {0:N1} MB for {1:N0} blobs ({2:N1} MB raw mesh data) |",
                        full64.ArchiveBytes / 1048576.0, full64.ArchiveEntries, full64.RawBytes / 1048576.0));
                    lines.Add("");
                    lines.Add(string.Format(ci, "Unity {0}, {1}, {2} worker threads, {3}.", Application.unityVersion, SystemInfo.processorType.Trim(),
                        Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount, DateTime.Now.ToString("yyyy-MM-dd", ci)));
                }
                finally
                {
                    extent.Dispose();
                    field.Dispose();
                    source.Dispose();
                    UnityEngine.Object.DestroyImmediate(asset);
                    if (Directory.Exists(root))
                    {
                        Directory.Delete(root, true);
                    }
                }
            }

            string folder = PackagePaths.BenchmarkFolder;
            Directory.CreateDirectory(folder);
            string path = folder + "/T-16_Bake.md";
            File.WriteAllText(path, string.Join("\n", lines) + "\n");
            UnityEngine.Debug.Log("[Geoshift] Bake benchmark written to " + path);
        }

        /// <summary>Entry point for <c>-executeMethod</c>.</summary>
        public static void RunFromCommandLine() => RunAndReport();

        private static BakeStatistics Bake(TerrainField field, TileExtent extent, float chunkSize, string cache)
        {
            var context = new BakeContext
            {
                Name = "Bench", Field = field, Extent = extent, Grid = new ChunkGrid(1f, FieldConstants.BrickShift, chunkSize), Jitter = 0.5f, Seed = Seed,
            };
            using (var baker = new WorldBaker(context, cache))
            {
                BakeStatistics stats = baker.RunToCompletion();
                UnityEngine.Debug.Log("[Geoshift] " + stats);
                return stats;
            }
        }

        private static string Row(string name, BakeStatistics s)
        {
            return string.Format(CultureInfo.InvariantCulture, "| {0} | {1:N0} / {2:N0} | {3:N0} | {4:F2} s |", name, s.DirtyChunks, s.TotalChunks, s.Triangles,
                s.TotalSeconds);
        }

        private static Dictionary<string, uint> HashFiles(string folder)
        {
            var crc = new Crc32();
            var result = new Dictionary<string, uint>();
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                result[file.Substring(folder.Length)] = crc.Compute(File.ReadAllBytes(file));
            }

            return result;
        }

        private static uint Crc(string path) => new Crc32().Compute(File.ReadAllBytes(path));
    }
}
