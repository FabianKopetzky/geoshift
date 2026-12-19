using System;
using System.Collections.Generic;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Streaming
{
    /// <summary>Life cycle of a chunk in one layer (RT-10, Implementation Tickets 3.3).</summary>
    public enum ChunkState
    {
        /// <summary>Not loaded (or failed to load; retried after it leaves the radius).</summary>
        Unloaded,

        /// <summary>Wanted, waiting for a load slot.</summary>
        Queued,

        /// <summary>Reading and decoding on worker threads.</summary>
        Loading,

        /// <summary>Decoded, waiting for main-thread activation within the frame budget.</summary>
        Ready,

        /// <summary>Visible or usable.</summary>
        Active,

        /// <summary>Being released (transient: the streamer releases chunks in the same tick).</summary>
        Unloading,
    }

    /// <summary>One chunk of one layer, as the streamer tracks it. Pooled; layers keep their data in <see cref="LayerData"/>.</summary>
    public sealed class ChunkEntry
    {
        /// <summary>The chunk.</summary>
        public ChunkCoord Chunk { get; internal set; }

        /// <summary>Current state.</summary>
        public ChunkState State { get; internal set; }

        /// <summary>Load priority: smaller loads first (distance weighted by the view direction).</summary>
        public float Priority { get; internal set; }

        /// <summary>Horizontal distance to the nearest interest source at the last scan.</summary>
        public float Distance { get; internal set; }

        /// <summary>The layer's own data for this chunk (set in <see cref="IChunkLayer.Load"/>).</summary>
        public object LayerData;

        /// <summary>True while the chunk is shown but waits to be released within the frame budget.</summary>
        public bool IsPendingRelease => PendingRelease;

        internal bool Failed;
        internal bool PendingRelease;
        internal int ScanStamp;
    }

    /// <summary>
    /// A runtime content layer (Implementation Tickets 3.3): terrain visuals now, collision, foliage, objects and others
    /// later. The streamer drives every layer through the same state machine; adding a feature means adding a layer.
    /// </summary>
    /// <remarks>
    /// Deviation from the contract's <c>Load(ChunkPayload)</c>: a layer starts its own load from its source and reports
    /// completion when polled, so loads need no allocation (DECISIONS.md T17-2).
    /// </remarks>
    public interface IChunkLayer : IDisposable
    {
        /// <summary>Display name.</summary>
        string Name { get; }

        /// <summary>Load radius of this layer for a source's radii.</summary>
        float GetRadius(in LayerRadii radii);

        /// <summary>True if the chunk has content for this layer (chunks without content are never queued).</summary>
        bool HasData(ChunkCoord chunk);

        /// <summary>Queued → Loading: start reading and decoding on worker threads.</summary>
        void Load(ChunkEntry entry);

        /// <summary>Loading → Ready when true. <paramref name="failed"/> reports a load that cannot complete.</summary>
        bool PollLoaded(ChunkEntry entry, out bool failed);

        /// <summary>Ready → Active when true. Main-thread work must respect the budget; it may take several frames.</summary>
        bool Activate(ChunkEntry entry, FrameBudget budget);

        /// <summary>Active → hidden, keeping the data (reserved for LOD swaps and pause).</summary>
        void Deactivate(ChunkEntry entry);

        /// <summary>Any state → Unloaded: return everything to the pools (cancels a load in flight).</summary>
        void Release(ChunkEntry entry);

        /// <summary>Start of a streamer tick: housekeeping such as recycling cancelled loads.</summary>
        void BeginFrame();

        /// <summary>End of a streamer tick: deferred cleanup (freeing released meshes) while the budget lasts.</summary>
        void EndFrame(FrameBudget budget);
    }

    /// <summary>
    /// Streams chunks around the interest sources (RT-10, RT-13 to RT-15): one state machine per layer and chunk,
    /// nearest-and-ahead-first priority, cancellation of obsolete loads, an unload margin (hysteresis), a limit on
    /// concurrent loads and a main-thread <see cref="FrameBudget"/>. Allocation free after warm-up.
    /// </summary>
    public sealed class ChunkStreamer : IDisposable
    {
        private readonly InterestSet _interests;
        private readonly List<Track> _tracks = new List<Track>(4);
        private readonly Stack<ChunkEntry> _entryPool = new Stack<ChunkEntry>(256);
        private readonly List<ChunkEntry> _scratch = new List<ChunkEntry>(256);
        private readonly FrameBudget _budget;
        private float3[] _lastPositions = new float3[4];
        private float3[] _lastForwards = new float3[4];
        private int _lastInterestVersion = -1;
        private int _scanCursor;
        private bool _rescan = true;
        private bool _disposed;
        private readonly Dictionary<ChunkCoord, uint[]> _pins = new Dictionary<ChunkCoord, uint[]>(32);
        private readonly Stack<uint[]> _pinArrays = new Stack<uint[]>(32);

        private sealed class Track
        {
            public IChunkLayer Layer;
            public readonly Dictionary<ChunkCoord, ChunkEntry> Entries = new Dictionary<ChunkCoord, ChunkEntry>(512);
            public readonly MinHeap<ChunkEntry> Queue = new MinHeap<ChunkEntry>(512);
            public readonly List<ChunkEntry> Loading = new List<ChunkEntry>(16);
            public readonly List<ChunkEntry> Ready = new List<ChunkEntry>(64);
            public readonly List<ChunkEntry> Releasing = new List<ChunkEntry>(64);
            public int ActiveCount;

            /// <summary>Stamp of this layer's last scan (layers are rescanned one at a time, T-43).</summary>
            public int Stamp;

            /// <summary>A source moved or the settings changed since this layer's last scan.</summary>
            public bool NeedsScan;
        }

        /// <summary>Active chunks released per frame even when the budget is spent (the rest follow while time is left).</summary>
        public const int MinReleasesPerFrame = 4;

        /// <summary>Creates a streamer for a grid and a set of interest sources.</summary>
        public ChunkStreamer(ChunkGrid grid, InterestSet interests, StreamingSettings settings)
        {
            Grid = grid;
            _interests = interests ?? throw new ArgumentNullException(nameof(interests));
            Settings = settings;
            _budget = new FrameBudget(settings.FrameBudgetMilliseconds);
        }

        /// <summary>The chunk grid.</summary>
        public ChunkGrid Grid { get; }

        /// <summary>Streaming settings; changes apply on the next tick.</summary>
        public StreamingSettings Settings { get; set; }

        /// <summary>True while streaming is paused (RT-07): nothing new loads or unloads; loads in flight finish.</summary>
        public bool Paused { get; set; }

        /// <summary>Main-thread milliseconds of the last tick.</summary>
        public double LastTickMilliseconds { get; private set; }

        /// <summary>
        /// Milliseconds of the last tick per phase: x = layer housekeeping and interest scan, y = polling loads,
        /// z = starting loads, w = activation and deferred cleanup. Diagnostics.
        /// </summary>
        public double4 LastTickPhases { get; private set; }

        /// <summary>Increases whenever a chunk becomes active or leaves the active state (readiness checks).</summary>
        public int StateVersion { get; private set; }

        /// <summary>
        /// Raised when a chunk of a layer becomes active (true) or stops being active (false): layer index, chunk
        /// (T-33, RT-52). Raised on the main thread inside <see cref="Tick"/> and <see cref="Dispose"/>.
        /// </summary>
        public event Action<int, ChunkCoord, bool> ChunkActiveChanged;

        /// <summary>Number of layers.</summary>
        public int LayerCount => _tracks.Count;

        /// <summary>Adds a layer; returns its index.</summary>
        public int AddLayer(IChunkLayer layer)
        {
            _tracks.Add(new Track { Layer = layer ?? throw new ArgumentNullException(nameof(layer)) });
            _rescan = true;
            return _tracks.Count - 1;
        }

        /// <summary>A layer by index.</summary>
        public IChunkLayer GetLayer(int index) => _tracks[index].Layer;

        /// <summary>Chunks in a state for a layer (diagnostics and tests).</summary>
        public int CountInState(int layer, ChunkState state)
        {
            Track t = _tracks[layer];
            switch (state)
            {
                case ChunkState.Active: return t.ActiveCount;
                case ChunkState.Loading: return t.Loading.Count;
                case ChunkState.Ready: return t.Ready.Count;
                default:
                    int n = 0;
                    foreach (ChunkEntry e in t.Entries.Values)
                    {
                        n += e.State == state ? 1 : 0;
                    }

                    return n;
            }
        }

        /// <summary>Chunks waiting for a load slot in a layer (queue length, debug overlay).</summary>
        public int GetQueueLength(int layer) => _tracks[layer].Queue.Count;

        /// <summary>Shown chunks waiting to be released within the frame budget (T21-8).</summary>
        public int GetPendingReleaseCount(int layer) => _tracks[layer].Releasing.Count;

        /// <summary>
        /// Adds every tracked entry of a layer (any state but unloaded) to <paramref name="results"/> (cleared first). For
        /// debug views; allocation-free once the list has grown.
        /// </summary>
        public void GetEntries(int layer, List<ChunkEntry> results)
        {
            results.Clear();
            foreach (ChunkEntry e in _tracks[layer].Entries.Values)
            {
                results.Add(e);
            }
        }

        /// <summary>The streamer's entry of a chunk in a layer, if it is tracked (tests and debugging).</summary>
        internal bool TryGetEntry(int layer, ChunkCoord chunk, out ChunkEntry entry) => _tracks[layer].Entries.TryGetValue(chunk, out entry);

        /// <summary>State of a chunk in a layer (<see cref="ChunkState.Unloaded"/> if not tracked).</summary>
        public ChunkState GetState(int layer, ChunkCoord chunk) =>
            _tracks[layer].Entries.TryGetValue(chunk, out ChunkEntry e) ? e.State : ChunkState.Unloaded;

        /// <summary>
        /// Counts the chunks with data within <paramref name="radius"/> of a position and how many of them are active.
        /// </summary>
        public void CountArea(int layer, float3 position, float radius, out int required, out int active)
        {
            Track t = _tracks[layer];
            required = 0;
            active = 0;
            Grid.ChunksInRadius(position.xz, radius, out int2 min, out int2 max);
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    var chunk = new ChunkCoord(x, z);
                    if (Grid.DistanceToChunk(position.xz, chunk) > radius || !t.Layer.HasData(chunk))
                    {
                        continue;
                    }

                    // A chunk that failed to load is skipped (NF-Q03): it counts as done, so loading never waits for it.
                    required++;
                    if (t.Entries.TryGetValue(chunk, out ChunkEntry e) && (e.State == ChunkState.Active || e.Failed && e.State == ChunkState.Unloaded))
                    {
                        active++;
                    }
                }
            }
        }

        /// <summary>True while a layer waits for its rescan (layers are rescanned one at a time within the frame budget, T-43).</summary>
        public bool IsScanPending(int layer) => _tracks[layer].NeedsScan;

        /// <summary>
        /// True when streaming has nothing left to do: every layer scanned, and no chunk queued, loading, ready or waiting
        /// for release.
        /// </summary>
        public bool IsIdle
        {
            get
            {
                for (int i = 0; i < _tracks.Count; i++)
                {
                    Track t = _tracks[i];
                    if (t.NeedsScan || t.Queue.Count > 0 || t.Loading.Count > 0 || t.Ready.Count > 0 || t.Releasing.Count > 0)
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        /// <summary>True if every chunk with data within the radius is active in the layer.</summary>
        public bool IsAreaReady(int layer, float3 position, float radius)
        {
            CountArea(layer, position, radius, out int required, out int active);
            return active == required;
        }

        /// <summary>
        /// Re-evaluates which chunks are wanted on the next tick, after radii or the unload margin changed (settings
        /// changes, T-21). Nothing is released that is still within reach.
        /// </summary>
        public void RequestRescan() => _rescan = true;

        /// <summary>
        /// Holds a chunk loaded in the layers of <paramref name="layerMask"/> (bit <c>i</c> = layer <c>i</c>) regardless of
        /// interest sources (T-32, DY-03 Keep Chunk Loaded). Pins are reference counted per layer and count as interest:
        /// a pinned chunk is loaded if it has data and is never unloaded until every pin is gone. Allocation free after warm-up.
        /// </summary>
        public PinHandle Pin(ChunkCoord chunk, uint layerMask)
        {
            if (!_pins.TryGetValue(chunk, out uint[] counts))
            {
                counts = _pinArrays.Count > 0 ? _pinArrays.Pop() : new uint[32];
                Array.Clear(counts, 0, counts.Length);
                _pins.Add(chunk, counts);
            }

            for (int i = 0; i < 32; i++)
            {
                counts[i] += (layerMask >> i) & 1u;
            }

            _rescan = true;
            return new PinHandle(chunk, layerMask);
        }

        /// <summary>Drops a pin made by <see cref="Pin"/>; the chunk unloads normally once no pin and no source wants it.</summary>
        public void Unpin(PinHandle handle)
        {
            if (!handle.IsValid || !_pins.TryGetValue(handle.Chunk, out uint[] counts))
            {
                return;
            }

            bool any = false;
            for (int i = 0; i < 32; i++)
            {
                uint take = (handle.LayerMask >> i) & 1u;
                counts[i] = counts[i] >= take ? counts[i] - take : 0u;
                any |= counts[i] > 0;
            }

            if (!any)
            {
                _pins.Remove(handle.Chunk);
                _pinArrays.Push(counts);
            }

            _rescan = true;
        }

        /// <summary>Number of chunks with at least one pin.</summary>
        public int PinnedChunkCount => _pins.Count;

        /// <summary>True if a chunk is pinned in a layer.</summary>
        public bool IsPinned(int layer, ChunkCoord chunk) => _pins.TryGetValue(chunk, out uint[] counts) && layer < 32 && counts[layer] > 0;

        /// <summary>Releases every chunk and loads again from scratch (RT-07).</summary>
        public void ForceRefresh()
        {
            foreach (Track t in _tracks)
            {
                ReleaseAll(t);
            }

            _rescan = true;
        }

        /// <summary>Advances streaming by one frame. Call once per frame on the main thread.</summary>
        public void Tick()
        {
            if (_disposed)
            {
                return;
            }

            long start = Stopwatch.GetTimestamp();
            _budget.BudgetMilliseconds = Settings.FrameBudgetMilliseconds;
            _budget.BeginFrame();
            for (int i = 0; i < _tracks.Count; i++)
            {
                _tracks[i].Layer.BeginFrame();
            }

            if (!Paused)
            {
                if (InterestsChanged())
                {
                    for (int i = 0; i < _tracks.Count; i++)
                    {
                        _tracks[i].NeedsScan = true;
                    }
                }

                ScanWaitingTracks();
            }

            long scanned = Stopwatch.GetTimestamp();
            long polled = 0, started = 0;
            for (int i = 0; i < _tracks.Count; i++)
            {
                Track t = _tracks[i];
                long a = Stopwatch.GetTimestamp();
                PollLoading(t);
                long b = Stopwatch.GetTimestamp();
                if (!Paused)
                {
                    StartLoads(t);
                }

                long c = Stopwatch.GetTimestamp();
                if (!Paused)
                {
                    ProcessReleases(t);
                }

                Activate(t);
                t.Layer.EndFrame(_budget);
                polled += b - a;
                started += c - b;
            }

            long end = Stopwatch.GetTimestamp();
            double toMs = 1000.0 / Stopwatch.Frequency;
            LastTickMilliseconds = (end - start) * toMs;
            LastTickPhases = new double4((scanned - start) * toMs, polled * toMs, started * toMs, (end - scanned - polled - started) * toMs);
        }

        /// <summary>Releases every chunk of every layer and disposes the layers.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (Track t in _tracks)
            {
                ReleaseAll(t);
                t.Layer.Dispose();
            }

            _tracks.Clear();
        }

        /// <summary>
        /// Rescans the layers that wait for it: at least one per frame, more while the frame budget lasts, round robin
        /// (T-43, RT-13: scanning every layer of the reference world in one frame took 3.4 ms in the player).
        /// </summary>
        private void ScanWaitingTracks()
        {
            int count = _tracks.Count;
            int scanned = 0;
            for (int n = 0; n < count; n++)
            {
                int index = (_scanCursor + n) % count;
                Track t = _tracks[index];
                if (!t.NeedsScan)
                {
                    continue;
                }

                if (scanned > 0 && !_budget.HasTimeLeft)
                {
                    _scanCursor = index;
                    return;
                }

                t.NeedsScan = false;
                t.Stamp++;
                Scan(t);
                scanned++;
                _scanCursor = (index + 1) % count;
            }
        }

        private bool InterestsChanged()
        {
            bool changed = _rescan || _interests.Version != _lastInterestVersion;
            if (_lastPositions.Length < _interests.Count)
            {
                _lastPositions = new float3[_interests.Count * 2];
                _lastForwards = new float3[_interests.Count * 2];
                changed = true;
            }

            // Rescan when a source moved an eighth of a chunk, or turned noticeably while chunks wait in a queue: the view
            // direction only orders the queue, so turning in place with nothing queued changes nothing (T-43: those
            // rescans were the steady-state frames above the NF-P01 budget).
            float moveSq = Grid.ChunkWorldSize * Grid.ChunkWorldSize / 64f;
            bool queued = false;
            for (int i = 0; i < _tracks.Count && !queued; i++)
            {
                queued = _tracks[i].Queue.Count > 0;
            }

            for (int i = 0; i < _interests.Count; i++)
            {
                IInterestSource s = _interests[i];
                float3 p = _interests.WorldPosition(s);
                float3 f = s.Forward;
                bool turned = queued && math.dot(f, _lastForwards[i]) < 0.95f * math.length(f) * math.length(_lastForwards[i]);
                if (changed || math.distancesq(p, _lastPositions[i]) > moveSq || turned)
                {
                    changed = true;
                    _lastPositions[i] = p;
                    _lastForwards[i] = f;
                }
            }

            _lastInterestVersion = _interests.Version;
            _rescan = false;
            return changed;
        }

        private void Scan(Track t)
        {
            float margin = Settings.UnloadMargin;
            float viewWeight = Settings.ViewDirectionWeight;

            // Want every chunk with data inside any source's radius.
            for (int i = 0; i < _interests.Count; i++)
            {
                IInterestSource s = _interests[i];
                if (!s.IsActive)
                {
                    continue;
                }

                float radius = t.Layer.GetRadius(s.Radii);
                if (radius <= 0f)
                {
                    continue;
                }

                float2 p = _interests.WorldPosition(s).xz;
                float2 forward = math.normalizesafe(s.Forward.xz);
                Grid.ChunksInRadius(p, radius, out int2 min, out int2 max);
                float half = Grid.ChunkWorldSize * 0.5f;
                for (int z = min.y; z <= max.y; z++)
                {
                    for (int x = min.x; x <= max.x; x++)
                    {
                        var chunk = new ChunkCoord(x, z);
                        float distance = Grid.DistanceToChunk(p, chunk);
                        if (distance > radius)
                        {
                            continue;
                        }

                        float2 center = (float2)chunk.Value * Grid.ChunkWorldSize + half;
                        float facing = math.dot(math.normalizesafe(center - p), forward); // -1 behind .. 1 ahead
                        float priority = distance * (1f - viewWeight * facing);
                        if (t.Entries.TryGetValue(chunk, out ChunkEntry e))
                        {
                            if (e.ScanStamp != t.Stamp)
                            {
                                e.ScanStamp = t.Stamp;
                                e.Priority = priority;
                                e.Distance = distance;
                            }
                            else
                            {
                                e.Priority = math.min(e.Priority, priority);
                                e.Distance = math.min(e.Distance, distance);
                            }

                            continue;
                        }

                        if (!t.Layer.HasData(chunk))
                        {
                            continue;
                        }

                        e = _entryPool.Count > 0 ? _entryPool.Pop() : new ChunkEntry();
                        e.Chunk = chunk;
                        e.State = ChunkState.Queued;
                        e.Priority = priority;
                        e.Distance = distance;
                        e.Failed = false;
                        e.LayerData = null;
                        e.ScanStamp = t.Stamp;
                        t.Entries.Add(chunk, e);
                    }
                }
            }

            // Pinned chunks (T-32) are wanted like chunks under a source, at the highest priority.
            int layerIndex = _tracks.IndexOf(t);
            foreach (KeyValuePair<ChunkCoord, uint[]> pin in _pins)
            {
                if (layerIndex >= 32 || pin.Value[layerIndex] == 0)
                {
                    continue;
                }

                if (t.Entries.TryGetValue(pin.Key, out ChunkEntry e))
                {
                    e.ScanStamp = t.Stamp;
                    e.Priority = 0f;
                    continue;
                }

                if (!t.Layer.HasData(pin.Key))
                {
                    continue;
                }

                e = _entryPool.Count > 0 ? _entryPool.Pop() : new ChunkEntry();
                e.Chunk = pin.Key;
                e.State = ChunkState.Queued;
                e.Priority = 0f;
                e.Distance = 0f;
                e.Failed = false;
                e.LayerData = null;
                e.ScanStamp = t.Stamp;
                t.Entries.Add(pin.Key, e);
            }

            // Release chunks beyond every source's radius plus the margin (RT-15); requeue the rest by priority.
            _scratch.Clear();
            t.Queue.Clear();
            foreach (ChunkEntry e in t.Entries.Values)
            {
                if (e.ScanStamp != t.Stamp && !WithinUnloadRadius(t, e.Chunk, margin))
                {
                    _scratch.Add(e);
                }
                else if (e.State == ChunkState.Queued && !e.Failed)
                {
                    t.Queue.Push(e, e.Priority);
                }
            }

            for (int i = 0; i < _scratch.Count; i++)
            {
                ChunkEntry e = _scratch[i];
                if (e.State != ChunkState.Active)
                {
                    Release(t, e); // cheap: nothing is shown yet
                }
                else if (!e.PendingRelease)
                {
                    // Shown chunks go within the frame budget (a fast move can drop a hundred at once).
                    e.PendingRelease = true;
                    t.Releasing.Add(e);
                }
            }
        }

        /// <summary>
        /// Releases active chunks that left the unload radius, oldest first: at least <see cref="MinReleasesPerFrame"/>
        /// per frame, more while the budget lasts. A chunk wanted again meanwhile stays.
        /// </summary>
        private void ProcessReleases(Track t)
        {
            float margin = Settings.UnloadMargin;
            int done = 0;
            int i = 0;
            while (i < t.Releasing.Count && (done < MinReleasesPerFrame || _budget.HasTimeLeft))
            {
                i++;
                ChunkEntry e = t.Releasing[i - 1];
                if (!e.PendingRelease)
                {
                    continue; // already released (refresh) or kept
                }

                e.PendingRelease = false;
                if (e.ScanStamp == t.Stamp || WithinUnloadRadius(t, e.Chunk, margin))
                {
                    continue;
                }

                Release(t, e);
                done++;
            }

            t.Releasing.RemoveRange(0, i);
        }

        private bool WithinUnloadRadius(Track t, ChunkCoord chunk, float margin)
        {
            if (_pins.Count > 0 && _pins.TryGetValue(chunk, out uint[] counts))
            {
                int layer = _tracks.IndexOf(t);
                if (layer < 32 && counts[layer] > 0)
                {
                    return true;
                }
            }

            for (int i = 0; i < _interests.Count; i++)
            {
                IInterestSource s = _interests[i];
                if (s.IsActive && Grid.DistanceToChunk(_interests.WorldPosition(s).xz, chunk) <= t.Layer.GetRadius(s.Radii) + margin)
                {
                    return true;
                }
            }

            return false;
        }

        private void PollLoading(Track t)
        {
            for (int i = t.Loading.Count - 1; i >= 0; i--)
            {
                ChunkEntry e = t.Loading[i];
                if (!t.Layer.PollLoaded(e, out bool failed))
                {
                    continue;
                }

                t.Loading.RemoveAt(i);
                if (failed)
                {
                    t.Layer.Release(e);
                    e.LayerData = null;
                    e.State = ChunkState.Unloaded;
                    e.Failed = true;
                    WorldLog.Warning("Streaming", $"{t.Layer.Name}: {e.Chunk} failed to load and is skipped; it is retried after it leaves the radius and comes back.");
                    continue;
                }

                e.State = ChunkState.Ready;
                InsertByPriority(t.Ready, e);
            }
        }

        private void StartLoads(Track t)
        {
            int max = math.max(1, Settings.MaxConcurrentLoads);
            while (t.Loading.Count < max && t.Queue.TryPop(out ChunkEntry e, out _))
            {
                if (e.State != ChunkState.Queued)
                {
                    continue;
                }

                e.State = ChunkState.Loading;
                t.Layer.Load(e);
                t.Loading.Add(e);
            }
        }

        private void Activate(Track t)
        {
            // At least one activation step per frame so streaming always progresses. A layer that waits for worker
            // threads (collision cooking) returns false with budget left: try the next ready chunk meanwhile.
            bool first = true;
            int i = 0;
            while (i < t.Ready.Count && (first || _budget.HasTimeLeft))
            {
                first = false;
                ChunkEntry e = t.Ready[i];
                if (!t.Layer.Activate(e, _budget))
                {
                    if (_budget.IsExhausted)
                    {
                        return; // budget spent mid-chunk; continue next frame
                    }

                    i++;
                    continue;
                }

                t.Ready.RemoveAt(i);
                e.State = ChunkState.Active;
                t.ActiveCount++;
                StateVersion++;
                ChunkActiveChanged?.Invoke(_tracks.IndexOf(t), e.Chunk, true);
            }
        }

        private static void InsertByPriority(List<ChunkEntry> list, ChunkEntry e)
        {
            int i = list.Count;
            while (i > 0 && list[i - 1].Priority > e.Priority)
            {
                i--;
            }

            list.Insert(i, e);
        }

        private void Release(Track t, ChunkEntry e)
        {
            switch (e.State)
            {
                case ChunkState.Loading:
                    t.Loading.Remove(e);
                    break;
                case ChunkState.Ready:
                    t.Ready.Remove(e);
                    break;
                case ChunkState.Active:
                    t.ActiveCount--;
                    StateVersion++;
                    t.Layer.Deactivate(e);
                    ChunkActiveChanged?.Invoke(_tracks.IndexOf(t), e.Chunk, false);
                    break;
            }

            if (e.State != ChunkState.Queued && !(e.State == ChunkState.Unloaded && e.LayerData == null))
            {
                e.State = ChunkState.Unloading;
                t.Layer.Release(e);
            }

            e.State = ChunkState.Unloaded;
            e.LayerData = null;
            e.PendingRelease = false;
            t.Entries.Remove(e.Chunk);
            _entryPool.Push(e);
        }

        private void ReleaseAll(Track t)
        {
            _scratch.Clear();
            foreach (ChunkEntry e in t.Entries.Values)
            {
                _scratch.Add(e);
            }

            for (int i = 0; i < _scratch.Count; i++)
            {
                Release(t, _scratch[i]);
            }

            t.Queue.Clear();
            t.Releasing.Clear();
        }
    }

    /// <summary>A pin of a chunk in some layers (<see cref="ChunkStreamer.Pin"/>); pass it to <see cref="ChunkStreamer.Unpin"/>.</summary>
    public readonly struct PinHandle
    {
        /// <summary>Creates a handle.</summary>
        public PinHandle(ChunkCoord chunk, uint layerMask)
        {
            Chunk = chunk;
            LayerMask = layerMask;
        }

        /// <summary>The pinned chunk.</summary>
        public ChunkCoord Chunk { get; }

        /// <summary>The pinned layers (bit per layer index).</summary>
        public uint LayerMask { get; }

        /// <summary>True for a handle returned by <see cref="ChunkStreamer.Pin"/> (default handles pin nothing).</summary>
        public bool IsValid => LayerMask != 0;
    }
}
