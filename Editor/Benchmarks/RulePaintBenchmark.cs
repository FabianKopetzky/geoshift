using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Materials;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Benchmarks
{
    /// <summary>
    /// T-40 benchmark (MP-13, MP-30): applies material rule sets to the whole synthetic 4 × 4 km world at 1 m voxels the
    /// way <c>RulePaintTask</c> does (batches stepped from the main thread, undo log recorded), then undoes it.
    /// Writes <c>Docs/Benchmarks/T-40_RulePaint.md</c>.
    /// </summary>
    public static class RulePaintBenchmark
    {
        private const float HalfExtent = 2000f;
        private const uint Seed = 20261207u;

        /// <summary>Runs the benchmark and writes the report.</summary>
#if !GEOSHIFT_PACKAGE
        [MenuItem("Window/Geoshift/Development/Run Rule Paint Benchmark (T-40)")]
#endif
        public static void RunAndReport()
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            var sw = Stopwatch.StartNew();
            using (var scope = new NativeScope("RulePaintBenchmark"))
            {
                SyntheticTerrainSource source = SyntheticTerrainSource.Create(Seed, HalfExtent, 50, Allocator.Persistent);
                source.SolidGround = true;
                source.GroundY = -8f;
                var field = new TerrainField(scope, 1f, FieldConstants.BrickShift, 1 << 20, source.GroundBrickY(1f, FieldConstants.BrickSize),
                    SyntheticTerrainSource.RockMaterial);
                var runner = new RulePaintRunner(scope);
                var set = ScriptableObject.CreateInstance<MaterialRuleSet>();
                try
                {
                    FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                    double generateSeconds = sw.Elapsed.TotalSeconds;
                    sb.AppendLine("# T-40 Benchmark: rule-based material painting");
                    sb.AppendLine();
                    sb.AppendLine("Synthetic 4 × 4 km world (noise hills up to 150 m, 50 caves), 1 m voxels, 8³ bricks, implicit ground.");
                    sb.AppendLine(string.Format(ci, "{0:N0} bricks ({1:N0} dense), generated in {2:F1} s. Rules run as `RulePaintTask` runs them: batches of " +
                        "{3:N0} surface bricks in parallel Burst jobs, written and logged for undo on the main thread.", field.BrickCount, field.DenseBrickCount,
                        generateSeconds, RulePaintRunner.BatchBricks));
                    sb.AppendLine();
                    sb.AppendLine("Gate (T-40): applying the rule set to the whole world finishes asynchronously in under 10 s; undo restores the previous materials.");
                    sb.AppendLine();
                    sb.AppendLine("| Rule set | Surface bricks | Voxels changed | Apply | Undo log | Undo | Undo exact |");
                    sb.AppendLine("|---|---:|---:|---:|---:|---:|:---:|");

                    set.ResetToMountainPreset(1, 3, 4, 6, 80f);
                    MaterialRuleData[] full = set.ToData();
                    MaterialRuleData[] slopeHeight = { full[0], full[1], full[2] };
                    Run(sb, ci, field, runner, "Grass, rock by slope, snow by height", slopeHeight, set.Settings);
                    Run(sb, ci, field, runner, "Same plus cave interiors by enclosure (16 rays, 40 m)", full, set.Settings);

                    sb.AppendLine();
                    sb.AppendLine("Enclosure rays are cast only for voxels that every other condition of an enclosure rule already accepts, and once per voxel.");
                    sb.AppendLine();
                    sb.AppendLine(string.Format(ci, "Unity {0}, {1}, {2}.", Application.unityVersion, SystemInfo.processorType.Trim(), DateTime.Now.ToString("yyyy-MM-dd", ci)));
                    string folder = PackagePaths.BenchmarkFolder;
                    Directory.CreateDirectory(folder);
                    string path = folder + "/T-40_RulePaint.md";
                    File.WriteAllText(path, sb.ToString().Replace("\r\n", "\n"));
                    UnityEngine.Debug.Log("[Geoshift] Rule paint benchmark written to " + path);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(set);
                    runner.Dispose();
                    field.Dispose();
                    source.Dispose();
                }
            }
        }

        private static void Run(StringBuilder sb, CultureInfo ci, TerrainField field, RulePaintRunner runner, string label, MaterialRuleData[] rules, RulePaintSettings settings)
        {
            ulong before = field.ComputeContentHash();
            using (var log = new MaterialDeltaLog())
            {
                var sw = Stopwatch.StartNew();
                FieldOpResult result;
                int total;
                using (RulePaintOperation op = runner.Begin(field, rules, RuleArea.World, settings, default, log))
                {
                    total = op.TotalBricks;
                    while (!op.Step())
                    {
                        System.Threading.Thread.Sleep(1); // the editor polls once per frame; here a tight loop stands in for it
                    }

                    result = op.Result;
                }

                double applySeconds = sw.Elapsed.TotalSeconds;
                sw.Restart();
                log.Restore(field);
                double undoSeconds = sw.Elapsed.TotalSeconds;
                bool exact = field.ComputeContentHash() == before;
                sb.AppendLine(string.Format(ci, "| {0} | {1:N0} | {2:N0} | **{3:F2} s** | {4:N0} MB | {5:F2} s | {6} |", label, total, result.VoxelsChanged, applySeconds,
                    log.Bytes / (1024.0 * 1024.0), undoSeconds, exact ? "yes" : "NO"));
            }
        }

        /// <summary>Entry point for <c>-executeMethod</c>.</summary>
        public static void RunFromCommandLine() => RunAndReport();
    }
}
