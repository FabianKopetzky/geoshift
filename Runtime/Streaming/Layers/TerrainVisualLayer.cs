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
        public SectionRendererPool(Transform parent, Material material, int layer, ShadowCastingMode shadows)
        {
            _pool = new Core.ObjectPool<TerrainSectionRenderer>(
                () => new TerrainSectionRenderer(parent, material, HideFlags.None, layer, shadows),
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
    /// </summary>
    /// <remarks>
    /// Lives in <c>Streaming</c> (not <c>Terrain</c>) because it implements <see cref="IChunkLayer"/>; meshing stays in
    /// <c>Terrain</c> (DECISIONS.md O-1).
    /// </remarks>
    public sealed class TerrainVisualLayer : IChunkLayer
    {
        private const MeshUpdateFlags Flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices |
                                              MeshUpdateFlags.DontNotifyMeshUsers;

        private readonly IChunkSource _source;
        private readonly NativeScope _scope;
        private readonly SectionRendererPool _renderers;
        private readonly Stack<LoadSlot> _slots = new Stack<LoadSlot>(32);
        private readonly Stack<ChunkVisual> _visuals = new Stack<ChunkVisual>(512);
        private readonly List<LoadSlot> _draining = new List<LoadSlot>(16);
        private readonly List<TerrainSectionRenderer> _toClear = new List<TerrainSectionRenderer>(64);
        private readonly List<LoadSlot> _allSlots = new List<LoadSlot>(32);
        private readonly List<ChunkVisual> _allVisuals = new List<ChunkVisual>(512);
        private readonly VertexAttributeDescriptor[] _layout = new VertexAttributeDescriptor[TerrainVertex.AttributeCount];
        private int _uploadsThisFrame;
        private bool _disposed;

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

        /// <summary>A chunk's renderers, plus its load slot until every section is uploaded.</summary>
        private sealed class ChunkVisual
        {
            public readonly List<TerrainSectionRenderer> Renderers = new List<TerrainSectionRenderer>(4);
            public LoadSlot Slot;
            public int Uploaded;
        }

        /// <summary>Creates the layer.</summary>
        /// <param name="source">Where blobs come from.</param>
        /// <param name="parent">Parent of the section renderers (the world's runtime root).</param>
        /// <param name="material">Terrain material.</param>
        /// <param name="layer">GameObject layer of the renderers.</param>
        /// <param name="shadows">Shadow casting of the renderers.</param>
        /// <param name="scope">Optional owner that tracks the layer's native buffers (leak checks).</param>
        public TerrainVisualLayer(IChunkSource source, Transform parent, Material material, int layer = 0, ShadowCastingMode shadows = ShadowCastingMode.On,
            NativeScope scope = null)
        {
            _source = source;
            _scope = scope;
            _renderers = new SectionRendererPool(parent, material, layer, shadows);
            TerrainVertex.FillLayout(_layout);
        }

        /// <inheritdoc/>
        public string Name => "Terrain";

        /// <summary>Section renderers (pool statistics).</summary>
        public SectionRendererPool Renderers => _renderers;

        /// <summary>Triangles currently uploaded.</summary>
        public long TriangleCount { get; private set; }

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
            v.Slot = slot;
            v.Uploaded = 0;
            slot.Ok[0] = 0;
            JobHandle read = _source.BeginRead(slot.Request, entry.Chunk, BakeLayers.Terrain);
            slot.Decode = new DecodeJob { Raw = slot.Request.Raw, Mesh = slot.Mesh, Ok = slot.Ok }.Schedule(read);
            slot.Decoding = true;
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

                Upload(entry.Chunk, v, sections[v.Uploaded]);
                v.Uploaded++;
                _uploadsThisFrame++;
            }

            // The GPU has the meshes; the CPU copy goes back to the pool.
            _slots.Push(v.Slot);
            v.Slot = null;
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
            for (int i = 0; i < v.Renderers.Count; i++)
            {
                TerrainSectionRenderer r = v.Renderers[i];
                TriangleCount -= r.Mesh.GetIndexCount(0) / 3;
                r.Renderer.forceRenderingOff = false;
                _renderers.Release(r);
                _toClear.Add(r);
            }

            v.Renderers.Clear();
            LoadSlot slot = v.Slot;
            v.Slot = null;
            _visuals.Push(v);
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

                v.Renderers.Clear();
                v.Slot = null;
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

        private void Upload(ChunkCoord chunk, ChunkVisual v, in TerrainSectionInfo s)
        {
            TerrainChunkMesh data = v.Slot.Mesh;
            TerrainSectionRenderer r = _renderers.Get();
            int pending = _toClear.LastIndexOf(r);
            if (pending >= 0)
            {
                _toClear.RemoveAt(pending); // reused before its mesh was freed: the upload replaces it anyway
            }

            v.Renderers.Add(r);
            Mesh mesh = r.Mesh;
            mesh.SetVertexBufferParams(s.VertexCount, _layout);
            mesh.SetVertexBufferData(data.Vertices.AsArray(), s.VertexStart, 0, s.VertexCount, 0, Flags);
            if (s.Wide)
            {
                mesh.SetIndexBufferParams(s.IndexCount, IndexFormat.UInt32);
                mesh.SetIndexBufferData(data.Indices32.AsArray(), s.IndexStart, 0, s.IndexCount, Flags);
            }
            else
            {
                mesh.SetIndexBufferParams(s.IndexCount, IndexFormat.UInt16);
                mesh.SetIndexBufferData(data.Indices16.AsArray(), s.IndexStart, 0, s.IndexCount, Flags);
            }

            var bounds = new Bounds((s.BoundsMin + s.BoundsMax) * 0.5f, s.BoundsMax - s.BoundsMin);
            mesh.subMeshCount = 1;
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, s.IndexCount) { bounds = bounds, vertexCount = s.VertexCount }, Flags);
            mesh.bounds = bounds;
            r.Show(new int3(chunk.X, s.SectionY, chunk.Z), _source.Grid.SectionOrigin(chunk, s.SectionY));
            TriangleCount += s.IndexCount / 3;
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
