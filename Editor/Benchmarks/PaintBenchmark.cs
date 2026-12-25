using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace LowPolyWorldbuilder.Editor.Benchmarks
{
    /// <summary>
    /// T-14 benchmark (MP-30): 100 m paint dabs and a fill of the whole synthetic 4 × 4 km world at 1 m voxels, through
    /// <see cref="PaintRunner"/> as the tools use it. Writes <c>Docs/Benchmarks/T-14_Paint.md</c>.
    /// </summary>
    public static class PaintBenchmark
    {
        private const float HalfExtent = 2000f;
        private const uint Seed = 20261207u;

        /// <summary>Runs the benchmark and writes the report.</summary>
#if !GEOSHIFT_PACKAGE
        [MenuItem("Window/Geoshift/Development/Run Paint Benchmark (T-14)")]
#endif
        public static void RunAndReport()
        {
            var sw = Stopwatch.StartNew();
            using (var scope = new NativeScope("PaintBenchmark"))
            {
                SyntheticTerrainSource source = SyntheticTerrainSource.Create(Seed, HalfExtent, 50, Allocator.Persistent);
                source.SolidGround = true;
                source.GroundY = -8f;
                var field = new TerrainField(scope, 1f, FieldConstants.BrickShift, 1 << 20, source.GroundBrickY(1f, FieldConstants.BrickSize),
                    SyntheticTerrainSource.RockMaterial);
                var runner = new PaintRunner(scope);
                try
                {
                    FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                    double generateSeconds = sw.Elapsed.TotalSeconds;

                    // 100 m dabs at random places, camera above and behind.
                    var rng = new Rng(Seed, 14);
                    var dabs = new List<double>();
                    int bricksPerDab = 0;
                    for (int i = 0; i < 41; i++)
                    {
                        float2 xz = rng.NextFloat2() * (HalfExtent * 1.6f) - HalfExtent * 0.8f;
                        var position = new float3(xz.x, source.Height(xz), xz.y);
                        var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = position, Rotation = quaternion.identity, Extents = 100f };
                        shape.SetConstantFalloff(1f);
                        PaintOp op = PaintOp.Create(shape, PaintMode.Paint, (byte)(4 + i % 2), 0.5f, 1f);
                        op.SetView(position + new float3(0f, 150f, -150f), math.normalize(new float3(0f, -1f, 1f)), false);
                        var dabSw = Stopwatch.StartNew();
                        FieldOpResult r = runner.Apply(field, op);
                        if (i > 0)
                        {
                            dabs.Add(dabSw.Elapsed.TotalMilliseconds);
                            bricksPerDab += r.BricksWritten;
                        }
                    }

                    dabs.Sort();

                    // Whole-world fill: any angle, any material.
                    var shapeFill = new BrushShape { Kind = BrushShapeKind.Sphere, Extents = 1f };
                    PaintOp paint = PaintOp.Create(shapeFill, PaintMode.Paint, 5, 1f, 1f);
                    var fillSw = Stopwatch.StartNew();
                    double walkMs;
                    int accepted;
                    int visited;
                    FieldOpResult written;
                    using (FillOperation fill = runner.BeginFill(field, new float3(0f, source.Height(0f), 0f),
                               new FillSettings { MaxAngle = 180f, Band = PaintOp.DefaultBand }, paint))
                    {
                        fill.Complete();
                        walkMs = fill.WalkMilliseconds;
                        accepted = fill.AcceptedVoxels;
                        visited = fill.VisitedVoxels;
                        written = fill.Write();
                    }

                    double fillSeconds = fillSw.Elapsed.TotalSeconds;
                    string path = WriteReport(field, generateSeconds, dabs, bricksPerDab / Math.Max(1, dabs.Count), walkMs, written, accepted, visited, fillSeconds);
                    UnityEngine.Debug.Log("[Geoshift] Paint benchmark written to " + path);
                }
                finally
                {
                    runner.Dispose();
                    field.Dispose();
                    source.Dispose();
                }
            }
        }

        /// <summary>Entry point for <c>-executeMethod</c>.</summary>
        public static void RunFromCommandLine() => RunAndReport();

        private static string WriteReport(TerrainField field, double generateSeconds, List<double> dabs, int bricksPerDab, double walkMs, FieldOpResult written,
            int accepted, int visited, double fillSeconds)
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("# T-14 Benchmark: material painting");
            sb.AppendLine();
            sb.AppendLine("Synthetic 4 × 4 km world (noise hills up to 150 m, 50 caves), 1 m voxels, 8³ bricks, implicit ground.");
            sb.AppendLine(string.Format(ci, "{0:N0} bricks ({1:N0} dense), generated in {2:F1} s. Paint goes through `PaintRunner` (surface bricks only, " +
                "parallel Burst jobs), as the tools use it.", field.BrickCount, field.DenseBrickCount, generateSeconds));
            sb.AppendLine();
            sb.AppendLine("Gates (MP-30): 100 m brush strokes stay smooth; a fill of the whole world finishes asynchronously in under 10 s.");
            sb.AppendLine();
            sb.AppendLine("| Measurement | Value |");
            sb.AppendLine("|---|---:|");
            sb.AppendLine(string.Format(ci, "| 100 m dab (camera-facing, 40 dabs): median | {0:F1} ms |", dabs[dabs.Count / 2]));
            sb.AppendLine(string.Format(ci, "| 100 m dab: worst | {0:F1} ms |", dabs[dabs.Count - 1]));
            sb.AppendLine(string.Format(ci, "| 100 m dab: bricks written (mean) | {0:N0} |", bricksPerDab));
            sb.AppendLine(string.Format(ci, "| Whole-world fill: voxels reached / examined | {0:N0} / {1:N0} |", accepted, visited));
            sb.AppendLine(string.Format(ci, "| Whole-world fill: walk (worker thread) | {0:F2} s |", walkMs / 1000.0));
            sb.AppendLine(string.Format(ci, "| Whole-world fill: paint and write ({1:N0} bricks) | {0:F2} s |", written.Milliseconds / 1000.0, written.BricksWritten));
            sb.AppendLine(string.Format(ci, "| Whole-world fill: total | **{0:F2} s** |", fillSeconds));
            sb.AppendLine();
            sb.AppendLine(string.Format(ci, "Unity {0}, {1}, {2}.", UnityEngine.Application.unityVersion,
                UnityEngine.SystemInfo.processorType.Trim(), DateTime.Now.ToString("yyyy-MM-dd", ci)));
            string folder = PackagePaths.BenchmarkFolder;
            Directory.CreateDirectory(folder);
            string path = folder + "/T-14_Paint.md";
            File.WriteAllText(path, sb.ToString().Replace("\r\n", "\n"));
            return path;
        }
    }
}
