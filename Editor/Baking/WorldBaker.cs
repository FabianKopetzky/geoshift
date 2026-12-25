using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using Unity.Collections;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>Statistics of one bake.</summary>
    public sealed class BakeStatistics
    {
        /// <summary>World name.</summary>
        public string World = "";

        /// <summary>Chunk edge length in metres.</summary>
        public float ChunkSize;

        /// <summary>Chunk blobs the steps can produce (all layers).</summary>
        public int TotalChunks;

        /// <summary>Chunk blobs whose hash changed (rebaked).</summary>
        public int DirtyChunks;

        /// <summary>Rebaked chunk blobs that turned out empty.</summary>
        public int EmptyChunks;

        /// <summary>Cache entries removed because their chunk no longer exists.</summary>
        public int RemovedChunks;

        /// <summary>Sections, vertices and triangles of the rebaked chunks.</summary>
        public long Sections, Vertices, Triangles;

        /// <summary>Foliage instances of the rebaked chunks (T-23).</summary>
        public long FoliageInstances;

        /// <summary>Placed objects of the rebaked chunks, counted once per chunk they overlap (T-29).</summary>
        public long ObjectInstances;

        /// <summary>Uncompressed and compressed bytes of the rebaked chunks.</summary>
        public long RawBytes, CompressedBytes;

        /// <summary>Size of the archive file.</summary>
        public long ArchiveBytes;

        /// <summary>Non-empty blobs in the archive.</summary>
        public int ArchiveEntries;

        /// <summary>Seconds spent hashing, meshing and assembling, and in total.</summary>
        public double HashSeconds, MeshSeconds, AssembleSeconds, TotalSeconds;

        /// <summary>True if the bake was cancelled (the archive was not updated).</summary>
        public bool Cancelled;

        /// <summary>One-line summary for the log.</summary>
        public override string ToString()
        {
            var ci = CultureInfo.InvariantCulture;
            if (Cancelled)
            {
                return string.Format(ci, "Bake of '{0}' cancelled after {1:F1} s.", World, TotalSeconds);
            }

            return string.Format(ci, "Baked '{0}' ({1} m chunks): {2:N0} of {3:N0} chunks changed ({4:N0} empty, {5:N0} removed), " +
                                     "{6:N0} triangles, archive {7:N1} MB with {8:N0} blobs, in {9:F1} s.",
                World, ChunkSize, DirtyChunks, TotalChunks, EmptyChunks, RemovedChunks, Triangles, ArchiveBytes / 1048576.0, ArchiveEntries,
                TotalSeconds);
        }
    }

    /// <summary>
    /// The incremental bake (T-16, BK-01 to BK-04): finds chunks whose content hash differs from the manifest, bakes
    /// them with the <see cref="IBakeStep"/> pipeline into a per-chunk cache, and assembles the <see cref="ChunkArchive"/>
    /// from the cache in a deterministic order. Never writes source data.
    /// </summary>
    /// <remarks>
    /// <para>Cache folder (default <see cref="ArchivePaths.EditorCacheFolder"/>): <c>manifest.bin</c> (layer, chunk,
    /// hash and lengths per blob), <c>chunks/L&lt;layer&gt;_&lt;x&gt;_&lt;z&gt;.blob</c> and <c>world.lpwa</c>.</para>
    /// <para>Call <see cref="Begin"/>, then <see cref="Step"/> every editor update until it returns false (the editor's
    /// <c>BakeTask</c> does this with a progress bar), or <see cref="RunToCompletion"/>. Changing the chunk size changes
    /// every chunk hash, so the next bake rebakes everything; source files are only read.</para>
    /// </remarks>
    public sealed class WorldBaker : IDisposable
    {
        private const string ManifestFile = "manifest.bin";
        private const uint ManifestMagic = 0x4D57504C; // "LPWM"
        private const int ManifestVersion = 5; // 3: per-chunk cost statistics (T-41); 4: terrain blob v4, three seam materials; 5: tool version (T-45)

        private readonly BakeContext _context;
        private readonly IReadOnlyList<IBakeStep> _steps;
        private readonly IReadOnlyList<IWorldBakeProcessor> _processors;
        private readonly Dictionary<(int, ChunkCoord), ManifestEntry> _manifest = new Dictionary<(int, ChunkCoord), ManifestEntry>();
        private readonly List<(int step, ChunkCoord chunk, ulong hash)> _queue = new List<(int, ChunkCoord, ulong)>();
        private readonly Dictionary<(int, ChunkCoord), ulong> _pendingHashes = new Dictionary<(int, ChunkCoord), ulong>();
        private readonly HashSet<(int, ChunkCoord)> _rebaked = new HashSet<(int, ChunkCoord)>();
        private readonly Stopwatch _clock = new Stopwatch();
        private int _next;
        private int _done;
        private bool _archiveInSync;
        private bool _begun;
        private bool _finished;
        private bool _disposed;

        private struct ManifestEntry
        {
            public ulong Hash;
            public int Length;
            public int RawLength;
            public int Sections;
            public int Triangles;
            public int Instances;
        }

        /// <summary>
        /// The standard pipeline: one terrain step per LOD level (T-16, T-19), the coarse surface lookup (T-33), the
        /// distant terrain proxy (T-20) and foliage (T-23) and placed objects (T-29) when the context has any.
        /// </summary>
        public static IReadOnlyList<IBakeStep> DefaultSteps(BakeContext context)
        {
            int levels = Math.Max(1, Math.Min(context.LodLevels, TerrainBakeSettings.MaxLodFor(context.Grid) + 1));
            var steps = new List<IBakeStep>(levels + 1);
            int slots = Math.Max(1, (Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount + 1) / levels + 1);
            for (int lod = 0; lod < levels; lod++)
            {
                steps.Add(new TerrainBakeStep(lod == 0 ? 0 : slots, lod));
            }

            steps.Add(new CoarseBakeStep());
            if (context.FarTileChunks > 0)
            {
                steps.Add(new FarTerrainBakeStep(context.FarTileChunks, Math.Max(2, slots)));
            }

            if (context.Foliage != null)
            {
                steps.Add(new FoliageBakeStep());
            }

            if (context.Objects != null)
            {
                steps.Add(new ObjectBakeStep());
            }

            if (context.Zones != null && context.Zones.Zones.Count > 0)
            {
                steps.Add(new ZoneBakeStep());
            }

            if (context.Markers != null && context.Markers.Markers.Count > 0)
            {
                steps.Add(new MarkerBakeStep());
            }

            return steps;
        }

        /// <summary>Creates a baker. The steps are owned (disposed) by the baker.</summary>
        /// <param name="context">The bake's inputs.</param>
        /// <param name="cacheFolder">Cache folder (chunk blobs, manifest, archive).</param>
        /// <param name="steps">Bake steps; null uses <see cref="DefaultSteps"/>.</param>
        /// <param name="processors">Custom processors (BK-08); null finds the active ones (<see cref="WorldBakeProcessors"/>).</param>
        public WorldBaker(BakeContext context, string cacheFolder, IReadOnlyList<IBakeStep> steps = null, IReadOnlyList<IWorldBakeProcessor> processors = null)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            CacheFolder = cacheFolder ?? throw new ArgumentNullException(nameof(cacheFolder));
            _steps = steps ?? DefaultSteps(context);
            _processors = processors ?? WorldBakeProcessors.CreateActive(context);
            Statistics = new BakeStatistics { World = context.Name, ChunkSize = context.Grid.ChunkWorldSize };
        }

        /// <summary>The cache folder.</summary>
        public string CacheFolder { get; }

        /// <summary>Path of the archive this bake writes.</summary>
        public string ArchivePath => Path.Combine(CacheFolder, ArchivePaths.ArchiveFileName);

        /// <summary>Statistics, filled while the bake runs.</summary>
        public BakeStatistics Statistics { get; }

        /// <summary>True once the bake finished or was cancelled.</summary>
        public bool IsFinished => _finished;

        /// <summary>Progress from 0 to 1.</summary>
        public float Progress => _queue.Count == 0 ? (_finished ? 1f : 0f) : (float)_done / (_queue.Count + 1);

        /// <summary>Changed chunks baked so far in this run.</summary>
        public int CompletedChunks => _done;

        /// <summary>Short description of the current phase.</summary>
        public string Phase { get; private set; } = "Waiting";

        /// <summary>
        /// Hashes every chunk, compares with the manifest, deletes cache entries of chunks that no longer exist and
        /// queues the changed ones. Runs on the main thread (Burst jobs inside).
        /// </summary>
        public void Begin()
        {
            if (_begun)
            {
                return;
            }

            _begun = true;
            _clock.Start();
            Phase = "Hashing";
            Directory.CreateDirectory(ChunkFolder);
            ReadManifest();

            // One directory listing instead of a File.Exists per chunk (T-43: 2.2 s of 28,000 probes on the reference world).
            var blobs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(ChunkFolder, "*.blob"))
            {
                blobs.Add(Path.GetFileName(file));
            }

            var current = new HashSet<(int, ChunkCoord)>();
            var hashes = new Dictionary<ChunkCoord, ulong>();
            for (int s = 0; s < _steps.Count; s++)
            {
                hashes.Clear();
                _steps[s].Prepare(_context, hashes);
                int layer = _steps[s].LayerId;
                var keys = new List<ChunkCoord>(hashes.Keys);
                keys.Sort((a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X));
                foreach (ChunkCoord chunk in keys)
                {
                    ulong hash = hashes[chunk];
                    current.Add((layer, chunk));
                    if (_manifest.TryGetValue((layer, chunk), out ManifestEntry entry) && entry.Hash == hash &&
                        (entry.Length == 0 || blobs.Contains(BlobName(layer, chunk))))
                    {
                        continue;
                    }

                    _queue.Add((s, chunk, hash));
                }
            }

            Statistics.TotalChunks = current.Count;
            Statistics.DirtyChunks = _queue.Count;
            var removed = new List<(int, ChunkCoord)>();
            foreach ((int, ChunkCoord) key in _manifest.Keys)
            {
                if (!current.Contains(key))
                {
                    removed.Add(key);
                }
            }

            foreach ((int layer, ChunkCoord chunk) in removed)
            {
                _manifest.Remove((layer, chunk));
                string path = BlobPath(layer, chunk);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            Statistics.RemovedChunks = removed.Count;
            Statistics.HashSeconds = _clock.Elapsed.TotalSeconds;
            Phase = "Meshing";
            for (int i = 0; i < _processors.Count; i++)
            {
                try
                {
                    _processors[i].OnBakeStarted(_context, Statistics);
                }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogException(e);
                }
            }
        }

        /// <summary>
        /// Advances the bake: collects finished jobs, writes their blobs to the cache and schedules more, for about
        /// <paramref name="budgetMilliseconds"/>. Assembles the archive when everything is baked.
        /// </summary>
        /// <returns>True while the bake is still running.</returns>
        public bool Step(double budgetMilliseconds = 8.0)
        {
            if (_finished)
            {
                return false;
            }

            Begin();
            var budget = new FrameBudget(budgetMilliseconds);
            budget.BeginFrame();
            bool busy = false;
            do
            {
                busy = false;
                for (int s = 0; s < _steps.Count; s++)
                {
                    IBakeStep step = _steps[s];
                    for (int slot = 0; slot < step.SlotCount; slot++)
                    {
                        if (!step.IsFree(slot))
                        {
                            busy = true;
                            if (step.IsCompleted(slot))
                            {
                                Collect(step, slot);
                            }
                        }

                        if (step.IsFree(slot) && TryNext(s, out ChunkCoord chunk))
                        {
                            step.Schedule(slot, chunk);
                            busy = true;
                        }
                    }
                }

                Unity.Jobs.JobHandle.ScheduleBatchedJobs();
            }
            while (busy && budget.HasTimeLeft && AnyCompleted());

            if (!busy && _next >= _queue.Count)
            {
                Statistics.MeshSeconds = _clock.Elapsed.TotalSeconds - Statistics.HashSeconds;
                Phase = "Writing archive";
                Assemble();
                Finish(false);
                return false;
            }

            return true;
        }

        /// <summary>Runs the whole bake on the calling thread, blocking until it is done.</summary>
        public BakeStatistics RunToCompletion() => RunToCompletion(null);

        /// <summary>
        /// Runs the whole bake on the calling thread. <paramref name="progress"/> is called about every 100 ms with the
        /// progress and phase; returning true cancels the bake.
        /// </summary>
        public BakeStatistics RunToCompletion(Func<float, string, bool> progress)
        {
            while (Step(progress != null ? 100.0 : 1000.0))
            {
                if (progress != null && progress(Progress, Phase))
                {
                    Cancel();
                    break;
                }

                CollectFirstBusy(); // every slot is waiting: help with (and wait for) a running job
            }

            return Statistics;
        }

        /// <summary>
        /// Stops the bake: waits for running jobs, keeps what was baked in the cache (so the next bake continues) and
        /// leaves the previous archive untouched.
        /// </summary>
        public void Cancel()
        {
            if (_finished)
            {
                return;
            }

            foreach (IBakeStep step in _steps)
            {
                step.Cancel();
            }

            Finish(true);
        }

        /// <summary>Deletes the bake cache and archive of a folder (the Bake window's Clean).</summary>
        public static void Clean(string cacheFolder)
        {
            if (Directory.Exists(cacheFolder))
            {
                Directory.Delete(cacheFolder, true);
            }
        }

        /// <summary>Path of the last bake report in a cache folder.</summary>
        public static string ReportPath(string cacheFolder) => Path.Combine(cacheFolder, "last_bake.txt");

        /// <summary>Cancels if running and frees the steps.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            if (_begun && !_finished)
            {
                Cancel();
            }

            _disposed = true;
            foreach (IBakeStep step in _steps)
            {
                step.Dispose();
            }
        }

        private string ChunkFolder => Path.Combine(CacheFolder, "chunks");

        private string BlobPath(int layer, ChunkCoord chunk) => Path.Combine(ChunkFolder, BlobName(layer, chunk));

        private static string BlobName(int layer, ChunkCoord chunk) =>
            string.Format(CultureInfo.InvariantCulture, "L{0}_{1}_{2}.blob", layer, chunk.X, chunk.Z);

        private void CollectFirstBusy()
        {
            foreach (IBakeStep step in _steps)
            {
                for (int slot = 0; slot < step.SlotCount; slot++)
                {
                    if (!step.IsFree(slot))
                    {
                        Collect(step, slot);
                        return;
                    }
                }
            }
        }

        private bool AnyCompleted()
        {
            foreach (IBakeStep step in _steps)
            {
                for (int slot = 0; slot < step.SlotCount; slot++)
                {
                    if (!step.IsFree(slot) && step.IsCompleted(slot))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private bool TryNext(int stepIndex, out ChunkCoord chunk)
        {
            // The queue is grouped by step; take the next entry if it belongs to this step.
            if (_next < _queue.Count && _queue[_next].step == stepIndex)
            {
                chunk = _queue[_next].chunk;
                _pendingHashes[(_steps[stepIndex].LayerId, chunk)] = _queue[_next].hash;
                _next++;
                return true;
            }

            chunk = default;
            return false;
        }

        private void Collect(IBakeStep step, int slot)
        {
            ChunkCoord chunk = step.SlotChunk(slot);
            NativeArray<byte> blob = step.Complete(slot, out ChunkBakeStats stats);
            int layer = step.LayerId;
            string path = BlobPath(layer, chunk);
            if (blob.Length > 0)
            {
                File.WriteAllBytes(path, blob.ToArray());
            }
            else
            {
                Statistics.EmptyChunks++;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            _manifest[(layer, chunk)] = new ManifestEntry
            {
                Hash = _pendingHashes[(layer, chunk)], Length = blob.Length, RawLength = stats.RawBytes, Sections = stats.Sections, Triangles = stats.Triangles,
                Instances = stats.Instances,
            };
            _pendingHashes.Remove((layer, chunk));
            _rebaked.Add((layer, chunk));
            Statistics.Sections += stats.Sections;
            Statistics.Vertices += stats.Vertices;
            Statistics.Triangles += stats.Triangles;
            if (layer == BakeLayers.Objects)
            {
                Statistics.ObjectInstances += stats.Instances;
            }
            else
            {
                Statistics.FoliageInstances += stats.Instances;
            }

            Statistics.RawBytes += stats.RawBytes;
            Statistics.CompressedBytes += stats.CompressedBytes;
            _done++;
            if (_processors.Count > 0)
            {
                var report = new ChunkBakeReport(_context, step.Name, layer, chunk, stats, blob.IsCreated ? blob.AsReadOnly() : default);
                for (int i = 0; i < _processors.Count; i++)
                {
                    try
                    {
                        _processors[i].OnChunkBaked(report);
                    }
                    catch (Exception e)
                    {
                        UnityEngine.Debug.LogException(e);
                    }
                }
            }
        }

        private void Assemble()
        {
            var assemble = Stopwatch.StartNew();
            string archive = ArchivePath;
            if (Statistics.DirtyChunks > 0 || Statistics.RemovedChunks > 0 || !_archiveInSync || !File.Exists(archive))
            {
                var entries = new List<ChunkArchiveEntry>();
                foreach (KeyValuePair<(int, ChunkCoord), ManifestEntry> pair in _manifest)
                {
                    if (pair.Value.Length > 0)
                    {
                        entries.Add(new ChunkArchiveEntry { Layer = pair.Key.Item1, Chunk = pair.Key.Item2, Length = pair.Value.Length, RawLength = pair.Value.RawLength });
                    }
                }

                // Unchanged blobs are copied from the previous archive (one sequential read in the same file order)
                // instead of opening thousands of cache files; rebaked ones come from the cache.
                ChunkArchive previous = null;
                FileStream old = null;
                try
                {
                    if (_archiveInSync && File.Exists(archive))
                    {
                        previous = ChunkArchive.Open(archive);
                        old = previous.Grid.Equals(_context.Grid) ? new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16) : null;
                    }
                }
                catch (InvalidDataException)
                {
                    previous = null;
                }

                try
                {
                    ChunkArchive.Write(archive, _context.Grid, entries, e =>
                    {
                        if (old != null && !_rebaked.Contains((e.Layer, e.Chunk)) && previous.TryGetEntry(e.Chunk, e.Layer, out ChunkArchiveEntry p) &&
                            p.Length == e.Length)
                        {
                            var bytes = new byte[p.Length];
                            old.Position = p.Offset;
                            int read = 0;
                            while (read < bytes.Length)
                            {
                                int n = old.Read(bytes, read, bytes.Length - read);
                                if (n <= 0)
                                {
                                    throw new EndOfStreamException("Previous archive is truncated.");
                                }

                                read += n;
                            }

                            return bytes;
                        }

                        return File.ReadAllBytes(BlobPath(e.Layer, e.Chunk));
                    }, () =>
                    {
                        old?.Dispose();
                        old = null;
                    });
                }
                finally
                {
                    old?.Dispose();
                }

                Statistics.ArchiveEntries = entries.Count;
            }
            else
            {
                foreach (ManifestEntry e in _manifest.Values)
                {
                    Statistics.ArchiveEntries += e.Length > 0 ? 1 : 0;
                }
            }

            _archiveInSync = true;
            Statistics.ArchiveBytes = new FileInfo(archive).Length;
            Statistics.AssembleSeconds = assemble.Elapsed.TotalSeconds;
        }

        private void Finish(bool cancelled)
        {
            _finished = true;
            Statistics.Cancelled = cancelled;
            Statistics.TotalSeconds = _clock.Elapsed.TotalSeconds;
            Phase = cancelled ? "Cancelled" : "Done";
            if (cancelled && (_done > 0 || Statistics.RemovedChunks > 0))
            {
                _archiveInSync = false; // the cache moved on, the archive did not
            }

            if (_begun)
            {
                WriteManifest();
                File.WriteAllText(ReportPath(CacheFolder), Statistics.ToString());
                if (!cancelled)
                {
                    BakeReport.Build(ManifestCosts(), Statistics, _context.Grid).Save(BakeReport.PathIn(CacheFolder));
                }
                for (int i = 0; i < _processors.Count; i++)
                {
                    try
                    {
                        _processors[i].OnBakeFinished(_context, Statistics);
                    }
                    catch (Exception e)
                    {
                        UnityEngine.Debug.LogException(e);
                    }
                }
            }
        }

        private void ReadManifest()
        {
            _manifest.Clear();
            string path = Path.Combine(CacheFolder, ManifestFile);
            if (!File.Exists(path))
            {
                return;
            }

            try
            {
                using (var reader = new BinaryReader(File.OpenRead(path)))
                {
                    if (reader.ReadUInt32() != ManifestMagic || reader.ReadInt32() != ManifestVersion)
                    {
                        return;
                    }

                    // Another tool version may mesh or pack differently from the same source: bake everything once (T45-5).
                    if (reader.ReadString() != PackagePaths.ToolVersion)
                    {
                        return;
                    }

                    _archiveInSync = reader.ReadBoolean();
                    int count = reader.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        int layer = reader.ReadInt32();
                        var chunk = new ChunkCoord(reader.ReadInt32(), reader.ReadInt32());
                        var entry = new ManifestEntry
                        {
                            Hash = reader.ReadUInt64(), Length = reader.ReadInt32(), RawLength = reader.ReadInt32(), Sections = reader.ReadInt32(),
                            Triangles = reader.ReadInt32(), Instances = reader.ReadInt32(),
                        };
                        _manifest[(layer, chunk)] = entry;
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is EndOfStreamException)
            {
                WorldLog.Warning("Bake", "Bake manifest is damaged; baking everything again. " + e.Message);
                _manifest.Clear();
                _archiveInSync = false;
            }
        }

        /// <summary>Per-blob statistics of the current manifest (T-41), in a stable order.</summary>
        public List<ChunkCostRecord> ManifestCosts()
        {
            var list = new List<ChunkCostRecord>(_manifest.Count);
            foreach (KeyValuePair<(int, ChunkCoord), ManifestEntry> pair in _manifest)
            {
                ManifestEntry e = pair.Value;
                list.Add(new ChunkCostRecord
                {
                    Layer = pair.Key.Item1, X = pair.Key.Item2.X, Z = pair.Key.Item2.Z, RawBytes = e.RawLength, CompressedBytes = e.Length, Sections = e.Sections,
                    Triangles = e.Triangles, Instances = e.Instances,
                });
            }

            list.Sort((a, b) => a.Layer != b.Layer ? a.Layer.CompareTo(b.Layer) : a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X));
            return list;
        }

        private void WriteManifest()
        {
            var keys = new List<(int, ChunkCoord)>(_manifest.Keys);
            keys.Sort((a, b) => a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : a.Item2.MortonCode.CompareTo(b.Item2.MortonCode));
            string path = Path.Combine(CacheFolder, ManifestFile);
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write(ManifestMagic);
                writer.Write(ManifestVersion);
                writer.Write(PackagePaths.ToolVersion);
                writer.Write(_archiveInSync);
                writer.Write(keys.Count);
                foreach ((int layer, ChunkCoord chunk) in keys)
                {
                    ManifestEntry e = _manifest[(layer, chunk)];
                    writer.Write(layer);
                    writer.Write(chunk.X);
                    writer.Write(chunk.Z);
                    writer.Write(e.Hash);
                    writer.Write(e.Length);
                    writer.Write(e.RawLength);
                    writer.Write(e.Sections);
                    writer.Write(e.Triangles);
                    writer.Write(e.Instances);
                }
            }
        }

        /// <summary>A readable multi-line report (Bake window, benchmark).</summary>
        public static string FormatReport(BakeStatistics s)
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine(s.ToString());
            sb.AppendLine(string.Format(ci, "Hash {0:F2} s, mesh {1:F2} s, archive {2:F2} s.", s.HashSeconds, s.MeshSeconds, s.AssembleSeconds));
            sb.AppendLine(string.Format(ci, "Rebaked: {0:N0} sections, {1:N0} vertices, {2:N0} foliage instances, {3:N0} objects, {4:N1} MB raw, {5:N1} MB compressed.",
                s.Sections, s.Vertices, s.FoliageInstances, s.ObjectInstances, s.RawBytes / 1048576.0, s.CompressedBytes / 1048576.0));
            return sb.ToString();
        }
    }
}
