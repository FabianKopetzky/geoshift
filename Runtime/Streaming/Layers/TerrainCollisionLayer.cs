using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Terrain.Collision;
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
    /// Streams terrain collision (T-18, TC-30, TC-31) within its own radius (<see cref="LayerRadii.TerrainCollision"/>):
    /// reads the chunk's terrain blob, extracts positions in a Burst job, uploads each section into a pooled
    /// positions-only mesh within the frame budget, cooks it with <c>Physics.BakeMesh</c> in a job, and assigns the
    /// cooked mesh to a pooled <see cref="MeshCollider"/> on the main thread within the budget.
    /// </summary>
    /// <remarks>
    /// Cooking runs at load, not at bake: Unity cannot store cooked collision data outside Mesh assets (DECISIONS.md
    /// T18-1). Lives in <c>Streaming</c> because it implements <see cref="IChunkLayer"/> (DECISIONS.md O-1).
    /// </remarks>
    public sealed class TerrainCollisionLayer : IChunkLayer
    {
        private const MeshUpdateFlags Flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices |
                                              MeshUpdateFlags.DontNotifyMeshUsers;

        private readonly IChunkSource _source;
        private readonly NativeScope _scope;
        private readonly Core.ObjectPool<TerrainSectionCollider> _colliders;
        private readonly Dictionary<Collider, TerrainSectionCollider> _byCollider = new Dictionary<Collider, TerrainSectionCollider>(256);
        private readonly Stack<LoadSlot> _slots = new Stack<LoadSlot>(16);
        private readonly Stack<ChunkColliders> _chunks = new Stack<ChunkColliders>(64);
        private readonly List<LoadSlot> _allSlots = new List<LoadSlot>(16);
        private readonly List<ChunkColliders> _allChunks = new List<ChunkColliders>(64);
        private readonly List<LoadSlot> _draining = new List<LoadSlot>(8);
        private readonly List<Cooking> _cookDraining = new List<Cooking>(16);
        private readonly VertexAttributeDescriptor[] _layout = { new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3) };
        private int _workThisFrame;
        private bool _disposed;

        private sealed class LoadSlot
        {
            public readonly ChunkReadRequest Request = new ChunkReadRequest();
            public TerrainChunkMesh Mesh = TerrainChunkMesh.Create(Allocator.Persistent);
            public NativeList<float3> Positions = new NativeList<float3>(4096, Allocator.Persistent);
            public NativeArray<int> Ok = new NativeArray<int>(1, Allocator.Persistent);
            public JobHandle Decode;
            public bool Decoding;
            public System.IntPtr Token;
        }

        private sealed class ChunkColliders
        {
            public readonly List<TerrainSectionCollider> Colliders = new List<TerrainSectionCollider>(4);
            public readonly List<JobHandle> Cooks = new List<JobHandle>(4);
            public readonly List<float3> Origins = new List<float3>(4);
            public readonly List<int> SectionYs = new List<int>(4);
            public LoadSlot Slot;
            public int Uploaded;
            public int Shown;
        }

        private struct Cooking
        {
            public TerrainSectionCollider Collider;
            public JobHandle Job;
        }

        /// <summary>Creates the layer.</summary>
        /// <param name="source">Where blobs come from.</param>
        /// <param name="parent">Parent of the collider objects (the world's runtime root).</param>
        /// <param name="layer">GameObject layer of the colliders (TC-32).</param>
        /// <param name="tag">Tag of the colliders (TC-32); empty or "Untagged" for none.</param>
        /// <param name="scope">Optional owner that tracks the layer's native buffers (leak checks).</param>
        /// <param name="hideFlags">Hide flags of the created objects (the editor's Streaming Preview uses DontSave).</param>
        public TerrainCollisionLayer(IChunkSource source, Transform parent, int layer = 0, string tag = null, NativeScope scope = null, HideFlags hideFlags = HideFlags.None)
        {
            _source = source;
            _scope = scope;
            _colliders = new Core.ObjectPool<TerrainSectionCollider>(() =>
                {
                    var c = new TerrainSectionCollider(parent, layer, tag, hideFlags);
                    _byCollider.Add(c.Collider, c);
                    return c;
                },
                onRelease: c => c.Hide(),
                onDestroy: c => c.Destroy(),
                initialCapacity: 64);
        }

        /// <inheritdoc/>
        public string Name => "Terrain Collision";

        /// <summary>Colliders created so far (active and pooled).</summary>
        public int ColliderCount => _colliders.CountAll;

        /// <summary>Colliders in use.</summary>
        public int ActiveColliderCount => _colliders.CountActive;

        /// <summary>Main-thread milliseconds spent in this layer's activation steps during the last streamer tick.</summary>
        public double LastActivateMilliseconds { get; private set; }

        /// <inheritdoc/>
        public float GetRadius(in LayerRadii radii) => radii.TerrainCollision;

        /// <inheritdoc/>
        public bool HasData(ChunkCoord chunk) => _source.HasChunk(chunk, BakeLayers.Terrain);

        /// <summary>
        /// Terrain LOD the colliders are built from (T-18 option, T-19): 0 (default) matches the visible surface near
        /// the player; 1 halves the triangle count and cooking time at about one voxel of error. Falls back to LOD0 for
        /// chunks baked without that level. Applies to chunks loaded after the change.
        /// </summary>
        public int Lod { get; set; }

        /// <summary>Finds the collision section of a collider (surface lookup, TC-32).</summary>
        public bool TryGetSection(Collider collider, out TerrainSectionCollider section)
        {
            section = null;
            return collider != null && _byCollider.TryGetValue(collider, out section);
        }

        /// <summary>Creates colliders, chunk records and load buffers up front (RT-17).</summary>
        public void Prewarm(int colliders, int chunks, int loadSlots)
        {
            _colliders.Prewarm(colliders);
            while (_chunks.Count < chunks)
            {
                _chunks.Push(NewChunk());
            }

            while (_slots.Count < loadSlots)
            {
                _slots.Push(CreateSlot());
            }
        }

        /// <inheritdoc/>
        public void BeginFrame()
        {
            _workThisFrame = 0;
            LastActivateMilliseconds = 0;
            for (int i = _draining.Count - 1; i >= 0; i--)
            {
                LoadSlot slot = _draining[i];
                if (slot.Decode.IsCompleted)
                {
                    Finish(slot);
                    _draining.RemoveAt(i);
                    _slots.Push(slot);
                }
            }

            for (int i = _cookDraining.Count - 1; i >= 0; i--)
            {
                Cooking c = _cookDraining[i];
                if (c.Job.IsCompleted)
                {
                    c.Job.Complete();
                    _cookDraining.RemoveAt(i);
                    _colliders.Release(c.Collider);
                }
            }
        }

        /// <inheritdoc/>
        public void EndFrame(FrameBudget budget)
        {
        }

        /// <inheritdoc/>
        public void Load(ChunkEntry entry)
        {
            ChunkColliders c = _chunks.Count > 0 ? _chunks.Pop() : NewChunk();
            LoadSlot slot = _slots.Count > 0 ? _slots.Pop() : CreateSlot();
            entry.LayerData = c;
            c.Slot = slot;
            c.Uploaded = 0;
            c.Shown = 0;
            slot.Ok[0] = 0;
            int lod = Lod > 0 && _source.HasChunk(entry.Chunk, BakeLayers.TerrainLod(Lod)) ? Lod : 0;
            JobHandle read = _source.BeginRead(slot.Request, entry.Chunk, BakeLayers.TerrainLod(lod));
            slot.Decode = new DecodeJob { Raw = slot.Request.Raw, Mesh = slot.Mesh, Positions = slot.Positions, Ok = slot.Ok }.Schedule(read);
            slot.Decoding = true;
        }

        /// <inheritdoc/>
        public bool PollLoaded(ChunkEntry entry, out bool failed)
        {
            LoadSlot slot = ((ChunkColliders)entry.LayerData).Slot;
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
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                var c = (ChunkColliders)entry.LayerData;
                NativeList<TerrainSectionInfo> sections = c.Slot != null ? c.Slot.Mesh.Sections : default;

                // 1. Upload each section and start cooking it on a worker thread.
                bool scheduled = false;
                while (c.Slot != null && c.Uploaded < sections.Length)
                {
                    if (_workThisFrame > 0 && budget.IsExhausted)
                    {
                        Flush(scheduled);
                        return false;
                    }

                    Upload(entry.Chunk, c, sections[c.Uploaded]);
                    c.Uploaded++;
                    _workThisFrame++;
                    scheduled = true;
                }

                Flush(scheduled);
                if (c.Slot != null)
                {
                    // The CPU copy is no longer needed: the meshes and material tables hold the data now.
                    _slots.Push(c.Slot);
                    c.Slot = null;
                }

                // 2. Assign cooked meshes (cheap: no cooking on the main thread).
                while (c.Shown < c.Uploaded)
                {
                    if (!c.Cooks[c.Shown].IsCompleted || (_workThisFrame > 0 && budget.IsExhausted))
                    {
                        return false;
                    }

                    c.Cooks[c.Shown].Complete();
                    c.Colliders[c.Shown].Show(new int3(entry.Chunk.X, c.SectionYs[c.Shown], entry.Chunk.Z), c.Origins[c.Shown]);
                    c.Shown++;
                    _workThisFrame++;
                }

                return true;
            }
            finally
            {
                LastActivateMilliseconds += (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            }
        }

        /// <inheritdoc/>
        public void Deactivate(ChunkEntry entry)
        {
            if (entry.LayerData is ChunkColliders c)
            {
                for (int i = 0; i < c.Shown; i++)
                {
                    c.Colliders[i].GameObject.SetActive(false);
                }
            }
        }

        /// <inheritdoc/>
        public void Release(ChunkEntry entry)
        {
            if (!(entry.LayerData is ChunkColliders c))
            {
                return;
            }

            entry.LayerData = null;
            for (int i = 0; i < c.Colliders.Count; i++)
            {
                if (i >= c.Shown && !c.Cooks[i].IsCompleted)
                {
                    _cookDraining.Add(new Cooking { Collider = c.Colliders[i], Job = c.Cooks[i] }); // never block on a cook
                }
                else
                {
                    c.Cooks[i].Complete();
                    _colliders.Release(c.Colliders[i]);
                }
            }

            c.Colliders.Clear();
            c.Cooks.Clear();
            c.Origins.Clear();
            c.SectionYs.Clear();
            LoadSlot slot = c.Slot;
            c.Slot = null;
            _chunks.Push(c);
            if (slot == null)
            {
                return;
            }

            if (slot.Decoding)
            {
                _source.Cancel(slot.Request);
                _draining.Add(slot);
                return;
            }

            _slots.Push(slot);
        }

        /// <summary>Waits for loads and cooks in flight and frees everything.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (ChunkColliders c in _allChunks)
            {
                for (int i = 0; i < c.Colliders.Count; i++)
                {
                    c.Cooks[i].Complete();
                    c.Colliders[i].Destroy();
                }

                c.Colliders.Clear();
                c.Cooks.Clear();
                c.Slot = null;
            }

            foreach (Cooking cooking in _cookDraining)
            {
                cooking.Job.Complete();
                cooking.Collider.Destroy();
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
                slot.Positions.Dispose();
                slot.Ok.Dispose();
                if (_scope != null)
                {
                    _scope.UntrackContainer(slot.Token);
                }
            }

            _allSlots.Clear();
            _allChunks.Clear();
            _slots.Clear();
            _chunks.Clear();
            _draining.Clear();
            _cookDraining.Clear();
            _byCollider.Clear();
            _colliders.Dispose();
        }

        private static void Flush(bool scheduled)
        {
            if (scheduled)
            {
                JobHandle.ScheduleBatchedJobs();
            }
        }

        private ChunkColliders NewChunk()
        {
            var c = new ChunkColliders();
            _allChunks.Add(c);
            return c;
        }

        private LoadSlot CreateSlot()
        {
            var slot = new LoadSlot();
            if (_scope != null)
            {
                slot.Token = _scope.TrackContainer("Streaming.TerrainCollisionLoad", 0);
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

        private void Upload(ChunkCoord chunk, ChunkColliders c, in TerrainSectionInfo s)
        {
            LoadSlot slot = c.Slot;
            TerrainSectionCollider collider = _colliders.Get();
            Mesh mesh = collider.Mesh;
            mesh.SetVertexBufferParams(s.VertexCount, _layout);
            mesh.SetVertexBufferData(slot.Positions.AsArray(), s.VertexStart, 0, s.VertexCount, 0, Flags);
            if (s.Wide)
            {
                mesh.SetIndexBufferParams(s.IndexCount, IndexFormat.UInt32);
                mesh.SetIndexBufferData(slot.Mesh.Indices32.AsArray(), s.IndexStart, 0, s.IndexCount, Flags);
            }
            else
            {
                mesh.SetIndexBufferParams(s.IndexCount, IndexFormat.UInt16);
                mesh.SetIndexBufferData(slot.Mesh.Indices16.AsArray(), s.IndexStart, 0, s.IndexCount, Flags);
            }

            var bounds = new Bounds((s.BoundsMin + s.BoundsMax) * 0.5f, s.BoundsMax - s.BoundsMin);
            mesh.subMeshCount = 1;
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, s.IndexCount) { bounds = bounds, vertexCount = s.VertexCount }, Flags);
            mesh.bounds = bounds;

            int triangles = s.IndexCount / 3;
            collider.TriangleMaterials.ResizeUninitialized(triangles);
            NativeArray<byte>.Copy(slot.Mesh.TriangleMaterials.AsArray(), s.TriangleStart, collider.TriangleMaterials.AsArray(), 0, triangles);

            c.Colliders.Add(collider);
            c.Origins.Add(_source.Grid.SectionOrigin(chunk, s.SectionY));
            c.SectionYs.Add(s.SectionY);
            c.Cooks.Add(new CookJob { Mesh = mesh.GetEntityId() }.Schedule());
        }

        /// <summary>Cooks a collision mesh on a worker thread (job-safe <c>Physics.BakeMesh</c>).</summary>
        private struct CookJob : IJob
        {
            public EntityId Mesh;

            public void Execute() => Physics.BakeMesh(Mesh, false, TerrainSectionCollider.CookingOptions);
        }

        [BurstCompile]
        private unsafe struct DecodeJob : IJob
        {
            [ReadOnly] public NativeList<byte> Raw;
            public TerrainChunkMesh Mesh;
            public NativeList<float3> Positions;
            public NativeArray<int> Ok;

            public void Execute()
            {
                Positions.Clear();
                if (Raw.Length == 0 || !TerrainBlob.Decode(Raw.GetUnsafeReadOnlyPtr(), Raw.Length, ref Mesh))
                {
                    Ok[0] = 0;
                    return;
                }

                Positions.ResizeUninitialized(Mesh.Vertices.Length);
                for (int i = 0; i < Mesh.Vertices.Length; i++)
                {
                    Positions[i] = Mesh.Vertices[i].Position;
                }

                Ok[0] = 1;
            }
        }
    }
}
