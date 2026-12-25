using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace LowPolyWorldbuilder.Editor.Benchmarks
{
    /// <summary>
    /// T-08 benchmark: field raycast cost on the synthetic 4 × 4 km world at 1 m voxels (8³ bricks, implicit ground,
    /// the configuration chosen in T-02). Each ray goes through <see cref="FieldRaycaster"/>, the path the editor tools
    /// use, and is timed on its own. Writes <c>Docs/Benchmarks/T-08_Raycast.md</c>.
    /// </summary>
    public static class RaycastBenchmark
    {
        /// <summary>Statistics of one ray category.</summary>
        public struct Category
        {
            /// <summary>Category name.</summary>
            public string Name;
            /// <summary>Rays cast.</summary>
            public int Rays;
            /// <summary>Rays that hit.</summary>
            public int Hits;
            /// <summary>Mean cost in milliseconds.</summary>
            public double MeanMs;
            /// <summary>Median cost in milliseconds.</summary>
            public double MedianMs;
            /// <summary>99th percentile cost in milliseconds.</summary>
            public double P99Ms;
            /// <summary>Slowest ray in milliseconds.</summary>
            public double MaxMs;
            /// <summary>Mean march iterations.</summary>
            public double MeanIterations;
        }

        private const float HalfExtent = 2000f;
        private const uint Seed = 20261207u;
        private const float MaxDistance = 6000f;

        /// <summary>Runs the benchmark and writes the report.</summary>
#if !GEOSHIFT_PACKAGE
        [MenuItem("Window/Geoshift/Development/Run Raycast Benchmark (T-08)")]
#endif
        public static void RunAndReport()
        {
            var sw = Stopwatch.StartNew();
            using (var scope = new NativeScope("RaycastBenchmark"))
            {
                SyntheticTerrainSource source = SyntheticTerrainSource.Create(Seed, HalfExtent, 50, Allocator.Persistent);
                source.SolidGround = true;
                source.GroundY = -8f;
                var field = new TerrainField(scope, 1f, FieldConstants.BrickShift, 1 << 20, source.GroundBrickY(1f, FieldConstants.BrickSize),
                    SyntheticTerrainSource.RockMaterial);
                var raycaster = new FieldRaycaster(scope);
                try
                {
                    FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                    double generateSeconds = sw.Elapsed.TotalSeconds;
                    raycaster.Raycast(field, new float3(0f, 300f, 0f), new float3(0f, -1f, 0f), MaxDistance, out _); // compile

                    var rng = new Rng(Seed, 8);
                    var categories = new List<Category>
                    {
                        Measure("Camera view, 5° to 60° down", 5000, field, raycaster, () => CameraRay(ref rng, source, -60f, -5f)),
                        Measure("Near the horizon, 0.5° to 5° down", 2000, field, raycaster, () => CameraRay(ref rng, source, -5f, -0.5f)),
                        Measure("Sky, 5° to 60° up (misses)", 2000, field, raycaster, () => CameraRay(ref rng, source, 5f, 60f)),
                        Measure("From inside caves, any direction", 2000, field, raycaster, () => CaveRay(ref rng, source)),
                    };

                    string path = WriteReport(categories, field, generateSeconds);
                    UnityEngine.Debug.Log("[Geoshift] Raycast benchmark written to " + path);
                }
                finally
                {
                    raycaster.Dispose();
                    field.Dispose();
                    source.Dispose();
                }
            }
        }

        /// <summary>Entry point for <c>-executeMethod</c>.</summary>
        public static void RunFromCommandLine() => RunAndReport();

        private static (float3 origin, float3 direction) CameraRay(ref Rng rng, in SyntheticTerrainSource source, float minPitch, float maxPitch)
        {
            float2 xz = rng.NextFloat2() * (HalfExtent * 1.8f) - HalfExtent * 0.9f;
            var origin = new float3(xz.x, source.Height(xz) + rng.NextFloat(2f, 150f), xz.y);
            float pitch = math.radians(rng.NextFloat(minPitch, maxPitch));
            float yaw = rng.NextFloat(0f, 2f * math.PI);
            return (origin, new float3(math.cos(pitch) * math.sin(yaw), math.sin(pitch), math.cos(pitch) * math.cos(yaw)));
        }

        private static (float3 origin, float3 direction) CaveRay(ref Rng rng, in SyntheticTerrainSource source)
        {
            float4 cave = source.Caves[rng.NextInt(0, source.Caves.Length)];
            return (cave.xyz + rng.NextInsideUnitSphere() * (cave.w * 0.5f), rng.NextDirection());
        }

        private static Category Measure(string name, int rays, TerrainField field, FieldRaycaster raycaster, Func<(float3, float3)> next)
        {
            var times = new double[rays];
            int hits = 0;
            long iterations = 0;
            double tickMs = 1000.0 / Stopwatch.Frequency;
            for (int i = 0; i < rays; i++)
            {
                (float3 origin, float3 direction) = next();
                long start = Stopwatch.GetTimestamp();
                bool hit = raycaster.Raycast(field, origin, direction, MaxDistance, out FieldHit result);
                times[i] = (Stopwatch.GetTimestamp() - start) * tickMs;
                hits += hit ? 1 : 0;
                iterations += result.Iterations;
            }

            double sum = 0.0;
            foreach (double t in times)
            {
                sum += t;
            }

            Array.Sort(times);
            return new Category
            {
                Name = name,
                Rays = rays,
                Hits = hits,
                MeanMs = sum / rays,
                MedianMs = times[rays / 2],
                P99Ms = times[(int)(rays * 0.99)],
                MaxMs = times[rays - 1],
                MeanIterations = (double)iterations / rays,
            };
        }

        private static string WriteReport(List<Category> categories, TerrainField field, double generateSeconds)
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("# T-08 Benchmark: field raycast");
            sb.AppendLine();
            sb.AppendLine("Synthetic 4 × 4 km world (noise hills up to 150 m, 50 caves), 1 m voxels, 8³ bricks, implicit ground.");
            sb.AppendLine(string.Format(ci, "{0:N0} bricks ({1:N0} dense), generated in {2:F1} s. Each ray is cast through `FieldRaycaster` " +
                "(a Burst job run on the main thread) and timed on its own; maximum distance {3:F0} m.",
                field.BrickCount, field.DenseBrickCount, generateSeconds, MaxDistance));
            sb.AppendLine();
            sb.AppendLine("Gate: under 0.2 ms per raycast.");
            sb.AppendLine();
            sb.AppendLine("| Rays | Count | Hits | Mean ms | Median ms | p99 ms | Max ms | Mean iterations |");
            sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|");
            foreach (Category c in categories)
            {
                sb.AppendLine(string.Format(ci, "| {0} | {1:N0} | {2:N0} | {3:F4} | {4:F4} | {5:F4} | {6:F4} | {7:F1} |",
                    c.Name, c.Rays, c.Hits, c.MeanMs, c.MedianMs, c.P99Ms, c.MaxMs, c.MeanIterations));
            }

            sb.AppendLine();
            sb.AppendLine(string.Format(ci, "Unity {0}, {1}, {2}.", UnityEngine.Application.unityVersion,
                UnityEngine.SystemInfo.processorType.Trim(), DateTime.Now.ToString("yyyy-MM-dd", ci)));
            string folder = PackagePaths.BenchmarkFolder;
            Directory.CreateDirectory(folder);
            string path = folder + "/T-08_Raycast.md";
            File.WriteAllText(path, sb.ToString().Replace("\r\n", "\n"));
            return path;
        }
    }
}
