using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Streaming.Layers
{
    /// <summary>
    /// Pool of section renderers (RT-17). Each renderer owns its mesh, so this is also the mesh pool: after warm-up no
    /// GameObject or Mesh is created or destroyed.
    /// </summary>
    public sealed class SectionRendererPool : System.IDisposable
    {
        private readonly Core.ObjectPool<TerrainSectionRenderer> _pool;

        /// <summary>Creates a pool whose renderers are parented under <paramref name="parent"/>.</summary>
        public SectionRendererPool(Transform parent, Material material, int layer, ShadowCastingMode shadows, HideFlags hideFlags = HideFlags.None)
        {
            _pool = new Core.ObjectPool<TerrainSectionRenderer>(
                () => new TerrainSectionRenderer(parent, material, hideFlags, layer, shadows),
                onRelease: r => r.Deactivate(),
                onDestroy: r => r.Destroy(),
                initialCapacity: 256);
        }

        /// <summary>Renderers created so far (active and pooled).</summary>
        public int CountAll => _pool.CountAll;

        /// <summary>Renderers in use.</summary>
        public int CountActive => _pool.CountActive;

        /// <summary>Creates renderers up front so streaming does not create them later.</summary>
        public void Prewarm(int count) => _pool.Prewarm(count);

        /// <summary>Takes a renderer.</summary>
        public TerrainSectionRenderer Get() => _pool.Get();

        /// <summary>Returns a renderer (hidden; its mesh is kept until the owner clears it).</summary>
        public void Release(TerrainSectionRenderer renderer) => _pool.Release(renderer);

        /// <summary>Destroys pooled renderers. Renderers in use must be released first.</summary>
        public void Dispose() => _pool.Dispose();
    }

    /// <summary>
    /// Streams baked terrain meshes (T-17, RT-11 terrain visual): reads each chunk's terrain blob through the
    /// <see cref="IChunkSource"/>, decodes it in a Burst job, and uploads one section per step with
    /// <c>SetVertexBufferData</c> within the frame budget into pooled renderers.
    /// <para>T-19 (TC-10 to TC-12): each chunk shows the LOD that <see cref="Policy"/> picks for its distance. When the
    /// level changes, the new level is loaded and uploaded next to the old one, the two are dithered into each other
    /// over <see cref="LodPolicy.CrossFadeSeconds"/>, then the old renderers return to the pool.</para>
    /// <para>T-43 (NF-P02): chunks at <see cref="MergeFromLod"/> and coarser are also drawn merged, one renderer per group
    /// of <see cref="MergeGroupChunks"/> × <see cref="MergeGroupChunks"/> chunks (twice as wide per coarser level). The
    /// layer keeps a CPU copy of those chunks' meshes; a group is rebuilt when its members change, and while it shows a
    /// chunk the chunk's own renderers are hidden. A chunk that switches level leaves its group first, so the cross-fade
    /// works as before.</para>
    /// </summary>
    /// <remarks>
    /// Lives in <c>Streaming</c> (not <c>Terrain</c>) because it implements <see cref="IChunkLayer"/>; meshing stays in
    /// <c>Terrain</c> (DECISIONS.md O-1).
    /// </remarks>
    public sealed class TerrainVisualLayer : IChunkLayer
    {
        private const MeshUpdateFlags Flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices |
                                              MeshUpdateFlags.DontNotifyMeshUsers;

        private readonly MaterialPropertyBlock _fadeBlock = new MaterialPropertyBlock(); // shared by all section renderers (T-43)
        private readonly IChunkSource _source;
        private readonly NativeScope _scope;
        private readonly SectionRendererPool _renderers;
        private readonly Stack<LoadSlot> _slots = new Stack<LoadSlot>(32);
        private readonly Stack<ChunkVisual> _visuals = new Stack<ChunkVisual>(512);
        private readonly List<LoadSlot> _draining = new List<LoadSlot>(16);
        private readonly List<TerrainSectionRenderer> _toClear = new List<TerrainSectionRenderer>(256);
        private readonly List<LoadSlot> _allSlots = new List<LoadSlot>(32);
        private readonly List<ChunkVisual> _allVisuals = new List<ChunkVisual>(512);
        private readonly VertexAttributeDescriptor[] _layout = new VertexAttributeDescriptor[TerrainVertex.AttributeCount];
        private readonly List<ChunkVisual> _active = new List<ChunkVisual>(512);
        private readonly int _vertexStride = UnsafeUtility.SizeOf<TerrainVertex>();
        private readonly long[] _lodTriangles = new long[BakeLayers.MaxLod + 1];
        private readonly int[] _lodChunks = new int[BakeLayers.MaxLod + 1];
        private int _uploadsThisFrame;
        private int _switchCursor;
        private int _switchesInFlight;
        private int _switchLoads;
        private bool _disposed;

        // Merged far chunks (T-43, NF-P02).
        private const int MaxGroupChunks = 16;
        private readonly SectionRendererPool _groupRenderers;
        private readonly Dictionary<long, MergeGroup> _groups = new Dictionary<long, MergeGroup>(256);
        private readonly Stack<MergeGroup> _freeGroups = new Stack<MergeGroup>(64);
        private readonly List<MergeGroup> _dirtyGroups = new List<MergeGroup>(64);
        private NativeList<TerrainVertex> _mergeVertices;
        private NativeList<uint> _mergeIndices;
        private NativeList<MergeSpan> _mergeSpans;
        private System.IntPtr _mergeToken;
        private int _mergeFromLod = 2;
        private int _mergeGroupChunks = 4;

        /// <summary>Native buffers of one load (read, decompress, decode). Returned to the pool as soon as the chunk is uploaded.</summary>
        private sealed class LoadSlot
        {
            public readonly ChunkReadRequest Request = new ChunkReadRequest();
            public TerrainChunkMesh Mesh = TerrainChunkMesh.Create(Allocator.Persistent);
            public NativeArray<int> Ok = new NativeArray<int>(1, Allocator.Persistent);
            public JobHandle Decode;
            public bool Decoding;
            public System.IntPtr Token;
        }

        /// <summary>A chunk's renderers, plus its load slot until every section is uploaded, plus a pending LOD switch.</summary>
        private sealed class ChunkVisual
        {
            public readonly List<TerrainSectionRenderer> Renderers = new List<TerrainSectionRenderer>(4);
            public readonly List<TerrainSectionRenderer> Next = new List<TerrainSectionRenderer>(4);
            public ChunkEntry Entry;
            public LoadSlot Slot;
            public int Uploaded;
            public int Lod;
            public int ActiveIndex = -1;

            // LOD switch: the next level's slot until uploaded, then the fade.
            public LoadSlot NextSlot;
            public int NextLod = -1;
            public int NextUploaded;
            public float FadeStart = -1f;
            public int FailedLod = -1;

            // Merging (T-43): a CPU copy of the shown level (chunk-local positions, 32-bit indices), the group the chunk
            // belongs to, and the group whose current mesh draws it (its own renderers are hidden then).
            public NativeList<TerrainVertex> MergeVertices;
            public NativeList<uint> MergeIndices;
            public System.IntPtr MergeToken;
            public int MergeLod = -1;
            public float3 MergeMin;
            public float3 MergeMax;
            public MergeGroup Group;
            public MergeGroup MeshGroup;
        }

        /// <summary>One merged renderer: its eligible members and the members its current mesh holds.</summary>
        private sealed class MergeGroup
        {
            public readonly List<ChunkVisual> Members = new List<ChunkVisual>(64);
            public readonly List<ChunkVisual> InMesh = new List<ChunkVisual>(64);
            public long Key;
            public int Lod;
            public int2 Cell;
            public int CellChunks;
            public TerrainSectionRenderer Renderer;
            public long Bytes;
            public bool Dirty;
            public bool Urgent;
            public float ChangedAt;
        }

        /// <summary>Creates the layer.</summary>
        /// <param name="source">Where blobs come from.</param>
        /// <param name="parent">Parent of the section renderers (the world's runtime root).</param>
        /// <param name="material">Terrain material.</param>
        /// <param name="layer">GameObject layer of the renderers.</param>
        /// <param name="shadows">Shadow casting of the renderers.</param>
        /// <param name="scope">Optional owner that tracks the layer's native buffers (leak checks).</param>
        /// <param name="hideFlags">Hide flags of the created objects (the editor's Streaming Preview uses DontSave).</param>
        public TerrainVisualLayer(IChunkSource source, Transform parent, Material material, int layer = 0, ShadowCastingMode shadows = ShadowCastingMode.On,
            NativeScope scope = null, HideFlags hideFlags = HideFlags.None)
        {
            _source = source;
            _scope = scope;
            _renderers = new SectionRendererPool(parent, material, layer, shadows, hideFlags);
            _groupRenderers = new SectionRendererPool(parent, material, layer, shadows, hideFlags);
            _mergeVertices = new NativeList<TerrainVertex>(16384, Allocator.Persistent);
            _mergeIndices = new NativeList<uint>(65536, Allocator.Persistent);
            _mergeSpans = new NativeList<MergeSpan>(64, Allocator.Persistent);
            if (_scope != null)
            {
                _mergeToken = _scope.TrackContainer("Streaming.TerrainMerge", 0);
            }

            TerrainVertex.FillLayout(_layout);
        }

        /// <inheritdoc/>
        public string Name => "Terrain";

        /// <summary>LOD rings, hysteresis and cross-fade time (T-19). Can be changed at any time.</summary>
        public LodPolicy Policy { get; set; } = LodPolicy.Default;

        /// <summary>Most LOD levels used (1 shows LOD0 only); levels missing from the bake fall back to the next finer one.</summary>
        public int MaxLevels { get; set; } = BakeLayers.MaxLod + 1;

        /// <summary>
        /// At most this many LOD switches load or upload at the same time (bounds the extra reads and buffers). Chunks that
        /// only fade do not count: a fade costs no main-thread time.
        /// </summary>
        public int MaxConcurrentSwitches { get; set; } = 8;

        /// <summary>LOD switches loading or uploading right now (at most <see cref="MaxConcurrentSwitches"/>).</summary>
        public int SwitchLoadsInFlight => _switchLoads;

        /// <summary>Triangles currently shown at a LOD (surface and skirts; during a fade both levels count).</summary>
        public long GetTriangleCount(int lod) => lod >= 0 && lod < _lodTriangles.Length ? _lodTriangles[lod] : 0;

        /// <summary>Active chunks showing a LOD (a fading chunk counts at its old level).</summary>
        public int GetChunkCount(int lod) => lod >= 0 && lod < _lodChunks.Length ? _lodChunks[lod] : 0;

        /// <summary>Chunks switching LOD right now (loading, uploading or fading).</summary>
        public int SwitchesInFlight => _switchesInFlight;

        /// <summary>The LOD a chunk of this layer shows, or -1 if it is not active.</summary>
        public static int GetLod(ChunkEntry entry) => entry?.LayerData is ChunkVisual v && v.ActiveIndex >= 0 ? v.Lod : -1;

        /// <summary>Changes whenever a chunk becomes visible or is released (T-20: the distant terrain mask follows it).</summary>
        public int ActiveVersion { get; private set; }

        /// <summary>Number of chunks with visible terrain.</summary>
        public int ActiveChunkCount => _active.Count;

        /// <summary>The chunk of one visible chunk, 0 to <see cref="ActiveChunkCount"/> - 1 (order changes as chunks come and go).</summary>
        public ChunkCoord GetActiveChunk(int index) => _active[index].Entry.Chunk;

        /// <summary>Section renderers (pool statistics).</summary>
        public SectionRendererPool Renderers => _renderers;

        /// <summary>
        /// Chunks at this LOD and coarser are drawn merged (T-43, NF-P02). Above <see cref="BakeLayers.MaxLod"/> turns
        /// merging off. Changing it regroups the chunks that have a CPU copy; other chunks join once they load or switch.
        /// </summary>
        public int MergeFromLod
        {
            get => _mergeFromLod;
            set
            {
                if (value != _mergeFromLod)
                {
                    _mergeFromLod = value;
                    Regroup();
                }
            }
        }

        /// <summary>Chunks per side of a merged group at <see cref="MergeFromLod"/>; each coarser level doubles it (up to 16).</summary>
        public int MergeGroupChunks
        {
            get => _mergeGroupChunks;
            set
            {
                value = math.clamp(value, 1, MaxGroupChunks);
                if (value != _mergeGroupChunks)
                {
                    _mergeGroupChunks = value;
                    Regroup();
                }
            }
        }

        /// <summary>A group whose members only grew waits this long for more changes before it is rebuilt (removals rebuild at once).</summary>
        public float MergeDelaySeconds { get; set; } = 0.25f;

        /// <summary>Merged renderers shown.</summary>
        public int MergedGroupCount { get; private set; }

        /// <summary>Chunks drawn by a merged renderer (their own renderers are hidden).</summary>
        public int MergedChunkCount { get; private set; }

        /// <summary>Groups waiting for a rebuild.</summary>
        public int MergesPending => _dirtyGroups.Count;

        /// <summary>Group rebuilds so far (statistics).</summary>
        public int MergeBuildCount { get; private set; }

        /// <summary>Main-thread time of the last frame's group rebuilds, in milliseconds.</summary>
        public double LastMergeMilliseconds { get; private set; }

        /// <summary>Group records created so far (pool statistics).</summary>
        public int GroupRecordCount { get; private set; }

        /// <summary>Merged renderers (pool statistics).</summary>
        public SectionRendererPool GroupRenderers => _groupRenderers;

        /// <summary>Triangles currently uploaded.</summary>
        public long TriangleCount { get; private set; }

        /// <summary>Bytes of vertex and index data of the shown meshes (GPU memory estimate, T-22 debug overlay).</summary>
        public long MeshBytes { get; private set; }

        /// <summary>Load slots created so far (each holds reusable native buffers; about the number of concurrent loads).</summary>
        public int ChunkDataCount => _allSlots.Count;

        /// <inheritdoc/>
        public float GetRadius(in LayerRadii radii) => radii.TerrainVisual;

        /// <inheritdoc/>
        public bool HasData(ChunkCoord chunk) => _source.HasChunk(chunk, BakeLayers.Terrain);

        /// <summary>Creates renderers, chunk records and load buffers up front, so streaming creates none later (RT-17).</summary>
        public void Prewarm(int renderers, int chunks, int loadSlots)
        {
            _renderers.Prewarm(renderers);
            int groups = math.min(256, chunks / 8 + 8);
            _groupRenderers.Prewarm(groups);
            while (_freeGroups.Count + _groups.Count < groups)
            {
                _freeGroups.Push(new MergeGroup());
            }

            while (_visuals.Count < chunks)
            {
                var v = new ChunkVisual();
                _allVisuals.Add(v);
                _visuals.Push(v);
            }

            while (_slots.Count < loadSlots)
            {
                _slots.Push(CreateSlot());
            }
        }

        /// <inheritdoc/>
        public void EndFrame(FrameBudget budget)
        {
            UpdateLods(budget);
            BuildGroups(budget);

            // Free the meshes of released renderers (GPU memory only for active chunks) while time is left.
            while (_toClear.Count > 0 && budget.HasTimeLeft)
            {
                int last = _toClear.Count - 1;
                _toClear[last].ClearMesh();
                _toClear.RemoveAt(last);
            }
        }

        /// <inheritdoc/>
        public void BeginFrame()
        {
            _uploadsThisFrame = 0;
            for (int i = _draining.Count - 1; i >= 0; i--)
            {
                LoadSlot slot = _draining[i];
                if (!slot.Decode.IsCompleted)
                {
                    continue;
                }

                Finish(slot);
                _draining.RemoveAt(i);
                _slots.Push(slot);
            }
        }

        /// <inheritdoc/>
        public void Load(ChunkEntry entry)
        {
            ChunkVisual v = _visuals.Count > 0 ? _visuals.Pop() : NewVisual();
            LoadSlot slot = _slots.Count > 0 ? _slots.Pop() : CreateSlot();
            entry.LayerData = v;
            v.Entry = entry;
            v.Slot = slot;
            v.Uploaded = 0;
            v.Lod = ResolveLod(entry.Chunk, Policy.Select(entry.Distance, -1, MaxLevels));
            v.FailedLod = -1;
            StartRead(slot, entry.Chunk, v.Lod);
        }

        /// <inheritdoc/>
        public bool PollLoaded(ChunkEntry entry, out bool failed)
        {
            LoadSlot slot = ((ChunkVisual)entry.LayerData).Slot;
            failed = false;
            if (!slot.Decode.IsCompleted)
            {
                return false;
            }

            Finish(slot);
            failed = slot.Request.Status != ChunkReadStatus.Ready || slot.Ok[0] == 0;
            return true;
        }

        /// <inheritdoc/>
        public bool Activate(ChunkEntry entry, FrameBudget budget)
        {
            var v = (ChunkVisual)entry.LayerData;
            NativeList<TerrainSectionInfo> sections = v.Slot.Mesh.Sections;
            while (v.Uploaded < sections.Length)
            {
                if (_uploadsThisFrame > 0 && budget.IsExhausted)
                {
                    return false;
                }

                Upload(entry.Chunk, v.Slot.Mesh, sections[v.Uploaded], v.Renderers, v.Lod);
                CopyForMerge(v, v.Slot.Mesh, sections[v.Uploaded], v.Lod, v.Uploaded == 0);
                v.Uploaded++;
                _uploadsThisFrame++;
            }

            // The GPU has the meshes; the CPU copy goes back to the pool.
            _slots.Push(v.Slot);
            v.Slot = null;
            v.ActiveIndex = _active.Count;
            _active.Add(v);
            ActiveVersion++;
            _lodChunks[v.Lod]++;
            UpdateMembership(v);
            return true;
        }

        /// <inheritdoc/>
        public void Deactivate(ChunkEntry entry)
        {
            if (entry.LayerData is ChunkVisual v)
            {
                foreach (TerrainSectionRenderer r in v.Renderers)
                {
                    r.Renderer.forceRenderingOff = true;
                }

                foreach (TerrainSectionRenderer r in v.Next)
                {
                    r.Renderer.forceRenderingOff = true;
                }
            }
        }

        /// <inheritdoc/>
        public void Release(ChunkEntry entry)
        {
            if (!(entry.LayerData is ChunkVisual v))
            {
                return;
            }

            entry.LayerData = null;
            if (v.ActiveIndex >= 0)
            {
                RemoveActive(v);
                _lodChunks[v.Lod]--;
            }

            // Leave the group; its mesh still holds the chunk until the (immediate) rebuild.
            UpdateMembership(v);
            if (v.MeshGroup != null)
            {
                v.MeshGroup.InMesh.Remove(v);
                MergedChunkCount--;
                v.MeshGroup = null;
            }

            FreeMergeCopy(v);

            ReleaseRenderers(v.Renderers, v.Lod);
            if (v.NextLod >= 0)
            {
                ReleaseRenderers(v.Next, v.NextLod);
                if (v.NextSlot != null)
                {
                    RecycleSlot(v.NextSlot);
                    _switchLoads--;
                }

                EndSwitch(v);
            }

            LoadSlot slot = v.Slot;
            v.Slot = null;
            v.Entry = null;
            _visuals.Push(v);
            RecycleSlot(slot);
        }

        private void RecycleSlot(LoadSlot slot)
        {
            if (slot == null)
            {
                return;
            }

            if (slot.Decoding)
            {
                _source.Cancel(slot.Request);
                _draining.Add(slot); // recycled once its jobs finished (never block the main thread on IO)
                return;
            }

            _slots.Push(slot);
        }

        private void ReleaseRenderers(List<TerrainSectionRenderer> renderers, int lod)
        {
            for (int i = 0; i < renderers.Count; i++)
            {
                TerrainSectionRenderer r = renderers[i];
                long triangles = r.Mesh.GetIndexCount(0) / 3;
                MeshBytes -= MeshSize(r.Mesh);
                TriangleCount -= triangles;
                _lodTriangles[lod] -= triangles;
                r.Renderer.forceRenderingOff = false;
                r.SetLodFade(0f, _fadeBlock);
                _renderers.Release(r);
                _toClear.Add(r);
            }

            renderers.Clear();
        }

        private void RemoveActive(ChunkVisual v)
        {
            int last = _active.Count - 1;
            ChunkVisual moved = _active[last];
            _active[v.ActiveIndex] = moved;
            moved.ActiveIndex = v.ActiveIndex;
            _active.RemoveAt(last);
            v.ActiveIndex = -1;
            ActiveVersion++;
        }

        private void EndSwitch(ChunkVisual v)
        {
            v.NextSlot = null;
            v.NextLod = -1;
            v.NextUploaded = 0;
            v.FadeStart = -1f;
            _switchesInFlight--;
        }

        /// <summary>The finest baked level at or below <paramref name="lod"/> (LOD0 always exists for a loaded chunk).</summary>
        private int ResolveLod(ChunkCoord chunk, int lod)
        {
            for (int l = math.min(lod, BakeLayers.MaxLod); l > 0; l--)
            {
                if (_source.HasChunk(chunk, BakeLayers.TerrainLod(l)))
                {
                    return l;
                }
            }

            return 0;
        }

        private void StartRead(LoadSlot slot, ChunkCoord chunk, int lod)
        {
            slot.Ok[0] = 0;
            JobHandle read = _source.BeginRead(slot.Request, chunk, BakeLayers.TerrainLod(lod));
            slot.Decode = new DecodeJob { Raw = slot.Request.Raw, Mesh = slot.Mesh, Ok = slot.Ok }.Schedule(read);
            slot.Decoding = true;
        }

        /// <summary>
        /// Per frame: starts LOD switches for chunks whose level changed, uploads finished loads within the budget and
        /// advances the cross-fades. Visits every active chunk once a frame (a few hundred field reads, no allocation).
        /// </summary>
        private void UpdateLods(FrameBudget budget)
        {
            int count = _active.Count;
            if (count == 0)
            {
                return;
            }

            LodPolicy policy = Policy;
            float now = Time.unscaledTime;
            float fadeSeconds = policy.CrossFadeSeconds;
            if (_switchCursor >= count)
            {
                _switchCursor = 0;
            }

            for (int n = 0; n < count; n++)
            {
                int index = (_switchCursor + n) % count;
                ChunkVisual v = _active[index];
                if (v.NextLod < 0)
                {
                    if (_switchLoads >= MaxConcurrentSwitches)
                    {
                        continue;
                    }

                    int desired = policy.Select(v.Entry.Distance, v.Lod, MaxLevels);
                    if (desired == v.Lod)
                    {
                        continue;
                    }

                    desired = ResolveLod(v.Entry.Chunk, desired); // archive lookups only when the ring changed
                    if (desired == v.Lod || desired == v.FailedLod)
                    {
                        continue;
                    }

                    v.NextLod = desired;
                    v.NextUploaded = 0;
                    v.NextSlot = _slots.Count > 0 ? _slots.Pop() : CreateSlot();
                    StartRead(v.NextSlot, v.Entry.Chunk, desired);
                    _switchesInFlight++;
                    _switchLoads++;
                    _switchCursor = index + 1;
                    UpdateMembership(v); // a switching chunk leaves its group (the fade needs its own renderers)
                    continue;
                }

                if (v.NextSlot != null)
                {
                    if (v.NextSlot.Decoding)
                    {
                        if (!v.NextSlot.Decode.IsCompleted)
                        {
                            continue;
                        }

                        Finish(v.NextSlot);
                        if (v.NextSlot.Request.Status != ChunkReadStatus.Ready || v.NextSlot.Ok[0] == 0)
                        {
                            v.FailedLod = v.NextLod; // keep the current level; do not retry this one
                            _slots.Push(v.NextSlot);
                            _switchLoads--;
                            EndSwitch(v);
                            UpdateMembership(v);
                            continue;
                        }
                    }

                    NativeList<TerrainSectionInfo> sections = v.NextSlot.Mesh.Sections;
                    while (v.NextUploaded < sections.Length)
                    {
                        if (_uploadsThisFrame > 0 && budget.IsExhausted)
                        {
                            break;
                        }

                        Upload(v.Entry.Chunk, v.NextSlot.Mesh, sections[v.NextUploaded], v.Next, v.NextLod);
                        CopyForMerge(v, v.NextSlot.Mesh, sections[v.NextUploaded], v.NextLod, v.NextUploaded == 0);
                        v.Next[v.Next.Count - 1].SetLodFade(fadeSeconds > 0f ? 1e-3f : 0f, _fadeBlock);
                        v.NextUploaded++;
                        _uploadsThisFrame++;
                    }

                    if (v.NextUploaded < sections.Length)
                    {
                        continue;
                    }

                    _slots.Push(v.NextSlot);
                    v.NextSlot = null;
                    _switchLoads--;
                }

                if (v.FadeStart < 0f)
                {
                    if (v.MeshGroup != null)
                    {
                        continue; // the old level is still drawn merged: fade once the group is rebuilt without it
                    }

                    v.FadeStart = now;
                }

                float f = fadeSeconds > 0f ? (now - v.FadeStart) / fadeSeconds : 1f;
                if (f < 1f)
                {
                    f = math.max(f, 1e-3f);
                    SetFade(v.Next, f);
                    SetFade(v.Renderers, -f);
                    continue;
                }

                // Swap: the new level becomes the chunk's renderers.
                ReleaseRenderers(v.Renderers, v.Lod);
                SetFade(v.Next, 0f);
                v.Renderers.AddRange(v.Next);
                v.Next.Clear();
                _lodChunks[v.Lod]--;
                _lodChunks[v.NextLod]++;
                v.Lod = v.NextLod;
                v.FailedLod = -1;
                EndSwitch(v);
                UpdateMembership(v);
            }
        }

        /// <summary>Copies an uploaded section into the chunk's CPU copy when its level is merged (T-43).</summary>
        private void CopyForMerge(ChunkVisual v, TerrainChunkMesh data, in TerrainSectionInfo s, int lod, bool first)
        {
            if (first)
            {
                v.MergeLod = -1;
                if (v.MergeVertices.IsCreated)
                {
                    v.MergeVertices.Clear();
                    v.MergeIndices.Clear();
                }
            }

            if (lod < _mergeFromLod)
            {
                FreeMergeCopy(v);
                return;
            }

            if (!v.MergeVertices.IsCreated)
            {
                v.MergeVertices = new NativeList<TerrainVertex>(math.max(256, s.VertexCount), Allocator.Persistent);
                v.MergeIndices = new NativeList<uint>(math.max(768, s.IndexCount + s.SkirtIndexCount), Allocator.Persistent);
                if (_scope != null)
                {
                    v.MergeToken = _scope.TrackContainer("Streaming.TerrainMergeCopy", 0);
                }
            }

            float3 offset = new float3(0f, s.SectionY * _source.Grid.ChunkWorldSize, 0f);
            if (v.MergeVertices.Length == 0)
            {
                v.MergeMin = s.BoundsMin + offset;
                v.MergeMax = s.BoundsMax + offset;
            }
            else
            {
                v.MergeMin = math.min(v.MergeMin, s.BoundsMin + offset);
                v.MergeMax = math.max(v.MergeMax, s.BoundsMax + offset);
            }

            new CopySectionJob
            {
                Source = data,
                Section = s,
                Offset = offset,
                Vertices = v.MergeVertices,
                Indices = v.MergeIndices,
            }.Schedule().Complete(); // scheduled, not Run(): Run allocates managed memory in the editor (T-43 GC audit)
            v.MergeLod = lod;
        }

        private void FreeMergeCopy(ChunkVisual v)
        {
            v.MergeLod = -1;
            if (!v.MergeVertices.IsCreated)
            {
                return;
            }

            // Freed, not pooled: pooled records would otherwise keep the largest copy each ever held.
            v.MergeVertices.Dispose();
            v.MergeIndices.Dispose();
            if (_scope != null)
            {
                _scope.UntrackContainer(v.MergeToken);
            }

            v.MergeToken = System.IntPtr.Zero;
        }

        private bool IsMergeable(ChunkVisual v) =>
            v.ActiveIndex >= 0 && v.NextLod < 0 && v.Lod >= _mergeFromLod && v.MergeLod == v.Lod && v.MergeVertices.IsCreated && v.MergeVertices.Length > 0;

        /// <summary>Moves a chunk into the group its state asks for (none when it is not mergeable).</summary>
        private void UpdateMembership(ChunkVisual v)
        {
            MergeGroup want = IsMergeable(v) ? GetGroup(v.Lod, v.Entry.Chunk) : null;
            if (want == v.Group)
            {
                return;
            }

            if (v.Group != null)
            {
                v.Group.Members.Remove(v);
                MarkDirty(v.Group, true);
            }

            v.Group = want;
            if (want != null)
            {
                want.Members.Add(v);
                MarkDirty(want, false);
            }
        }

        private MergeGroup GetGroup(int lod, ChunkCoord chunk)
        {
            int cell = math.min(_mergeGroupChunks << math.min(lod - _mergeFromLod, 4), MaxGroupChunks);
            var c = new int2(FloorDiv(chunk.X, cell), FloorDiv(chunk.Z, cell));
            long key = ((long)(lod * 32 + cell) << 52) | ((long)(c.x & 0x3FFFFFF) << 26) | (long)(c.y & 0x3FFFFFF);
            if (_groups.TryGetValue(key, out MergeGroup g))
            {
                return g;
            }

            g = _freeGroups.Count > 0 ? _freeGroups.Pop() : new MergeGroup();
            g.Key = key;
            g.Lod = lod;
            g.Cell = c;
            g.CellChunks = cell;
            if (g.Members.Capacity < cell * cell)
            {
                g.Members.Capacity = cell * cell; // sized for the cell once, not grown member by member
                g.InMesh.Capacity = cell * cell;
            }

            GroupRecordCount = math.max(GroupRecordCount, _groups.Count + 1 + _freeGroups.Count);
            _groups.Add(key, g);
            return g;
        }

        private static int FloorDiv(int a, int b) => a >= 0 ? a / b : (a - b + 1) / b;

        private void MarkDirty(MergeGroup g, bool urgent)
        {
            if (!g.Dirty)
            {
                g.Dirty = true;
                _dirtyGroups.Add(g);
            }

            g.Urgent |= urgent;
            g.ChangedAt = Time.unscaledTime;
        }

        /// <summary>
        /// Rebuilds dirty groups: one at least per frame, more while the budget lasts. Groups that only gained members wait
        /// <see cref="MergeDelaySeconds"/> so a ring of chunks joining costs one rebuild, not one per chunk.
        /// </summary>
        private void BuildGroups(FrameBudget budget)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            BuildDirtyGroups(budget);
            LastMergeMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        private void BuildDirtyGroups(FrameBudget budget)
        {
            float now = Time.unscaledTime;
            int built = 0;
            for (int i = _dirtyGroups.Count - 1; i >= 0; i--)
            {
                if (i >= _dirtyGroups.Count)
                {
                    continue;
                }

                MergeGroup g = _dirtyGroups[i];
                if (!g.Urgent && now - g.ChangedAt < MergeDelaySeconds)
                {
                    continue;
                }

                if (built > 0 && budget.IsExhausted)
                {
                    return;
                }

                _dirtyGroups[i] = _dirtyGroups[_dirtyGroups.Count - 1];
                _dirtyGroups.RemoveAt(_dirtyGroups.Count - 1);
                g.Dirty = false;
                g.Urgent = false;
                Build(g);
                built++;
            }
        }

        private void Build(MergeGroup g)
        {
            // The previous mesh's chunks draw themselves again; the new mesh's chunks are hidden in the same frame.
            for (int i = 0; i < g.InMesh.Count; i++)
            {
                ChunkVisual old = g.InMesh[i];
                old.MeshGroup = null;
                SetHidden(old, false);
                MergedChunkCount--;
            }

            g.InMesh.Clear();
            MergeBuildCount++;
            if (g.Members.Count < 2)
            {
                // A lone chunk gains nothing from a merged copy.
                if (g.Renderer != null)
                {
                    MeshBytes -= g.Bytes;
                    g.Bytes = 0;
                    _groupRenderers.Release(g.Renderer);
                    _toClear.Add(g.Renderer);
                    g.Renderer = null;
                    MergedGroupCount--;
                }

                if (g.Members.Count == 0)
                {
                    _groups.Remove(g.Key);
                    _freeGroups.Push(g);
                }

                return;
            }

            int vertexCount = 0, indexCount = 0;
            for (int i = 0; i < g.Members.Count; i++)
            {
                vertexCount += g.Members[i].MergeVertices.Length;
                indexCount += g.Members[i].MergeIndices.Length;
            }

            _mergeVertices.ResizeUninitialized(vertexCount);
            _mergeIndices.ResizeUninitialized(indexCount);
            _mergeSpans.Clear();

            ChunkGrid grid = _source.Grid;
            float3 origin = grid.SectionOrigin(new ChunkCoord(g.Cell.x * g.CellChunks, g.Cell.y * g.CellChunks), 0);
            float3 min = new float3(float.MaxValue), max = new float3(float.MinValue);
            unsafe
            {
                for (int i = 0; i < g.Members.Count; i++)
                {
                    ChunkVisual m = g.Members[i];
                    float3 offset = grid.SectionOrigin(m.Entry.Chunk, 0) - origin;
                    _mergeSpans.Add(new MergeSpan
                    {
                        Vertices = m.MergeVertices.GetUnsafeReadOnlyPtr(),
                        VertexCount = m.MergeVertices.Length,
                        Indices = m.MergeIndices.GetUnsafeReadOnlyPtr(),
                        IndexCount = m.MergeIndices.Length,
                        Offset = offset,
                    });
                    min = math.min(min, m.MergeMin + offset);
                    max = math.max(max, m.MergeMax + offset);
                }
            }

            // One job for the whole group, completed at once (the copies may change next frame).
            new AppendJob { Spans = _mergeSpans.AsArray(), OutVertices = _mergeVertices.AsArray(), OutIndices = _mergeIndices.AsArray() }.Schedule().Complete();

            // Upload into a hidden pooled renderer, then swap (like sections: a mesh is never rewritten while it is drawn).
            TerrainSectionRenderer next = _groupRenderers.Get();
            int pending = _toClear.LastIndexOf(next);
            if (pending >= 0)
            {
                _toClear.RemoveAt(pending);
            }

            Mesh mesh = next.Mesh;
            mesh.SetVertexBufferParams(vertexCount, _layout);
            mesh.SetVertexBufferData(_mergeVertices.AsArray(), 0, 0, vertexCount, 0, Flags);
            mesh.SetIndexBufferParams(indexCount, IndexFormat.UInt32);
            mesh.SetIndexBufferData(_mergeIndices.AsArray(), 0, 0, indexCount, Flags);
            var bounds = new Bounds((min + max) * 0.5f, max - min);
            mesh.subMeshCount = 1;
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, indexCount) { bounds = bounds, vertexCount = vertexCount }, Flags);
            mesh.bounds = bounds;
            next.Show(new int3(g.Cell.x, g.Lod, g.Cell.y), origin);
            if (g.Renderer != null)
            {
                _groupRenderers.Release(g.Renderer);
                _toClear.Add(g.Renderer);
            }
            else
            {
                MergedGroupCount++;
            }

            g.Renderer = next;
            MeshBytes += (long)vertexCount * _vertexStride + (long)indexCount * 4 - g.Bytes;
            g.Bytes = (long)vertexCount * _vertexStride + (long)indexCount * 4;
            for (int i = 0; i < g.Members.Count; i++)
            {
                ChunkVisual m = g.Members[i];
                if (m.MeshGroup != null)
                {
                    m.MeshGroup.InMesh.Remove(m); // regrouped: the old group's mesh no longer owns it
                    MergedChunkCount--;
                }

                m.MeshGroup = g;
                g.InMesh.Add(m);
                SetHidden(m, true);
                MergedChunkCount++;
            }
        }

        private static void SetHidden(ChunkVisual v, bool hidden)
        {
            for (int i = 0; i < v.Renderers.Count; i++)
            {
                v.Renderers[i].Renderer.forceRenderingOff = hidden;
            }
        }

        /// <summary>Dissolves every group and regroups the chunks (merge settings changed).</summary>
        private void Regroup()
        {
            for (int i = 0; i < _active.Count; i++)
            {
                UpdateMembership(_active[i]);
            }
        }

        private void SetFade(List<TerrainSectionRenderer> renderers, float fade)
        {
            for (int i = 0; i < renderers.Count; i++)
            {
                renderers[i].SetLodFade(fade, _fadeBlock);
            }
        }

        /// <summary>Waits for loads in flight and frees everything.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (ChunkVisual v in _allVisuals)
            {
                foreach (TerrainSectionRenderer r in v.Renderers)
                {
                    r.Destroy();
                }

                foreach (TerrainSectionRenderer r in v.Next)
                {
                    r.Destroy();
                }

                v.Renderers.Clear();
                v.Next.Clear();
                v.Slot = null;
                v.NextSlot = null;
                v.Entry = null;
                v.Group = null;
                v.MeshGroup = null;
                FreeMergeCopy(v);
            }

            foreach (MergeGroup g in _groups.Values)
            {
                g.Renderer?.Destroy();
                g.Renderer = null;
            }

            _groups.Clear();
            _dirtyGroups.Clear();
            _groupRenderers.Dispose();
            _mergeVertices.Dispose();
            _mergeIndices.Dispose();
            _mergeSpans.Dispose();
            if (_scope != null)
            {
                _scope.UntrackContainer(_mergeToken);
            }

            foreach (LoadSlot slot in _allSlots)
            {
                slot.Decode.Complete();
                if (slot.Decoding)
                {
                    Finish(slot);
                }

                slot.Request.Dispose();
                slot.Mesh.Dispose();
                slot.Ok.Dispose();
                if (_scope != null)
                {
                    _scope.UntrackContainer(slot.Token);
                }
            }

            _allSlots.Clear();
            _allVisuals.Clear();
            _slots.Clear();
            _visuals.Clear();
            _draining.Clear();
            _toClear.Clear();
            _active.Clear();
            _renderers.Dispose();
        }

        private ChunkVisual NewVisual()
        {
            var v = new ChunkVisual();
            _allVisuals.Add(v);
            return v;
        }

        private LoadSlot CreateSlot()
        {
            var slot = new LoadSlot();
            if (_scope != null)
            {
                slot.Token = _scope.TrackContainer("Streaming.TerrainLoad", 0);
            }

            _allSlots.Add(slot);
            return slot;
        }

        private void Finish(LoadSlot slot)
        {
            slot.Decode.Complete();
            _source.EndRead(slot.Request);
            slot.Decoding = false;
        }

        private void Upload(ChunkCoord chunk, TerrainChunkMesh data, in TerrainSectionInfo s, List<TerrainSectionRenderer> target, int lod)
        {
            TerrainSectionRenderer r = _renderers.Get();
            int pending = _toClear.LastIndexOf(r);
            if (pending >= 0)
            {
                _toClear.RemoveAt(pending); // reused before its mesh was freed: the upload replaces it anyway
            }

            target.Add(r);
            Mesh mesh = r.Mesh;
            int indexCount = s.IndexCount + s.SkirtIndexCount; // surface, then skirts (T-19)
            mesh.SetVertexBufferParams(s.VertexCount, _layout);
            mesh.SetVertexBufferData(data.Vertices.AsArray(), s.VertexStart, 0, s.VertexCount, 0, Flags);
            if (s.Wide)
            {
                mesh.SetIndexBufferParams(indexCount, IndexFormat.UInt32);
                mesh.SetIndexBufferData(data.Indices32.AsArray(), s.IndexStart, 0, indexCount, Flags);
            }
            else
            {
                mesh.SetIndexBufferParams(indexCount, IndexFormat.UInt16);
                mesh.SetIndexBufferData(data.Indices16.AsArray(), s.IndexStart, 0, indexCount, Flags);
            }

            var bounds = new Bounds((s.BoundsMin + s.BoundsMax) * 0.5f, s.BoundsMax - s.BoundsMin);
            mesh.subMeshCount = 1;
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, indexCount) { bounds = bounds, vertexCount = s.VertexCount }, Flags);
            mesh.bounds = bounds;
            r.Show(new int3(chunk.X, s.SectionY, chunk.Z), _source.Grid.SectionOrigin(chunk, s.SectionY));
            TriangleCount += indexCount / 3;
            _lodTriangles[lod] += indexCount / 3;
            MeshBytes += MeshSize(mesh);
        }

        private long MeshSize(Mesh mesh) =>
            (long)mesh.vertexCount * _vertexStride + (long)mesh.GetIndexCount(0) * (mesh.indexFormat == IndexFormat.UInt32 ? 4 : 2);

        /// <summary>Appends one section of a decoded chunk to a chunk's CPU copy (chunk-local positions, 32-bit indices).</summary>
        [BurstCompile]
        private struct CopySectionJob : IJob
        {
            [ReadOnly] public TerrainChunkMesh Source;
            public TerrainSectionInfo Section;
            public float3 Offset;
            public NativeList<TerrainVertex> Vertices;
            public NativeList<uint> Indices;

            public void Execute()
            {
                uint first = (uint)Vertices.Length;
                for (int i = 0; i < Section.VertexCount; i++)
                {
                    TerrainVertex v = Source.Vertices[Section.VertexStart + i];
                    v.Position += Offset;
                    Vertices.Add(v);
                }

                int count = Section.IndexCount + Section.SkirtIndexCount;
                for (int i = 0; i < count; i++)
                {
                    uint index = Section.Wide ? Source.Indices32[Section.IndexStart + i] : Source.Indices16[Section.IndexStart + i];
                    Indices.Add(first + index);
                }
            }
        }

        /// <summary>One chunk's CPU copy in a group build (read-only pointers into the chunk's lists).</summary>
        private unsafe struct MergeSpan
        {
            [NativeDisableUnsafePtrRestriction] public void* Vertices;
            public int VertexCount;
            [NativeDisableUnsafePtrRestriction] public void* Indices;
            public int IndexCount;
            public float3 Offset;
        }

        /// <summary>Concatenates the chunks' CPU copies into a group mesh, moved into the group's space.</summary>
        [BurstCompile]
        private unsafe struct AppendJob : IJob
        {
            [ReadOnly] public NativeArray<MergeSpan> Spans;
            public NativeArray<TerrainVertex> OutVertices;
            public NativeArray<uint> OutIndices;

            public void Execute()
            {
                int vertex = 0, index = 0;
                for (int s = 0; s < Spans.Length; s++)
                {
                    MergeSpan span = Spans[s];
                    var vertices = (TerrainVertex*)span.Vertices;
                    var indices = (uint*)span.Indices;
                    for (int i = 0; i < span.VertexCount; i++)
                    {
                        TerrainVertex v = vertices[i];
                        v.Position += span.Offset;
                        OutVertices[vertex + i] = v;
                    }

                    for (int i = 0; i < span.IndexCount; i++)
                    {
                        OutIndices[index + i] = (uint)vertex + indices[i];
                    }

                    vertex += span.VertexCount;
                    index += span.IndexCount;
                }
            }
        }

        [BurstCompile]
        private unsafe struct DecodeJob : IJob
        {
            [ReadOnly] public NativeList<byte> Raw;
            public TerrainChunkMesh Mesh;
            public NativeArray<int> Ok;

            public void Execute()
            {
                Ok[0] = Raw.Length > 0 && TerrainBlob.Decode(Raw.GetUnsafeReadOnlyPtr(), Raw.Length, ref Mesh) ? 1 : 0;
            }
        }
    }
}
