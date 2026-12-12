using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Instancing;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>
    /// Streams the visuals of placed objects (T-29, PO-05, PO-07): Instanced objects through an
    /// <see cref="InstanceBatchRenderer"/> (LODs and cull distances per prototype), objects spanning chunks through the
    /// reference-counted <see cref="ObjectInstanceTable"/>, and each chunk's merged meshes through pooled standard
    /// renderers. Loads within the terrain's visual radius; GameObject-mode records are left to T-30.
    /// </summary>
    /// <remarks>Allocation free after warm-up: load slots, chunk records, merged renderers and their meshes are pooled.</remarks>
    public sealed class ObjectLayer : IChunkLayer
    {
        private const MeshUpdateFlags UploadFlags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers;

        private readonly IChunkSource _source;
        private readonly ObjectRenderSet _set;
        private readonly NativeScope _scope;
        private readonly Transform _parent;
        private readonly HideFlags _hideFlags;
        private readonly ObjectInstanceTable _shared;
        private readonly Stack<LoadSlot> _slots = new Stack<LoadSlot>(16);
        private readonly List<LoadSlot> _allSlots = new List<LoadSlot>(16);
        private readonly List<LoadSlot> _draining = new List<LoadSlot>(8);
        private readonly Stack<ChunkObjects> _records = new Stack<ChunkObjects>(128);
        private readonly Stack<MergedRenderer> _freeRenderers = new Stack<MergedRenderer>(64);
        private readonly List<MergedRenderer> _allRenderers = new List<MergedRenderer>(64);
        private readonly VertexAttributeDescriptor[] _layout =
        {
            new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
            new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2),
        };
        private int _activeChunks;
        private bool _disposed;

        private sealed class LoadSlot
        {
            public readonly ChunkReadRequest Request = new ChunkReadRequest();
            public NativeList<InstanceCullData> Cull = new NativeList<InstanceCullData>(256, Allocator.Persistent);
            public NativeList<PackedMatrix> Matrices = new NativeList<PackedMatrix>(256, Allocator.Persistent);
            public NativeList<float4> Tints = new NativeList<float4>(256, Allocator.Persistent);
            public NativeList<SharedItem> Shared = new NativeList<SharedItem>(16, Allocator.Persistent);
            public NativeArray<int> Ok = new NativeArray<int>(1, Allocator.Persistent);
            public JobHandle Job;
            public bool Busy;
            public IntPtr Token;
        }

        private sealed class ChunkObjects
        {
            public readonly List<ulong> SharedKeys = new List<ulong>(8);
            public readonly List<MergedRenderer> Merged = new List<MergedRenderer>(4);
            public LoadSlot Slot;
            public int Allocation = -1;
            public int Stage;
            public int Section;
        }

        private sealed class MergedRenderer
        {
            public GameObject GameObject;
            public MeshRenderer Renderer;
            public Mesh Mesh;
        }

        private struct SharedItem
        {
            public ulong Key;
            public InstanceCullData Cull;
            public PackedMatrix Matrix;
        }

        /// <summary>Creates the layer.</summary>
        /// <param name="source">Where blobs come from.</param>
        /// <param name="set">Draw groups of the world's prototypes (built by the caller, who owns it and its renderer).</param>
        /// <param name="parent">Parent of the merged renderers (the world's runtime root).</param>
        /// <param name="scope">Optional owner that tracks native buffers.</param>
        /// <param name="hideFlags">Hide flags of created objects.</param>
        public ObjectLayer(IChunkSource source, ObjectRenderSet set, Transform parent, NativeScope scope = null, HideFlags hideFlags = HideFlags.None)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _set = set ?? throw new ArgumentNullException(nameof(set));
            _parent = parent;
            _scope = scope;
            _hideFlags = hideFlags;
            _shared = new ObjectInstanceTable(set.Renderer, scope);
        }

        /// <inheritdoc/>
        public string Name => "Objects";

        /// <summary>The draw groups.</summary>
        public ObjectRenderSet RenderSet => _set;

        /// <summary>The renderer of instanced objects.</summary>
        public InstanceBatchRenderer Renderer => _set.Renderer;

        /// <summary>Objects spanning several chunks that are currently drawn.</summary>
        public ObjectInstanceTable SharedObjects => _shared;

        /// <summary>Chunks whose objects are shown.</summary>
        public int ActiveChunkCount => _activeChunks;

        /// <summary>Instanced objects in the renderer (shared ones count once).</summary>
        public int ResidentInstances => _set.Renderer.InstanceCount;

        /// <summary>Merged renderers in use.</summary>
        public int ActiveMergedRenderers { get; private set; }

        /// <summary>Merged renderers created so far.</summary>
        public int MergedRendererCount => _allRenderers.Count;

        /// <inheritdoc/>
        public float GetRadius(in LayerRadii radii) => radii.TerrainVisual;

        /// <inheritdoc/>
        public bool HasData(ChunkCoord chunk) => _source.HasChunk(chunk, BakeLayers.Objects);

        /// <summary>Creates chunk records, load slots and merged renderers up front.</summary>
        public void Prewarm(int chunks, int loadSlots, int mergedRenderers)
        {
            while (_records.Count < chunks)
            {
                _records.Push(new ChunkObjects());
            }

            while (_slots.Count < loadSlots)
            {
                _slots.Push(CreateSlot());
            }

            while (_freeRenderers.Count < mergedRenderers)
            {
                _freeRenderers.Push(CreateRenderer());
            }
        }

        /// <inheritdoc/>
        public void BeginFrame()
        {
            _set.Renderer.Update();
            for (int i = _draining.Count - 1; i >= 0; i--)
            {
                LoadSlot slot = _draining[i];
                if (!slot.Job.IsCompleted)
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
            ChunkObjects c = _records.Count > 0 ? _records.Pop() : new ChunkObjects();
            c.Allocation = -1;
            c.Stage = 0;
            c.Section = 0;
            c.Slot = _slots.Count > 0 ? _slots.Pop() : CreateSlot();
            entry.LayerData = c;
            LoadSlot slot = c.Slot;
            JobHandle read = _source.BeginRead(slot.Request, entry.Chunk, BakeLayers.Objects);
            slot.Job = new DecodeJob
            {
                Raw = slot.Request.Raw, GroupOf = _set.GroupOf, Cull = slot.Cull, Matrices = slot.Matrices, Tints = slot.Tints, Shared = slot.Shared, Ok = slot.Ok,
            }.Schedule(read);
            slot.Busy = true;
        }

        /// <inheritdoc/>
        public bool PollLoaded(ChunkEntry entry, out bool failed)
        {
            var c = (ChunkObjects)entry.LayerData;
            failed = false;
            if (!c.Slot.Job.IsCompleted)
            {
                return false;
            }

            Finish(c.Slot);
            failed = c.Slot.Request.Status != ChunkReadStatus.Ready || c.Slot.Ok[0] == 0;
            return true;
        }

        /// <inheritdoc/>
        public bool Activate(ChunkEntry entry, FrameBudget budget)
        {
            var c = (ChunkObjects)entry.LayerData;
            LoadSlot slot = c.Slot;
            if (c.Stage == 0)
            {
                int count = slot.Cull.Length;
                if (count > 0)
                {
                    c.Allocation = _set.Renderer.Allocate(count);
                    _set.Renderer.Write(c.Allocation, slot.Cull.AsArray(), slot.Matrices.AsArray(), slot.Tints.AsArray());
                }

                for (int i = 0; i < slot.Shared.Length; i++)
                {
                    SharedItem item = slot.Shared[i];
                    _shared.Acquire(item.Key, item.Cull, item.Matrix, new float4(1f, 1f, 1f, 0f));
                    c.SharedKeys.Add(item.Key);
                }

                c.Stage = 1;
                _activeChunks++;
                if (_scope != null)
                {
                    _scope.UpdateContainer(slot.Token, SlotBytes(slot));
                }
            }

            if (ObjectBlob.TryRead(slot.Request.Raw.AsArray(), out ObjectBlobHeader header, out _, out NativeArray<ObjectSection> sections,
                    out NativeArray<ObjectVertex> vertices, out NativeArray<uint> indices))
            {
                int first = c.Section;
                while (c.Section < sections.Length)
                {
                    if (c.Section > first && budget != null && budget.IsExhausted)
                    {
                        return false;
                    }

                    ShowSection(c, header.Origin, sections[c.Section], vertices, indices);
                    c.Section++;
                }
            }

            _slots.Push(slot);
            c.Slot = null;
            return true;
        }

        /// <inheritdoc/>
        public void Deactivate(ChunkEntry entry)
        {
        }

        /// <inheritdoc/>
        public void Release(ChunkEntry entry)
        {
            if (!(entry.LayerData is ChunkObjects c))
            {
                return;
            }

            entry.LayerData = null;
            if (c.Stage > 0)
            {
                _activeChunks--;
            }

            if (c.Allocation >= 0)
            {
                _set.Renderer.Free(c.Allocation);
                c.Allocation = -1;
            }

            for (int i = 0; i < c.SharedKeys.Count; i++)
            {
                _shared.Release(c.SharedKeys[i]);
            }

            c.SharedKeys.Clear();
            for (int i = 0; i < c.Merged.Count; i++)
            {
                MergedRenderer r = c.Merged[i];
                r.GameObject.SetActive(false);
                _freeRenderers.Push(r);
                ActiveMergedRenderers--;
            }

            c.Merged.Clear();
            if (c.Slot != null)
            {
                if (c.Slot.Busy)
                {
                    _source.Cancel(c.Slot.Request);
                    _draining.Add(c.Slot);
                }
                else
                {
                    _slots.Push(c.Slot);
                }

                c.Slot = null;
            }

            c.Stage = 0;
            _records.Push(c);
        }

        /// <inheritdoc/>
        public void EndFrame(FrameBudget budget) => _shared.Flush();

        /// <summary>Waits for loads in flight and frees everything except the render set and its renderer.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _shared.Dispose();
            foreach (LoadSlot slot in _allSlots)
            {
                slot.Job.Complete();
                if (slot.Busy)
                {
                    Finish(slot);
                }

                slot.Request.Dispose();
                slot.Cull.Dispose();
                slot.Matrices.Dispose();
                slot.Tints.Dispose();
                slot.Shared.Dispose();
                slot.Ok.Dispose();
                if (_scope != null)
                {
                    _scope.UntrackContainer(slot.Token);
                }
            }

            _allSlots.Clear();
            _slots.Clear();
            _draining.Clear();
            foreach (MergedRenderer r in _allRenderers)
            {
                DestroyObject(r.Mesh);
                DestroyObject(r.GameObject);
            }

            _allRenderers.Clear();
            _freeRenderers.Clear();
        }

        private void ShowSection(ChunkObjects c, float3 origin, in ObjectSection section, NativeArray<ObjectVertex> vertices, NativeArray<uint> indices)
        {
            IReadOnlyList<Material> materials = _set.Registry != null ? _set.Registry.MergedMaterials : null;
            Material material = materials != null && (uint)section.Material < (uint)materials.Count ? materials[section.Material] : null;
            if (material == null || section.VertexCount == 0 || section.IndexCount == 0)
            {
                return;
            }

            MergedRenderer r = _freeRenderers.Count > 0 ? _freeRenderers.Pop() : CreateRenderer();
            Mesh mesh = r.Mesh;
            mesh.SetVertexBufferParams(section.VertexCount, _layout);
            mesh.SetVertexBufferData(vertices, section.VertexStart, 0, section.VertexCount, 0, UploadFlags);
            mesh.SetIndexBufferParams(section.IndexCount, IndexFormat.UInt32);
            mesh.SetIndexBufferData(indices, section.IndexStart, 0, section.IndexCount, UploadFlags);
            var bounds = new Bounds((section.BoundsMin + section.BoundsMax) * 0.5f, section.BoundsMax - section.BoundsMin);
            mesh.subMeshCount = 1;
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, section.IndexCount) { bounds = bounds, vertexCount = section.VertexCount }, UploadFlags);
            mesh.bounds = bounds;
            r.GameObject.transform.SetPositionAndRotation(origin, Quaternion.identity);
            r.GameObject.layer = section.Layer;
            r.Renderer.sharedMaterial = material;
            r.Renderer.shadowCastingMode = (ShadowCastingMode)section.Shadows;
            r.Renderer.receiveShadows = section.ReceiveShadows != 0;
            r.GameObject.SetActive(true);
            c.Merged.Add(r);
            ActiveMergedRenderers++;
        }

        private MergedRenderer CreateRenderer()
        {
            var go = new GameObject("LPW Merged Objects") { hideFlags = _hideFlags };
            go.SetActive(false);
            if (_parent != null)
            {
                go.transform.SetParent(_parent, false);
            }

            var mesh = new Mesh { name = "LPW Merged Objects", hideFlags = HideFlags.DontSave };
            mesh.MarkDynamic();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = new MergedRenderer { GameObject = go, Renderer = go.AddComponent<MeshRenderer>(), Mesh = mesh };
            _allRenderers.Add(r);
            return r;
        }

        private LoadSlot CreateSlot()
        {
            var slot = new LoadSlot();
            if (_scope != null)
            {
                slot.Token = _scope.TrackContainer("Objects.Load", SlotBytes(slot));
            }

            _allSlots.Add(slot);
            return slot;
        }

        private static long SlotBytes(LoadSlot slot) => (long)slot.Cull.Capacity * (32 + PackedMatrix.Size + 16) + (long)slot.Shared.Capacity * 96;

        private void Finish(LoadSlot slot)
        {
            slot.Job.Complete();
            if (slot.Busy)
            {
                _source.EndRead(slot.Request);
                slot.Busy = false;
            }
        }

        private static void DestroyObject(UnityEngine.Object obj)
        {
            if (obj == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(obj);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(obj);
            }
        }

        [BurstCompile]
        private struct DecodeJob : IJob
        {
            [ReadOnly] public NativeList<byte> Raw;
            [ReadOnly] public NativeArray<int> GroupOf;
            public NativeList<InstanceCullData> Cull;
            public NativeList<PackedMatrix> Matrices;
            public NativeList<float4> Tints;
            public NativeList<SharedItem> Shared;
            public NativeArray<int> Ok;

            public void Execute()
            {
                Cull.Clear();
                Matrices.Clear();
                Tints.Clear();
                Shared.Clear();
                Ok[0] = 0;
                if (Raw.Length == 0 || !ObjectBlob.TryRead(Raw.AsArray(), out _, out NativeArray<ObjectInstanceData> instances, out _, out _, out _))
                {
                    return;
                }

                for (int i = 0; i < instances.Length; i++)
                {
                    ObjectInstanceData inst = instances[i];
                    if (inst.Mode != (byte)ObjectBatchMode.Instanced || (uint)inst.Prototype >= (uint)GroupOf.Length)
                    {
                        continue;
                    }

                    int group = GroupOf[inst.Prototype];
                    if (group < 0)
                    {
                        continue;
                    }

                    PackedMatrix m = inst.Matrix;
                    var cull = new InstanceCullData
                    {
                        Center = inst.Center,
                        Radius = inst.Radius,
                        Scale = math.max(math.length(m.C0), math.max(math.length(m.C1), math.length(m.C2))),
                        Group = group,
                        Hash = 0u, // objects are never thinned by the density scale
                    };
                    if (inst.IsShared)
                    {
                        Shared.Add(new SharedItem { Key = inst.Key, Cull = cull, Matrix = m });
                        continue;
                    }

                    Cull.Add(cull);
                    Matrices.Add(m);
                    Tints.Add(new float4(1f, 1f, 1f, 0f));
                }

                Ok[0] = 1;
            }
        }
    }
}
