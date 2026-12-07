using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Benchmarks
{
    /// <summary>
    /// T-02 benchmark: builds the synthetic 4 × 4 km world (flat ground, noise hills, 50 spherical caves) with several
    /// brick sizes and compares memory and access cost. Writes <c>Docs/Benchmarks/T-02_BrickSize.md</c> (2 m voxels)
    /// or <c>Docs/Benchmarks/T-02_BrickSize_1m.md</c> (1 m voxels).
    /// </summary>
    public static class FieldBenchmark
    {
        /// <summary>Result for one brick size.</summary>
        public struct Result
        {
            /// <summary>Brick edge length in voxels.</summary>
            public int BrickSize;
            /// <summary>True if the world used the implicit solid ground (DECISIONS.md T02-4).</summary>
            public bool SolidGround;
            /// <summary>Per-voxel distance blocks.</summary>
            public int DistanceBlocks;
            /// <summary>Palette-encoded material blocks.</summary>
            public int PaletteBlocks;
            /// <summary>Raw material blocks.</summary>
            public int RawBlocks;
            /// <summary>Generation statistics.</summary>
            public FieldGenerationStats Generation;
            /// <summary>Stored bricks.</summary>
            public int Bricks;
            /// <summary>Dense bricks.</summary>
            public int DenseBricks;
            /// <summary>Uniform bricks.</summary>
            public int UniformBricks;
            /// <summary>Estimated field memory in bytes.</summary>
            public long MemoryBytes;
            /// <summary>Dense voxel data in bytes.</summary>
            public long DenseBytes;
            /// <summary>Random point reads near the surface, nanoseconds per read.</summary>
            public double RandomReadNs;
            /// <summary>Coherent trilinear samples along short rays, nanoseconds per sample.</summary>
            public double TrilinearNs;
            /// <summary>Content hash time in milliseconds.</summary>
            public double HashMs;
        }

        private const float HalfExtent = 2000f;
        private const int CaveCount = 50;
        private const uint Seed = 20261207u;

        /// <summary>Runs the benchmark and writes the report. Menu entry for interactive use.</summary>
        [MenuItem("Window/Low Poly Worldbuilder/Development/Run Field Benchmark (T-02)")]
        public static void RunAndReport()
        {
            WarmUp();
            var results = new[] { Run(3, 2f, false), Run(4, 2f, false), Run(5, 2f, false) };
            string path = WriteReport(results, 2f, "T-02_BrickSize.md");
            UnityEngine.Debug.Log("[LPW] Field benchmark written to " + path);
        }

        /// <summary>
        /// Runs the benchmark at the 1 m target resolution (DECISIONS.md P-3) with 8³ and 16³ bricks
        /// (32³ already fails the budget at 2 m) and writes <c>Docs/Benchmarks/T-02_BrickSize_1m.md</c>.
        /// </summary>
        [MenuItem("Window/Low Poly Worldbuilder/Development/Run Field Benchmark at 1 m (T-02)")]
        public static void RunAndReportOneMetre()
        {
            WarmUp();
            var results = new[] { Run(3, 1f, false), Run(3, 1f, true), Run(4, 1f, true) };
            string path = WriteReport(results, 1f, "T-02_BrickSize_1m.md");
            UnityEngine.Debug.Log("[LPW] Field benchmark written to " + path);
        }

        /// <summary>
        /// Generates a small world once per brick size so Burst has compiled every job (the editor compiles
        /// asynchronously and runs managed code until then) before anything is timed.
        /// </summary>
        private static void WarmUp()
        {
            for (int shift = 3; shift <= 5; shift++)
            {
                using (var scope = new NativeScope("BenchmarkWarmUp"))
                {
                    SyntheticTerrainSource source = SyntheticTerrainSource.Create(Seed, 64f, 2, Allocator.Persistent);
                    var field = new TerrainField(scope, 1f, shift);
                    try
                    {
                        FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                        field.ComputeContentHash();
                    }
                    finally
                    {
                        field.Dispose();
                        source.Dispose();
                    }
                }
            }
        }

        /// <summary>Entry point for <c>-executeMethod</c>.</summary>
        public static void RunFromCommandLine() => RunAndReport();

        /// <summary>Entry point for <c>-executeMethod</c> (1 m voxels).</summary>
        public static void RunOneMetreFromCommandLine() => RunAndReportOneMetre();

        /// <summary>Builds the synthetic world with the given brick shift and voxel size and measures it.</summary>
        public static Result Run(int brickShift, float voxelSize, bool solidGround)
        {
            var scope = new NativeScope("Benchmark");
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(Seed, HalfExtent, CaveCount, Allocator.Persistent);
            source.SolidGround = solidGround;
            source.GroundY = -8f;
            int ground = solidGround ? source.GroundBrickY(voxelSize, 1 << brickShift) : FieldConstants.NoGround;
            var field = new TerrainField(scope, voxelSize, brickShift, 1 << 16, ground, SyntheticTerrainSource.RockMaterial);
            try
            {
                var result = new Result { BrickSize = 1 << brickShift, SolidGround = solidGround };
                result.Generation = FieldGenerator.Generate(field, source, source.BrickBounds(voxelSize, field.BrickSize));
                result.Bricks = field.BrickCount;
                result.DenseBricks = field.DenseBrickCount;
                result.UniformBricks = field.UniformBrickCount;
                result.MemoryBytes = field.EstimateMemoryBytes();
                result.DenseBytes = field.DenseDataBytes;
                result.DistanceBlocks = field.DistanceBlockCount;
                result.PaletteBlocks = field.PaletteBlockCount;
                result.RawBlocks = field.RawBlockCount;

                const int reads = 2_000_000;
                const int rays = 20_000;
                const int steps = 64;
                var points = new NativeArray<int3>(reads, Allocator.TempJob);
                var origins = new NativeArray<float3>(rays, Allocator.TempJob);
                var directions = new NativeArray<float3>(rays, Allocator.TempJob);
                var sink = new NativeArray<float>(1, Allocator.TempJob);
                try
                {
                    var rng = new Rng(Seed, 3);
                    for (int i = 0; i < reads; i++)
                    {
                        float2 xz = rng.NextFloat2() * (HalfExtent * 1.9f) - HalfExtent * 0.95f;
                        float y = source.Height(xz) + rng.NextFloat(-6f, 6f);
                        points[i] = (int3)math.floor(new float3(xz.x, y, xz.y) / voxelSize);
                    }

                    for (int i = 0; i < rays; i++)
                    {
                        float2 xz = rng.NextFloat2() * (HalfExtent * 1.9f) - HalfExtent * 0.95f;
                        origins[i] = new float3(xz.x, source.Height(xz) + 4f, xz.y) / voxelSize;
                        directions[i] = rng.NextDirection() * 0.5f;
                    }

                    var snapshot = field.Snapshot;
                    new RandomReadJob { Snapshot = snapshot, Points = points, Sink = sink }.Run(); // warm up Burst
                    var sw = Stopwatch.StartNew();
                    new RandomReadJob { Snapshot = snapshot, Points = points, Sink = sink }.Run();
                    result.RandomReadNs = sw.Elapsed.TotalMilliseconds * 1e6 / reads;

                    new TrilinearJob { Snapshot = snapshot, Origins = origins, Directions = directions, Steps = steps, Sink = sink }.Run();
                    sw.Restart();
                    new TrilinearJob { Snapshot = snapshot, Origins = origins, Directions = directions, Steps = steps, Sink = sink }.Run();
                    result.TrilinearNs = sw.Elapsed.TotalMilliseconds * 1e6 / ((double)rays * steps);

                    sw.Restart();
                    field.ComputeContentHash();
                    result.HashMs = sw.Elapsed.TotalMilliseconds;
                }
                finally
                {
                    points.Dispose();
                    origins.Dispose();
                    directions.Dispose();
                    sink.Dispose();
                }

                return result;
            }
            finally
            {
                source.Dispose();
                field.Dispose();
                scope.AssertNoLeaks();
                scope.Dispose();
            }
        }

        private static string WriteReport(Result[] results, float voxelSize, string fileName)
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("# T-02 Benchmark: brick size");
            sb.AppendLine();
            sb.AppendLine("Synthetic world: 4 × 4 km, " + voxelSize.ToString(ci) + " m voxels, flat west half, noise hills up to 150 m in the east half, " +
                          "solid slab down to -64 m, 50 spherical caves (radius 8 to 24 m). Narrow band ±" +
                          FieldConstants.MaxDistance.ToString(ci) + " voxels, 6-byte voxels.");
            sb.AppendLine();
            sb.AppendLine($"Machine: {SystemInfo.processorType}, {SystemInfo.processorCount} threads, " +
                          $"{SystemInfo.systemMemorySize / 1024} GB RAM. Unity {Application.unityVersion}. " +
                          $"Generated {DateTime.Now:yyyy-MM-dd} by `FieldBenchmark` (menu *Window > Low Poly Worldbuilder > Development*).");
            sb.AppendLine();
            sb.AppendLine("| Brick | Ground | Stored bricks | Dense | Uniform | Distance / palette / raw blocks | Dense data | Total memory | Generation | Random read | Trilinear sample | Content hash |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
            foreach (Result r in results)
            {
                sb.AppendLine(string.Format(ci,
                    "| {0}³ | {1} | {2:N0} | {3:N0} | {4:N0} | {5:N0} / {6:N0} / {7:N0} | {8:N0} MB | **{9:N0} MB** | {10:N1} s | {11:N1} ns | {12:N1} ns | {13:N0} ms |",
                    r.BrickSize, r.SolidGround ? "implicit" : "slab", r.Bricks, r.DenseBricks, r.UniformBricks,
                    r.DistanceBlocks, r.PaletteBlocks, r.RawBlocks, r.DenseBytes / 1048576.0, r.MemoryBytes / 1048576.0,
                    r.Generation.Milliseconds / 1000.0, r.RandomReadNs, r.TrilinearNs, r.HashMs));
            }

            sb.AppendLine();
            sb.AppendLine("- *Random read*: single-threaded Burst job, 2 M point reads at random positions within ±6 m of the surface (hash lookup per read).");
            sb.AppendLine("- *Trilinear sample*: single-threaded Burst job, 20 k short random rays near the surface, 64 samples each, with the sampler's brick cache.");
            sb.AppendLine("- *Ground*: `slab` stores the solid down to -64 m as uniform bricks; `implicit` leaves everything below -8 m to the " +
                          "field's implicit solid ground (DECISIONS.md T02-4) and has no walls at the world's sides.");
            sb.AppendLine("- *Storage*: distances 2 bytes per voxel, materials uniform, 16-entry palette with 4-bit indices, or raw 4 bytes (DECISIONS.md T02-3).");
            sb.AppendLine("- *Total memory*: data blocks plus brick table capacity. TR-02 budget: under 1 GB (1024 MB).");

            string folder = Path.Combine(PackagePaths.ToolRootFullPath, "Docs", "Benchmarks");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, fileName);
            File.WriteAllText(path, sb.ToString().Replace("\r\n", "\n"));
            return path;
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct RandomReadJob : IJob
        {
            public FieldSnapshot Snapshot;
            [ReadOnly] public NativeArray<int3> Points;
            public NativeArray<float> Sink;

            public void Execute()
            {
                float sum = 0f;
                for (int i = 0; i < Points.Length; i++)
                {
                    sum += Snapshot.GetVoxel(Points[i]).DistanceVoxels;
                }

                Sink[0] = sum;
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct TrilinearJob : IJob
        {
            public FieldSnapshot Snapshot;
            [ReadOnly] public NativeArray<float3> Origins;
            [ReadOnly] public NativeArray<float3> Directions;
            public int Steps;
            public NativeArray<float> Sink;

            public void Execute()
            {
                var sampler = new FieldSampler(Snapshot);
                float sum = 0f;
                for (int r = 0; r < Origins.Length; r++)
                {
                    float3 p = Origins[r];
                    float3 d = Directions[r];
                    for (int s = 0; s < Steps; s++)
                    {
                        sum += sampler.Sample(p);
                        p += d;
                    }
                }

                Sink[0] = sum;
            }
        }
    }
}
