using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>Statistics of one baked blob (layer and chunk) as the bake manifest keeps them (T-41).</summary>
    [Serializable]
    public struct ChunkCostRecord
    {
        /// <summary>Archive layer (<see cref="BakeLayers"/>).</summary>
        public int Layer;

        /// <summary>Chunk coordinates.</summary>
        public int X, Z;

        /// <summary>Uncompressed and compressed blob size in bytes.</summary>
        public int RawBytes, CompressedBytes;

        /// <summary>Terrain sections, triangles and foliage or object instances.</summary>
        public int Sections, Triangles, Instances;
    }

    /// <summary>What the chunk cost heatmap and the report rank chunks by (T-41, BK-07).</summary>
    public enum ChunkMetric
    {
        /// <summary>Full-detail terrain triangles.</summary>
        Triangles,

        /// <summary>Foliage and object instances.</summary>
        Instances,

        /// <summary>Estimated draw calls (terrain sections plus instance batches).</summary>
        DrawCalls,

        /// <summary>Memory of the chunk's baked data in bytes (all layers, uncompressed).</summary>
        Memory,

        /// <summary>Combined estimated cost (see <see cref="ChunkCost.Cost"/>).</summary>
        Cost,
    }

    /// <summary>Aggregated cost of one chunk over all its layers (T-41).</summary>
    [Serializable]
    public struct ChunkCost
    {
        /// <summary>Instances per estimated instanced draw call.</summary>
        public const int InstancesPerBatch = 1023;

        /// <summary>Chunk coordinates.</summary>
        public int X, Z;

        /// <summary>Terrain triangles at full detail (LOD 0).</summary>
        public long Triangles;

        /// <summary>Foliage instances.</summary>
        public long FoliageInstances;

        /// <summary>Placed object instances.</summary>
        public long ObjectInstances;

        /// <summary>Estimated draw calls: terrain sections plus one instanced batch per <see cref="InstancesPerBatch"/> instances per layer.</summary>
        public long DrawCalls;

        /// <summary>Uncompressed baked bytes of every layer (the memory the chunk needs when loaded).</summary>
        public long MemoryBytes;

        /// <summary>
        /// Combined estimate in "milliseconds-like" units: triangles / 1 M + instances / 100 k + draw calls / 1000
        /// (roughly the GPU and CPU cost of a mid-range target; only the ranking matters).
        /// </summary>
        public float Cost;

        /// <summary>All instances.</summary>
        public long Instances => FoliageInstances + ObjectInstances;

        /// <summary>The value of a metric.</summary>
        public double Value(ChunkMetric metric)
        {
            switch (metric)
            {
                case ChunkMetric.Triangles:
                    return Triangles;
                case ChunkMetric.Instances:
                    return Instances;
                case ChunkMetric.DrawCalls:
                    return DrawCalls;
                case ChunkMetric.Memory:
                    return MemoryBytes;
                default:
                    return Cost;
            }
        }
    }

    /// <summary>
    /// Bake report (T-41, UX-09, BK-07): chunk counts, triangle and instance counts, memory estimates, warnings and the ten
    /// most expensive chunks, built from the bake manifest after every bake and saved as <c>BakeReport.json</c> next to the
    /// archive. The Bake window shows it; the chunk cost heatmap and the validator's budget check read it.
    /// </summary>
    [Serializable]
    public sealed class BakeReport
    {
        /// <summary>File name in the bake cache folder.</summary>
        public const string FileName = "BakeReport.json";

        /// <summary>Default triangle budget per chunk (full-detail terrain).</summary>
        public const int DefaultTriangleBudget = 60000;

        /// <summary>Default instance budget per chunk (foliage and objects).</summary>
        public const int DefaultInstanceBudget = 25000;

        /// <summary>World name.</summary>
        public string World = "";

        /// <summary>When the report was made (ISO 8601).</summary>
        public string Created = "";

        /// <summary>Chunk edge length in metres.</summary>
        public float ChunkSize;

        /// <summary>Chunks with any baked data.</summary>
        public int ChunkCount;

        /// <summary>Baked blobs (all layers).</summary>
        public int BlobCount;

        /// <summary>Totals over all chunks.</summary>
        public long Triangles, FoliageInstances, ObjectInstances, DrawCalls, MemoryBytes, ArchiveBytes;

        /// <summary>Budgets the warnings were checked against.</summary>
        public int TriangleBudget = DefaultTriangleBudget, InstanceBudget = DefaultInstanceBudget;

        /// <summary>Bake time in seconds.</summary>
        public double BakeSeconds;

        /// <summary>Warnings (budgets exceeded and other notes).</summary>
        public List<string> Warnings = new List<string>();

        /// <summary>The ten most expensive chunks by <see cref="ChunkCost.Cost"/>, most expensive first.</summary>
        public List<ChunkCost> TopChunks = new List<ChunkCost>();

        /// <summary>Every chunk with baked data, ordered by z then x.</summary>
        public List<ChunkCost> Chunks = new List<ChunkCost>();

        /// <summary>Path of the report in a cache folder.</summary>
        public static string PathIn(string cacheFolder) => Path.Combine(cacheFolder, FileName);

        /// <summary>Path of the report of a world's editor bake.</summary>
        public static string PathOf(WorldAsset world) => PathIn(ArchivePaths.EditorCacheFolder(world.Guid));

        /// <summary>Builds the report from manifest statistics.</summary>
        public static BakeReport Build(IReadOnlyList<ChunkCostRecord> records, BakeStatistics statistics, ChunkGrid grid,
            int triangleBudget = DefaultTriangleBudget, int instanceBudget = DefaultInstanceBudget)
        {
            var report = new BakeReport
            {
                World = statistics?.World ?? "",
                Created = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
                ChunkSize = grid.ChunkWorldSize,
                ArchiveBytes = statistics?.ArchiveBytes ?? 0,
                BakeSeconds = statistics?.TotalSeconds ?? 0,
                TriangleBudget = triangleBudget,
                InstanceBudget = instanceBudget,
            };

            var chunks = new Dictionary<(int, int), ChunkCost>();
            foreach (ChunkCostRecord r in records)
            {
                if (r.Layer >= BakeLayers.FarTerrainBase)
                {
                    continue; // far proxies are not per chunk
                }

                report.BlobCount += r.RawBytes > 0 ? 1 : 0;
                chunks.TryGetValue((r.X, r.Z), out ChunkCost c);
                c.X = r.X;
                c.Z = r.Z;
                c.MemoryBytes += r.RawBytes;
                if (r.Layer == BakeLayers.TerrainLod(0))
                {
                    c.Triangles += r.Triangles;
                    c.DrawCalls += r.Sections;
                }
                else if (r.Layer == BakeLayers.Foliage)
                {
                    c.FoliageInstances += r.Instances;
                    c.DrawCalls += (r.Instances + ChunkCost.InstancesPerBatch - 1) / ChunkCost.InstancesPerBatch;
                }
                else if (r.Layer == BakeLayers.Objects)
                {
                    c.ObjectInstances += r.Instances;
                    c.DrawCalls += (r.Instances + ChunkCost.InstancesPerBatch - 1) / ChunkCost.InstancesPerBatch;
                }

                chunks[(r.X, r.Z)] = c;
            }

            foreach (ChunkCost value in chunks.Values)
            {
                ChunkCost c = value;
                if (c.MemoryBytes == 0)
                {
                    continue;
                }

                c.Cost = (float)(c.Triangles / 1e6 + c.Instances / 1e5 + c.DrawCalls / 1e3);
                report.Chunks.Add(c);
                report.Triangles += c.Triangles;
                report.FoliageInstances += c.FoliageInstances;
                report.ObjectInstances += c.ObjectInstances;
                report.DrawCalls += c.DrawCalls;
                report.MemoryBytes += c.MemoryBytes;
                float size = grid.ChunkWorldSize;
                if (c.Triangles > triangleBudget)
                {
                    report.Warnings.Add(string.Format(CultureInfo.InvariantCulture, "Chunk ({0}, {1}) at {2:0} m, {3:0} m: {4:N0} triangles, budget {5:N0}.",
                        c.X, c.Z, (c.X + 0.5f) * size, (c.Z + 0.5f) * size, c.Triangles, triangleBudget));
                }

                if (c.Instances > instanceBudget)
                {
                    report.Warnings.Add(string.Format(CultureInfo.InvariantCulture, "Chunk ({0}, {1}) at {2:0} m, {3:0} m: {4:N0} instances, budget {5:N0}.",
                        c.X, c.Z, (c.X + 0.5f) * size, (c.Z + 0.5f) * size, c.Instances, instanceBudget));
                }
            }

            report.Chunks.Sort((a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X));
            report.ChunkCount = report.Chunks.Count;
            var ranked = new List<ChunkCost>(report.Chunks);
            ranked.Sort((a, b) => b.Cost.CompareTo(a.Cost));
            report.TopChunks.AddRange(ranked.GetRange(0, Math.Min(10, ranked.Count)));
            return report;
        }

        /// <summary>Saves the report as JSON.</summary>
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
            File.WriteAllText(path, JsonUtility.ToJson(this, true));
        }

        /// <summary>Loads a report, or null if there is none (or it cannot be read).</summary>
        public static BakeReport Load(string path)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                return JsonUtility.FromJson<BakeReport>(File.ReadAllText(path));
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        /// <summary>World-space centre of a chunk on the ground plane.</summary>
        public Vector3 ChunkCenter(in ChunkCost chunk) => new Vector3((chunk.X + 0.5f) * ChunkSize, 0f, (chunk.Z + 0.5f) * ChunkSize);

        /// <summary>Largest value of a metric over all chunks (at least 1e-9).</summary>
        public double MaxOf(ChunkMetric metric)
        {
            double max = 1e-9;
            foreach (ChunkCost c in Chunks)
            {
                max = Math.Max(max, c.Value(metric));
            }

            return max;
        }

        /// <summary>A value of a metric as text (memory in MB).</summary>
        public static string Format(ChunkMetric metric, double value) =>
            metric == ChunkMetric.Memory ? (value / 1048576.0).ToString("N2", CultureInfo.InvariantCulture) + " MB" :
            metric == ChunkMetric.Cost ? value.ToString("F3", CultureInfo.InvariantCulture) : value.ToString("N0", CultureInfo.InvariantCulture);
    }
}
