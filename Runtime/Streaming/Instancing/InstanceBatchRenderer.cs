using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Streaming.Instancing
{
    /// <summary>
    /// Draws large numbers of mesh instances through one <see cref="BatchRendererGroup"/> (T-24, FO-31): shared by foliage
    /// and, later, placed objects. Owners register draw groups (meshes, materials, LODs, render settings), allocate
    /// instance ranges and write instance data; every camera and shadow view then culls them in Burst jobs (page frustum
    /// and distance tests, per-instance frustum, draw distance, density thinning and LOD selection) and emits one draw
    /// command per group, LOD and part that has visible instances.
    /// </summary>
    /// <remarks>
    /// <para>All instances live in one GPU buffer and one batch, so draw calls scale with groups × LODs, not with chunks
    /// or instances (FO-32). Instances are stored in pages of <see cref="PageSize"/>; an allocation is a list of pages.
    /// The buffer doubles when full and is rebuilt from the CPU copy (DECISIONS.md T24-2).</para>
    /// <para>GPU data per instance: <c>unity_ObjectToWorld</c> (48 bytes) and <c>_LPWInstanceTint</c> (16 bytes). The
    /// shader derives normals from the object-to-world matrix, so no inverse matrix is stored.</para>
    /// <para>Floating origin (T-43): instance data and culling stay in absolute world coordinates; the GPU copy of the
    /// matrices is relative to <see cref="Origin"/> (Unity space), converted when uploading, and <see cref="Rebase"/>
    /// re-uploads it after a shift. Any DOTS-instanced shader works unchanged.</para>
    /// </remarks>
    public sealed unsafe class InstanceBatchRenderer : IDisposable
    {
        /// <summary>Instances per page.</summary>
        public const int PageSize = 512;

        /// <summary>
        /// The world's floating origin (T-43), or null. Instances are written in world coordinates; the GPU draws them
        /// relative to the origin. Call <see cref="Rebase"/> after the origin moved.
        /// </summary>
        public OriginFrame Origin { get; set; }

        /// <summary>Most LOD levels of a draw group.</summary>
        public const int MaxLods = 8;

        private const int HeaderBytes = 64;
        private const int GpuBytesPerInstance = PackedMatrix.Size + 16;

        private static readonly int ObjectToWorldId = Shader.PropertyToID("unity_ObjectToWorld");
        private static readonly int InstanceTintId = Shader.PropertyToID("_LPWInstanceTint");
        private static readonly int ShArId = Shader.PropertyToID("_LPW_SHAr");
        private static readonly int ShAgId = Shader.PropertyToID("_LPW_SHAg");
        private static readonly int ShAbId = Shader.PropertyToID("_LPW_SHAb");
        private static readonly int ShBrId = Shader.PropertyToID("_LPW_SHBr");
        private static readonly int ShBgId = Shader.PropertyToID("_LPW_SHBg");
        private static readonly int ShBbId = Shader.PropertyToID("_LPW_SHBb");
        private static readonly int ShCId = Shader.PropertyToID("_LPW_SHC");

        private readonly NativeScope _scope;
        private readonly BatchRendererGroup _brg;
        private readonly List<Allocation> _allocations = new List<Allocation>(256);
        private readonly Stack<int> _freeAllocations = new Stack<int>(256);
        private readonly List<GroupState> _groups = new List<GroupState>(64);
        private readonly Dictionary<Mesh, BatchMeshID> _meshes = new Dictionary<Mesh, BatchMeshID>();
        private readonly Dictionary<Material, BatchMaterialID> _materials = new Dictionary<Material, BatchMaterialID>();
        private readonly List<BatchFilterSettings> _classList = new List<BatchFilterSettings>(8);
        private readonly List<int> _runStarts = new List<int>(64);
        private readonly List<int> _changedPages = new List<int>(64);
        private GraphicsBuffer _gpu;
        private BatchID _batch;
        private int _capacity;
        private NativeArray<PackedMatrix> _matrices;
        private NativeArray<float4> _tints;
        private NativeArray<InstanceCullData> _cull;
        private NativeArray<PageInfo> _pages;
        private NativeList<int> _freePages;
        private NativeArray<int> _stats;
        private NativeArray<GroupStatic> _groupStatic;
        private NativeArray<int2> _keyParts;
        private readonly List<IndirectSlot> _indirect = new List<IndirectSlot>(4);
        private int _indirectFrame = -1;
        private int _indirectCursor;
        private NativeArray<int> _dummyInts;
        private NativeArray<GraphicsBuffer.IndirectDrawIndexedArgs> _dummyArgs;
        private NativeArray<PartIds> _parts;
        private NativeArray<int> _keyOrder;
        private NativeArray<int> _groupClass;
        private NativeArray<BatchFilterSettings> _classes;
        private JobHandle _cullHandle;
        private IntPtr _token;
        private SphericalHarmonicsL2 _lastProbe;
        private bool _probeSet;
        private bool _groupsDirty = true;
        private bool _disposed;
        private float3 _gpuOffset;
        private long _cullTicks, _finishTicks;
        private int _cullFrame = -1;

        private sealed class Allocation
        {
            public readonly List<int> Pages = new List<int>(8);
            public int Count;
            public bool Live;
        }

        private sealed class GroupState
        {
            public InstanceGroupDesc Desc;
            public readonly List<PartIds>[] Lods = new List<PartIds>[MaxLods];
            public int LodCount;
            public float DistanceScale = 1f;
        }

        private struct PageInfo
        {
            public float3 Min;
            public int Count;
            public float3 Max;
            public int Reserved;
        }

        private struct PartIds
        {
            public BatchMeshID Mesh;
            public BatchMaterialID Material;
            public int SubMesh;
            public uint IndexCount; // indirect draws (T-43) need the submesh range themselves
            public uint IndexStart;
            public int BaseVertex;
            public MeshTopology Topology;
        }

        /// <summary>
        /// Buffers of one culling pass for indirect draws (T-43, NF-P02): the visible instance indices and one set of
        /// indexed draw arguments per command, written by the culling job and uploaded when culling finished. Each pass of a
        /// frame has its own slot, so no pass overwrites data another pass of the same frame still draws from.
        /// </summary>
        private sealed class IndirectSlot
        {
            public GraphicsBuffer Visible;
            public GraphicsBuffer Args;
            public NativeArray<int> VisibleCpu;
            public NativeArray<GraphicsBuffer.IndirectDrawIndexedArgs> ArgsCpu;
            public NativeArray<int> Counts;
            public JobHandle Job;

            // Culling scratch kept with the slot (T-43, NF-P01): two instance-sized arrays per pass were 8 MB of TempJob
            // allocations per pass and frame on the reference world.
            public NativeArray<int> ScratchVisible;
            public NativeArray<int> ScratchKeys;
            public NativeArray<int> ScratchPageCounts;
            public NativeArray<GroupCull> ScratchGroups;

            public void DisposeScratch()
            {
                if (ScratchVisible.IsCreated)
                {
                    ScratchVisible.Dispose();
                }

                if (ScratchKeys.IsCreated)
                {
                    ScratchKeys.Dispose();
                }

                if (ScratchPageCounts.IsCreated)
                {
                    ScratchPageCounts.Dispose();
                }

                if (ScratchGroups.IsCreated)
                {
                    ScratchGroups.Dispose();
                }
            }
        }

        private static void EnsureLength<T>(ref NativeArray<T> array, int length) where T : struct
        {
            if (array.IsCreated && array.Length >= length)
            {
                return;
            }

            if (array.IsCreated)
            {
                array.Dispose();
            }

            array = new NativeArray<T>(length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        }

        private struct GroupStatic
        {
            public float DrawDistance;
            public float LodSize;
            public int LodCount;
            public int Layer;
            public int Shadows; // ShadowCastingMode
            public float4 SwitchLo; // metres, or negative screen heights
            public float4 SwitchHi;
        }

        private struct GroupCull
        {
            public float DrawDistanceSq;
            public int LodCount;
            public int Enabled;
            public int Reserved;
            public float4 SwitchSqLo;
            public float4 SwitchSqHi;
        }

        /// <summary>Creates the renderer with room for <paramref name="initialCapacity"/> instances (grows as needed).</summary>
        /// <param name="initialCapacity">Instances the GPU buffer holds before it first grows.</param>
        /// <param name="scope">Optional owner that tracks the native memory (leak checks).</param>
        public InstanceBatchRenderer(int initialCapacity = 65536, NativeScope scope = null)
        {
            _scope = scope;
            Supported = SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null && BatchRendererGroup.BufferTarget == BatchBufferTarget.RawBuffer;
            _capacity = math.max(PageSize, (initialCapacity + PageSize - 1) / PageSize * PageSize);
            _matrices = new NativeArray<PackedMatrix>(_capacity, Allocator.Persistent);
            _tints = new NativeArray<float4>(_capacity, Allocator.Persistent);
            _cull = new NativeArray<InstanceCullData>(_capacity, Allocator.Persistent);
            _pages = new NativeArray<PageInfo>(_capacity / PageSize, Allocator.Persistent);
            _freePages = new NativeList<int>(_capacity / PageSize, Allocator.Persistent);
            for (int p = _pages.Length - 1; p >= 0; p--)
            {
                _freePages.Add(p);
            }

            _stats = new NativeArray<int>(4, Allocator.Persistent);
            if (_scope != null)
            {
                _token = _scope.TrackContainer("Instancing.Instances", CpuBytes);
            }

            if (!Supported)
            {
                return;
            }

            _brg = new BatchRendererGroup(new BatchRendererGroupCreateInfo
            {
                cullingCallback = OnPerformCulling, finishedCullingCallback = OnFinishedCulling, userContext = IntPtr.Zero,
            });
            IndirectDraws = SystemInfo.supportsIndirectArgumentsBuffer;
            _dummyInts = new NativeArray<int>(2, Allocator.Persistent);
            _dummyArgs = new NativeArray<GraphicsBuffer.IndirectDrawIndexedArgs>(1, Allocator.Persistent);
            _brg.SetEnabledViewTypes(new[] { BatchCullingViewType.Camera, BatchCullingViewType.Light });
            _brg.SetGlobalBounds(new Bounds(Vector3.zero, new Vector3(1e6f, 1e6f, 1e6f)));
            CreateGpuBuffer();
        }

        /// <summary>
        /// Draw through indirect commands (T-43, NF-P02): one draw call per command, however many instances it draws.
        /// Direct BatchRendererGroup commands are split by Unity into draws of at most 256 visible instances, which made
        /// 130,000 visible grass blades cost about a thousand draw calls. On by default where indirect arguments buffers
        /// are supported; turn off to compare or on platforms with trouble.
        /// </summary>
        public bool IndirectDraws { get; set; }

        /// <summary>
        /// False if this platform cannot draw through BatchRendererGroup raw buffers (no graphics device, or a constant
        /// buffer platform such as OpenGL ES). Instances are still accepted and culled, but nothing is drawn.
        /// </summary>
        public bool Supported { get; }

        /// <summary>Instances kept while their hash is below this value, 0 to 1 (FO-34). Default 1.</summary>
        public float DensityScale { get; set; } = 1f;

        /// <summary>Multiplies every group's draw distance. Default 1.</summary>
        public float DistanceScale { get; set; } = 1f;

        /// <summary>Shadow casters farther than this from the camera (metres) are not drawn into shadow maps. Default 150.</summary>
        public float ShadowDistance { get; set; } = 150f;

        /// <summary>Scales LOD switch distances (like <see cref="QualitySettings.lodBias"/>). Default 1.</summary>
        public float LodBias { get; set; } = 1f;

        /// <summary>Instances the buffers hold before they grow.</summary>
        public int Capacity => _capacity;

        /// <summary>Instances in live allocations.</summary>
        public int InstanceCount { get; private set; }

        /// <summary>Pages in use.</summary>
        public int PagesInUse => _pages.Length - _freePages.Length;

        /// <summary>Draw groups.</summary>
        public int GroupCount => _groups.Count;

        /// <summary>Bytes of the GPU instance buffer.</summary>
        public long GpuBytes => HeaderBytes + (long)_capacity * GpuBytesPerInstance;

        /// <summary>Bytes of the CPU copies (matrices, tints, cull data, pages).</summary>
        public long CpuBytes => (long)_capacity * (PackedMatrix.Size + 16 + UnsafeUtility.SizeOf<InstanceCullData>()) + (long)(_capacity / PageSize) * UnsafeUtility.SizeOf<PageInfo>();

        /// <summary>Instances drawn by the last camera view (written when its culling jobs finish).</summary>
        public int LastCameraVisible => _stats[0];

        /// <summary>Draw commands of the last camera view.</summary>
        public int LastCameraDrawCommands => _stats[1];

        /// <summary>Instances drawn by the last shadow view.</summary>
        public int LastShadowVisible => _stats[2];

        /// <summary>Draw commands of the last shadow view.</summary>
        public int LastShadowDrawCommands => _stats[3];

        /// <summary>Times the buffers grew.</summary>
        public int GrowCount { get; private set; }

        /// <summary>
        /// Adds a draw group and returns its index (the <see cref="InstanceCullData.Group"/> of its instances). Meshes and
        /// materials are registered with the batch renderer group once.
        /// </summary>
        public int AddGroup(InstanceGroupDesc desc)
        {
            if (desc == null)
            {
                throw new ArgumentNullException(nameof(desc));
            }

            CompleteCulling();
            var g = new GroupState { Desc = desc, LodCount = math.clamp(desc.Lods.Count, 1, MaxLods) };
            for (int l = 0; l < MaxLods; l++)
            {
                g.Lods[l] = new List<PartIds>(2);
                if (l >= desc.Lods.Count || l >= MaxLods)
                {
                    continue;
                }

                foreach (InstanceDrawPart part in desc.Lods[l].Parts)
                {
                    if (part.Mesh == null || part.Material == null || !Supported)
                    {
                        continue;
                    }

                    int sub = math.clamp(part.SubMesh, 0, math.max(0, part.Mesh.subMeshCount - 1));
                    g.Lods[l].Add(new PartIds
                    {
                        Mesh = RegisterMesh(part.Mesh), Material = RegisterMaterial(part.Material), SubMesh = part.SubMesh,
                        IndexCount = part.Mesh.GetIndexCount(sub), IndexStart = part.Mesh.GetIndexStart(sub), BaseVertex = (int)part.Mesh.GetBaseVertex(sub),
                        Topology = part.Mesh.GetTopology(sub),
                    });
                }
            }

            _groups.Add(g);
            _groupsDirty = true;
            return _groups.Count - 1;
        }

        /// <summary>Removes every group and unregisters their meshes and materials. Instances keep their group numbers; rewrite them.</summary>
        public void ClearGroups()
        {
            CompleteCulling();
            _groups.Clear();
            if (Supported)
            {
                foreach (BatchMeshID id in _meshes.Values)
                {
                    _brg.UnregisterMesh(id);
                }

                foreach (BatchMaterialID id in _materials.Values)
                {
                    _brg.UnregisterMaterial(id);
                }
            }

            _meshes.Clear();
            _materials.Clear();
            _groupsDirty = true;
        }

        /// <summary>Scales one group's draw distance (per-type multiplier, FO-34). Default 1.</summary>
        public void SetGroupDistanceScale(int group, float scale)
        {
            if ((uint)group < (uint)_groups.Count && _groups[group].DistanceScale != scale)
            {
                _groups[group].DistanceScale = math.max(0f, scale);
                _groupsDirty = true;
            }
        }

        /// <summary>The draw distance in effect for a group (its own, times its scale and <see cref="DistanceScale"/>).</summary>
        public float GetGroupDrawDistance(int group) =>
            (uint)group < (uint)_groups.Count ? _groups[group].Desc.DrawDistance * _groups[group].DistanceScale * DistanceScale : 0f;

        /// <summary>Reserves room for <paramref name="count"/> instances and returns the allocation handle.</summary>
        public int Allocate(int count)
        {
            CompleteCulling();
            int pages = (count + PageSize - 1) / PageSize;
            while (_freePages.Length < pages)
            {
                Grow();
            }

            int id;
            if (_freeAllocations.Count > 0)
            {
                id = _freeAllocations.Pop();
            }
            else
            {
                id = _allocations.Count;
                _allocations.Add(new Allocation());
            }

            Allocation a = _allocations[id];
            a.Pages.Clear();
            a.Count = count;
            a.Live = true;
            for (int i = 0; i < pages; i++)
            {
                int last = _freePages.Length - 1;
                a.Pages.Add(_freePages[last]);
                _freePages.RemoveAt(last);
            }

            a.Pages.Sort(); // ascending pages upload in longer runs
            InstanceCount += count;
            return id;
        }

        /// <summary>
        /// Changes an allocation's instance count in place: pages are added or released at its end, the others keep their
        /// content. Follow with <see cref="Write"/>, which then uploads only the pages whose content changed (editing).
        /// </summary>
        public void Resize(int allocation, int count)
        {
            Allocation a = Get(allocation);
            CompleteCulling();
            int pages = (count + PageSize - 1) / PageSize;
            while (a.Pages.Count > pages)
            {
                int last = a.Pages.Count - 1;
                int page = a.Pages[last];
                PageInfo info = _pages[page];
                info.Count = 0;
                _pages[page] = info;
                _freePages.Add(page);
                a.Pages.RemoveAt(last);
            }

            while (_freePages.Length < pages - a.Pages.Count)
            {
                Grow();
            }

            while (a.Pages.Count < pages)
            {
                int last = _freePages.Length - 1;
                a.Pages.Add(_freePages[last]);
                _freePages.RemoveAt(last);
            }

            InstanceCount += count - a.Count;
            a.Count = count;
        }

        /// <summary>Pages uploaded by the last <see cref="Write"/> (changed pages only).</summary>
        public int LastWritePages { get; private set; }

        /// <summary>Instances of an allocation.</summary>
        public int GetCount(int allocation) => (uint)allocation < (uint)_allocations.Count && _allocations[allocation].Live ? _allocations[allocation].Count : 0;

        /// <summary>
        /// Writes an allocation's instances (the arrays hold at least its count) and uploads them to the GPU. The instances
        /// are drawn from the next frame on.
        /// </summary>
        public void Write(int allocation, NativeArray<InstanceCullData> cull, NativeArray<PackedMatrix> matrices, NativeArray<float4> tints)
        {
            Allocation a = Get(allocation);
            if (cull.Length < a.Count || matrices.Length < a.Count || tints.Length < a.Count)
            {
                throw new ArgumentException("The arrays are shorter than the allocation.");
            }

            CompleteCulling();
            var pages = new NativeArray<int>(a.Pages.Count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var changed = new NativeArray<byte>(a.Pages.Count, Allocator.TempJob);
            for (int i = 0; i < a.Pages.Count; i++)
            {
                pages[i] = a.Pages[i];
            }

            new WriteJob
            {
                PageList = pages, Count = a.Count, SrcCull = cull, SrcMatrices = matrices, SrcTints = tints,
                Cull = _cull, Matrices = _matrices, Tints = _tints, Pages = _pages, Changed = changed,
            }.Run();
            _changedPages.Clear();
            for (int i = 0; i < a.Pages.Count; i++)
            {
                if (changed[i] != 0)
                {
                    _changedPages.Add(a.Pages[i]);
                }
            }

            pages.Dispose();
            changed.Dispose();
            LastWritePages = _changedPages.Count;
            Upload(_changedPages);
        }

        /// <summary>
        /// Reads one instance of an allocation (CPU copy): its cull data and matrix. False if the index is outside it.
        /// </summary>
        public bool TryGetInstance(int allocation, int index, out InstanceCullData cull, out PackedMatrix matrix)
        {
            cull = default;
            matrix = default;
            if ((uint)allocation >= (uint)_allocations.Count || !_allocations[allocation].Live || (uint)index >= (uint)_allocations[allocation].Count)
            {
                return false;
            }

            CompleteCulling();
            int slot = _allocations[allocation].Pages[index / PageSize] * PageSize + index % PageSize;
            cull = _cull[slot];
            matrix = _matrices[slot];
            return true;
        }

        /// <summary>
        /// Changes the draw group of one instance in place (T-33): -1 hides it, its group shows it again. CPU only, no
        /// upload; takes effect from the next frame.
        /// </summary>
        public void SetGroup(int allocation, int index, int group)
        {
            if ((uint)allocation >= (uint)_allocations.Count || !_allocations[allocation].Live || (uint)index >= (uint)_allocations[allocation].Count)
            {
                return;
            }

            CompleteCulling();
            int slot = _allocations[allocation].Pages[index / PageSize] * PageSize + index % PageSize;
            InstanceCullData c = _cull[slot];
            c.Group = group;
            _cull[slot] = c;
        }

        /// <summary>Frees an allocation; its instances disappear from the next frame on.</summary>
        public void Free(int allocation)
        {
            if ((uint)allocation >= (uint)_allocations.Count || !_allocations[allocation].Live)
            {
                return;
            }

            CompleteCulling();
            Allocation a = _allocations[allocation];
            foreach (int p in a.Pages)
            {
                PageInfo info = _pages[p];
                info.Count = 0;
                _pages[p] = info;
                _freePages.Add(p);
            }

            InstanceCount -= a.Count;
            a.Pages.Clear();
            a.Count = 0;
            a.Live = false;
            _freeAllocations.Push(allocation);
        }

        /// <summary>Frees every allocation.</summary>
        public void FreeAll()
        {
            for (int i = 0; i < _allocations.Count; i++)
            {
                Free(i);
            }
        }

        /// <summary>
        /// Per-frame housekeeping: copies the ambient light probe to the foliage shader's globals when it changed (BRG
        /// draws get no per-object ambient). Call once a frame before rendering; allocates nothing.
        /// </summary>
        public void Update()
        {
            SphericalHarmonicsL2 probe = RenderSettings.ambientProbe;
            if (_probeSet && probe == _lastProbe)
            {
                return;
            }

            _probeSet = true;
            _lastProbe = probe;
            Shader.SetGlobalVector(ShArId, new Vector4(probe[0, 3], probe[0, 1], probe[0, 2], probe[0, 0] - probe[0, 6]));
            Shader.SetGlobalVector(ShAgId, new Vector4(probe[1, 3], probe[1, 1], probe[1, 2], probe[1, 0] - probe[1, 6]));
            Shader.SetGlobalVector(ShAbId, new Vector4(probe[2, 3], probe[2, 1], probe[2, 2], probe[2, 0] - probe[2, 6]));
            Shader.SetGlobalVector(ShBrId, new Vector4(probe[0, 4], probe[0, 5], probe[0, 6] * 3f, probe[0, 7]));
            Shader.SetGlobalVector(ShBgId, new Vector4(probe[1, 4], probe[1, 5], probe[1, 6] * 3f, probe[1, 7]));
            Shader.SetGlobalVector(ShBbId, new Vector4(probe[2, 4], probe[2, 5], probe[2, 6] * 3f, probe[2, 7]));
            Shader.SetGlobalVector(ShCId, new Vector4(probe[0, 8], probe[1, 8], probe[2, 8], 1f));
        }

        /// <summary>
        /// Runs the same culling as a camera view, synchronously, and returns the number of draw commands (tests, tools).
        /// </summary>
        /// <param name="cameraPosition">Viewer position in world coordinates (not shifted by <see cref="Origin"/>).</param>
        /// <param name="planes">Frustum planes in world coordinates (normals point inside), or null for no frustum test.</param>
        /// <param name="fieldOfView">Vertical field of view in degrees (screen-height LODs).</param>
        /// <param name="shadowView">True to cull as a shadow view (shadow distance, casters only).</param>
        /// <param name="visible">Optional: receives the visible instance indices, ordered by draw command.</param>
        public int Evaluate(float3 cameraPosition, Plane[] planes, float fieldOfView, bool shadowView = false, NativeList<int> visible = default)
        {
            CompleteCulling();
            int planeCount = planes?.Length ?? 0;
            var planeArray = new NativeArray<float4>(math.max(1, planeCount), Allocator.TempJob);
            for (int i = 0; i < planeCount; i++)
            {
                planeArray[i] = new float4(planes[i].normal, planes[i].distance);
            }

            var splits = new NativeArray<int2>(1, Allocator.TempJob);
            splits[0] = new int2(0, planeCount);
            var output = new NativeArray<BatchCullingOutputDrawCommands>(1, Allocator.TempJob);
            JobHandle handle = ScheduleCull(cameraPosition, fieldOfView, false, ~0u, shadowView, planeArray, splits, output, 0xff);
            handle.Complete();
            BatchCullingOutputDrawCommands result = output[0];
            if (visible.IsCreated)
            {
                visible.Clear();
                for (int i = 0; i < result.visibleInstanceCount; i++)
                {
                    visible.Add(result.visibleInstances[i]);
                }
            }

            int commands = result.drawCommandCount;
            FreeOutput(result);
            output.Dispose();
            return commands;
        }

        /// <summary>Waits for culling jobs in flight, then frees the GPU buffer, the batch and all native memory.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CompleteCulling();
            if (Supported)
            {
                ClearGroups();
                if (_gpu != null)
                {
                    _brg.RemoveBatch(_batch);
                    _gpu.Dispose();
                    _gpu = null;
                }

                _brg.Dispose();
                foreach (IndirectSlot slot in _indirect)
                {
                    slot.Job.Complete();
                    slot.Visible?.Dispose();
                    slot.Args?.Dispose();
                    slot.VisibleCpu.Dispose();
                    slot.ArgsCpu.Dispose();
                    slot.Counts.Dispose();
                    slot.DisposeScratch();
                }

                _indirect.Clear();
                _dummyInts.Dispose();
                _dummyArgs.Dispose();
            }

            _matrices.Dispose();
            _tints.Dispose();
            _cull.Dispose();
            _pages.Dispose();
            _freePages.Dispose();
            _stats.Dispose();
            DisposeGroupArrays();
            if (_scope != null)
            {
                _scope.UntrackContainer(_token);
            }
        }

        private Allocation Get(int allocation)
        {
            if ((uint)allocation >= (uint)_allocations.Count || !_allocations[allocation].Live)
            {
                throw new ArgumentException("Unknown or freed instance allocation.", nameof(allocation));
            }

            return _allocations[allocation];
        }

        private BatchMeshID RegisterMesh(Mesh mesh)
        {
            if (!_meshes.TryGetValue(mesh, out BatchMeshID id))
            {
                id = _brg.RegisterMesh(mesh);
                _meshes.Add(mesh, id);
            }

            return id;
        }

        private BatchMaterialID RegisterMaterial(Material material)
        {
            if (!_materials.TryGetValue(material, out BatchMaterialID id))
            {
                id = _brg.RegisterMaterial(material);
                _materials.Add(material, id);
            }

            return id;
        }

        private void CompleteCulling()
        {
            _cullHandle.Complete();
            _cullHandle = default;
        }

        private void CreateGpuBuffer()
        {
            long bytes = GpuBytes;
            _gpu = new GraphicsBuffer(GraphicsBuffer.Target.Raw, (int)(bytes / 4), 4);
            _gpu.SetData(new NativeArray<float4>(HeaderBytes / 16, Allocator.Temp), 0, 0, HeaderBytes / 16);
            _gpuOffset = Origin != null ? Origin.OffsetF : float3.zero;
            if (InstanceCount > 0)
            {
                UploadMatrices(0, _capacity);
                _gpu.SetData(_tints, 0, (HeaderBytes + _capacity * PackedMatrix.Size) / 16, _capacity);
            }

            var metadata = new NativeArray<MetadataValue>(2, Allocator.Temp);
            metadata[0] = new MetadataValue { NameID = ObjectToWorldId, Value = 0x80000000u | HeaderBytes };
            metadata[1] = new MetadataValue { NameID = InstanceTintId, Value = 0x80000000u | (uint)(HeaderBytes + _capacity * PackedMatrix.Size) };
            _batch = _brg.AddBatch(metadata, _gpu.bufferHandle);
        }

        private void Grow()
        {
            int oldCapacity = _capacity;
            int newCapacity = oldCapacity * 2;
            Resize(ref _matrices, newCapacity);
            Resize(ref _tints, newCapacity);
            Resize(ref _cull, newCapacity);
            var pages = new NativeArray<PageInfo>(newCapacity / PageSize, Allocator.Persistent);
            NativeArray<PageInfo>.Copy(_pages, pages, _pages.Length);
            _pages.Dispose();
            _pages = pages;
            for (int p = newCapacity / PageSize - 1; p >= oldCapacity / PageSize; p--)
            {
                _freePages.Add(p);
            }

            _capacity = newCapacity;
            GrowCount++;
            if (_scope != null)
            {
                _scope.UpdateContainer(_token, CpuBytes);
            }

            if (Supported)
            {
                _brg.RemoveBatch(_batch);
                _gpu.Dispose();
                CreateGpuBuffer();
            }
        }

        private static void Resize<T>(ref NativeArray<T> array, int length) where T : unmanaged
        {
            var bigger = new NativeArray<T>(length, Allocator.Persistent);
            NativeArray<T>.Copy(array, bigger, array.Length);
            array.Dispose();
            array = bigger;
        }

        private void Upload(List<int> pages)
        {
            if (!Supported || pages.Count == 0)
            {
                return;
            }

            // Upload contiguous runs of pages with one call per array.
            _runStarts.Clear();
            int start = 0;
            for (int i = 1; i <= pages.Count; i++)
            {
                if (i < pages.Count && pages[i] == pages[i - 1] + 1)
                {
                    continue;
                }

                int first = pages[start] * PageSize;
                int count = (i - start) * PageSize;
                UploadMatrices(first, count);
                _gpu.SetData(_tints, first, (HeaderBytes + _capacity * PackedMatrix.Size) / 16 + first, count);
                start = i;
            }
        }

        /// <summary>Uploads matrices <paramref name="first"/> to first + count, relative to the origin the GPU copy uses.</summary>
        private void UploadMatrices(int first, int count)
        {
            if (math.all(_gpuOffset == 0f))
            {
                _gpu.SetData(_matrices.Reinterpret<float4>(PackedMatrix.Size), first * 3, HeaderBytes / 16 + first * 3, count * 3);
                return;
            }

            var relative = new NativeArray<PackedMatrix>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            new RelativeMatricesJob { Source = _matrices.GetSubArray(first, count), Destination = relative, Offset = _gpuOffset }.Schedule(count, 4096).Complete();
            _gpu.SetData(relative.Reinterpret<float4>(PackedMatrix.Size), 0, HeaderBytes / 16 + first * 3, count * 3);
            relative.Dispose();
        }

        /// <summary>
        /// Re-uploads every matrix relative to <see cref="Origin"/> after the origin moved (T-43). One frame of upload
        /// work (48 bytes per resident instance); nothing to do if the offset is unchanged.
        /// </summary>
        public void Rebase()
        {
            float3 offset = Origin != null ? Origin.OffsetF : float3.zero;
            if (math.all(offset == _gpuOffset))
            {
                return;
            }

            CompleteCulling();
            _gpuOffset = offset;
            if (!Supported || _gpu == null)
            {
                return;
            }

            // Upload contiguous runs of pages in use.
            int runStart = -1;
            int pageCount = _capacity / PageSize;
            for (int p = 0; p <= pageCount; p++)
            {
                bool used = p < pageCount && _pages[p].Count > 0;
                if (used && runStart < 0)
                {
                    runStart = p;
                }
                else if (!used && runStart >= 0)
                {
                    UploadMatrices(runStart * PageSize, (p - runStart) * PageSize);
                    runStart = -1;
                }
            }
        }

        /// <summary>
        /// Reads the GPU copy of one instance's matrix (tests: the origin-relative upload). False without a GPU buffer or
        /// for an index outside the allocation.
        /// </summary>
        internal bool ReadGpuMatrix(int allocation, int index, out PackedMatrix matrix)
        {
            matrix = default;
            if (!Supported || _gpu == null || (uint)allocation >= (uint)_allocations.Count || !_allocations[allocation].Live ||
                (uint)index >= (uint)_allocations[allocation].Count)
            {
                return false;
            }

            int slot = _allocations[allocation].Pages[index / PageSize] * PageSize + index % PageSize;
            var data = new float4[3];
            _gpu.GetData(data, 0, HeaderBytes / 16 + slot * 3, 3);
            matrix = new PackedMatrix
            {
                C0 = data[0].xyz, C1 = new float3(data[0].w, data[1].xy), C2 = new float3(data[1].zw, data[2].x), C3 = data[2].yzw,
            };
            return true;
        }

        private void DisposeGroupArrays()
        {
            if (_groupStatic.IsCreated)
            {
                _groupStatic.Dispose();
                _keyParts.Dispose();
                _parts.Dispose();
                _keyOrder.Dispose();
                _groupClass.Dispose();
                _classes.Dispose();
            }
        }

        /// <summary>Rebuilds the native group tables after groups or their scales changed (main thread, culling complete).</summary>
        private void RebuildGroupArrays()
        {
            CompleteCulling();
            DisposeGroupArrays();
            int groups = math.max(1, _groups.Count);
            _groupStatic = new NativeArray<GroupStatic>(groups, Allocator.Persistent);
            _keyParts = new NativeArray<int2>(groups * MaxLods, Allocator.Persistent);
            _groupClass = new NativeArray<int>(groups, Allocator.Persistent);
            int partCount = 0;
            foreach (GroupState g in _groups)
            {
                for (int l = 0; l < g.LodCount; l++)
                {
                    partCount += g.Lods[l].Count;
                }
            }

            _parts = new NativeArray<PartIds>(math.max(1, partCount), Allocator.Persistent);
            _classList.Clear();
            int part = 0;
            for (int gi = 0; gi < _groups.Count; gi++)
            {
                GroupState g = _groups[gi];
                InstanceGroupDesc d = g.Desc;
                var s = new GroupStatic
                {
                    DrawDistance = math.max(0f, d.DrawDistance * g.DistanceScale),
                    LodSize = math.max(1e-3f, d.LodSize),
                    LodCount = g.LodCount,
                    Layer = d.Layer,
                    Shadows = (int)d.Shadows,
                };
                for (int l = 0; l < MaxLods - 1; l++)
                {
                    float v = float.MaxValue;
                    if (l < g.LodCount - 1)
                    {
                        InstanceLodDesc lod = d.Lods[l];
                        v = lod.SwitchDistance > 0f ? lod.SwitchDistance : lod.ScreenRelativeHeight > 0f ? -lod.ScreenRelativeHeight : float.MaxValue;
                    }

                    if (l < 4)
                    {
                        s.SwitchLo[l] = v;
                    }
                    else
                    {
                        s.SwitchHi[l - 4] = v;
                    }
                }

                s.SwitchHi[3] = float.MaxValue;
                _groupStatic[gi] = s;
                for (int l = 0; l < MaxLods; l++)
                {
                    int count = l < g.LodCount ? g.Lods[l].Count : 0;
                    _keyParts[gi * MaxLods + l] = new int2(part, count);
                    for (int k = 0; k < count; k++)
                    {
                        _parts[part++] = g.Lods[l][k];
                    }
                }

                var filter = new BatchFilterSettings
                {
                    renderingLayerMask = d.RenderingLayerMask,
                    layer = (byte)math.clamp(d.Layer, 0, 31),
                    motionMode = MotionVectorGenerationMode.Camera,
                    shadowCastingMode = d.Shadows,
                    receiveShadows = d.ReceiveShadows,
                    staticShadowCaster = false,
                    allDepthSorted = false,
                };
                int cls = _classList.FindIndex(c => c.layer == filter.layer && c.renderingLayerMask == filter.renderingLayerMask &&
                                                    c.shadowCastingMode == filter.shadowCastingMode && c.receiveShadows == filter.receiveShadows);
                if (cls < 0)
                {
                    cls = _classList.Count;
                    _classList.Add(filter);
                }

                _groupClass[gi] = cls;
            }

            _classes = new NativeArray<BatchFilterSettings>(math.max(1, _classList.Count), Allocator.Persistent);
            for (int i = 0; i < _classList.Count; i++)
            {
                _classes[i] = _classList[i];
            }

            // Keys ordered by filter class, so each class is one contiguous draw range.
            _keyOrder = new NativeArray<int>(_groups.Count * MaxLods, Allocator.Persistent);
            int k2 = 0;
            for (int cls = 0; cls < _classList.Count; cls++)
            {
                for (int gi = 0; gi < _groups.Count; gi++)
                {
                    if (_groupClass[gi] != cls)
                    {
                        continue;
                    }

                    for (int l = 0; l < MaxLods; l++)
                    {
                        _keyOrder[k2++] = gi * MaxLods + l;
                    }
                }
            }

            _groupsDirty = false;
        }

        /// <summary>
        /// Main-thread milliseconds of all culling callbacks (cameras and shadow views) in the last completed frame (T-43,
        /// NF-P01: part of the world's per-frame CPU cost; the culling jobs themselves run on worker threads).
        /// </summary>
        public double LastFrameCullMilliseconds { get; private set; }

        /// <summary>The part of <see cref="LastFrameCullMilliseconds"/> spent uploading indirect draw data after culling.</summary>
        public double LastFrameFinishMilliseconds { get; private set; }

        private JobHandle OnPerformCulling(BatchRendererGroup rendererGroup, BatchCullingContext context, BatchCullingOutput output, IntPtr userContext)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            int frame = Time.frameCount;
            if (frame != _cullFrame)
            {
                LastFrameCullMilliseconds = _cullTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                LastFrameFinishMilliseconds = _finishTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                _cullTicks = 0;
                _finishTicks = 0;
                _cullFrame = frame;
            }

            JobHandle handle = Cull(context, output);
            _cullTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
            return handle;
        }

        private JobHandle Cull(BatchCullingContext context, BatchCullingOutput output)
        {
            if (_disposed || InstanceCount == 0)
            {
                return default;
            }

            bool shadow = context.viewType == BatchCullingViewType.Light;
            LODParameters lod = context.lodParameters;
            // The camera's planes are in Unity space; culling runs in world coordinates (T-43): n·(w - o) + d = n·w + (d - n·o).
            float3 origin = _gpuOffset;
            var planes = new NativeArray<float4>(math.max(1, context.cullingPlanes.Length), Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < context.cullingPlanes.Length; i++)
            {
                Plane p = context.cullingPlanes[i];
                float3 n = p.normal;
                planes[i] = new float4(n, p.distance - math.dot(n, origin));
            }

            int splitCount = shadow ? math.max(1, context.cullingSplits.Length) : 1;
            var splits = new NativeArray<int2>(splitCount, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            if (shadow && context.cullingSplits.Length > 0)
            {
                for (int i = 0; i < context.cullingSplits.Length; i++)
                {
                    CullingSplit s = context.cullingSplits[i];
                    splits[i] = new int2(s.cullingPlaneOffset, s.cullingPlaneCount);
                }
            }
            else
            {
                splits[0] = new int2(0, context.cullingPlanes.Length);
            }

            uint splitMask = shadow ? (uint)((1 << math.min(8, splitCount)) - 1) : 0xffu;
            int slotIndex = -1;
            IndirectSlot slot = IndirectDraws && output.customCullingResult.IsCreated && output.customCullingResult.Length > 0 ? TakeIndirectSlot(out slotIndex) : null;
            JobHandle handle = ScheduleCull((float3)lod.cameraPosition + origin, lod.fieldOfView, lod.isOrthographic, context.cullingLayerMask, shadow, planes, splits,
                output.drawCommands, splitMask, slot);
            if (slot != null)
            {
                slot.Job = handle;
                output.customCullingResult[0] = (IntPtr)(slotIndex + 1);
            }

            _cullHandle = JobHandle.CombineDependencies(_cullHandle, handle);
            return handle;
        }

        /// <summary>The next indirect slot of this frame, grown to hold every resident instance and every command.</summary>
        private IndirectSlot TakeIndirectSlot(out int index)
        {
            if (_groupsDirty)
            {
                RebuildGroupArrays();
            }

            int frame = Time.frameCount;
            if (frame != _indirectFrame)
            {
                _indirectFrame = frame;
                _indirectCursor = 0;
            }

            index = _indirectCursor++;
            if (index == _indirect.Count)
            {
                _indirect.Add(new IndirectSlot { Counts = new NativeArray<int>(2, Allocator.Persistent) });
            }

            IndirectSlot slot = _indirect[index];
            slot.Job.Complete(); // the same slot one frame earlier (long finished)
            int instances = _capacity;
            if (!slot.VisibleCpu.IsCreated || slot.VisibleCpu.Length < instances)
            {
                if (slot.VisibleCpu.IsCreated)
                {
                    slot.VisibleCpu.Dispose();
                }

                slot.Visible?.Dispose();
                slot.VisibleCpu = new NativeArray<int>(instances, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                slot.Visible = new GraphicsBuffer(GraphicsBuffer.Target.Raw, instances, sizeof(int)) { name = "LPW Visible Instances" };
            }

            int commands = math.max(1, _parts.Length);
            if (!slot.ArgsCpu.IsCreated || slot.ArgsCpu.Length < commands)
            {
                if (slot.ArgsCpu.IsCreated)
                {
                    slot.ArgsCpu.Dispose();
                }

                slot.Args?.Dispose();
                slot.ArgsCpu = new NativeArray<GraphicsBuffer.IndirectDrawIndexedArgs>(commands, Allocator.Persistent);
                slot.Args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, commands, GraphicsBuffer.IndirectDrawIndexedArgs.size) { name = "LPW Indirect Args" };
            }

            slot.Counts[0] = 0;
            slot.Counts[1] = 0;
            return slot;
        }

        /// <summary>Culling of one pass finished (main thread, before its draws): uploads the pass's indirect data.</summary>
        private void OnFinishedCulling(IntPtr customCullingResult)
        {
            int index = (int)customCullingResult - 1;
            if (_disposed || index < 0 || index >= _indirect.Count)
            {
                return;
            }

            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            IndirectSlot slot = _indirect[index];
            slot.Job.Complete();
            int visible = slot.Counts[0], commands = slot.Counts[1];
            if (visible > 0)
            {
                slot.Visible.SetData(slot.VisibleCpu, 0, 0, visible);
            }

            if (commands > 0)
            {
                slot.Args.SetData(slot.ArgsCpu, 0, 0, commands);
            }

            long spent = System.Diagnostics.Stopwatch.GetTimestamp() - start;
            _cullTicks += spent; // part of the frame's culling cost (NF-P01)
            _finishTicks += spent;
        }

        /// <summary>Schedules page culling and command building. Disposes <paramref name="planes"/> and <paramref name="splits"/>.</summary>
        private JobHandle ScheduleCull(float3 camera, float fieldOfView, bool orthographic, uint layerMask, bool shadow, NativeArray<float4> planes, NativeArray<int2> splits,
            NativeArray<BatchCullingOutputDrawCommands> output, uint splitMask, IndirectSlot indirect = null)
        {
            if (_groupsDirty)
            {
                RebuildGroupArrays();
            }

            int groups = _groups.Count;
            if (groups == 0)
            {
                planes.Dispose();
                splits.Dispose();
                return default;
            }

            int pageCount = _pages.Length;
            NativeArray<GroupCull> groupCull;
            NativeArray<int> visible, keys, pageCounts;
            if (indirect != null)
            {
                EnsureLength(ref indirect.ScratchGroups, math.max(1, groups));
                EnsureLength(ref indirect.ScratchVisible, math.max(1, _capacity));
                EnsureLength(ref indirect.ScratchKeys, math.max(1, _capacity));
                EnsureLength(ref indirect.ScratchPageCounts, math.max(1, pageCount));
                groupCull = indirect.ScratchGroups.GetSubArray(0, math.max(1, groups)); // the jobs read the lengths
                visible = indirect.ScratchVisible.GetSubArray(0, _capacity);
                keys = indirect.ScratchKeys.GetSubArray(0, _capacity);
                pageCounts = indirect.ScratchPageCounts.GetSubArray(0, pageCount);
            }
            else
            {
                groupCull = new NativeArray<GroupCull>(math.max(1, groups), Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                visible = new NativeArray<int>(_capacity, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                keys = new NativeArray<int>(_capacity, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                pageCounts = new NativeArray<int>(pageCount, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            }

            float lodFactor = orthographic ? 0f : LodBias / math.max(1e-4f, 2f * math.tan(math.radians(math.max(1f, fieldOfView)) * 0.5f));
            float maxDistance = 0f;
            for (int gi = 0; gi < groups; gi++)
            {
                GroupStatic s = _groupStatic[gi];
                float draw = s.DrawDistance * DistanceScale;
                if (shadow)
                {
                    draw = math.min(draw, ShadowDistance);
                }

                bool layerOk = (layerMask & (1u << math.clamp(s.Layer, 0, 31))) != 0;
                var shadows = (ShadowCastingMode)s.Shadows;
                bool enabled = layerOk && (shadow ? shadows != ShadowCastingMode.Off : shadows != ShadowCastingMode.ShadowsOnly);
                var c = new GroupCull { DrawDistanceSq = draw * draw, LodCount = s.LodCount, Enabled = enabled && draw > 0f ? 1 : 0 };
                for (int l = 0; l < 4; l++)
                {
                    c.SwitchSqLo[l] = SwitchSq(s.SwitchLo[l], s.LodSize, lodFactor);
                    c.SwitchSqHi[l] = SwitchSq(s.SwitchHi[l], s.LodSize, lodFactor);
                }

                groupCull[gi] = c;
                if (c.Enabled != 0)
                {
                    maxDistance = math.max(maxDistance, draw);
                }
            }

            JobHandle cull = new CullPagesJob
            {
                Pages = _pages, Instances = _cull, Groups = groupCull, Planes = planes, Splits = splits, Camera = camera,
                DensityScale = math.saturate(DensityScale), MaxDistanceSq = maxDistance * maxDistance, Visible = visible, Keys = keys, PageCounts = pageCounts,
            }.Schedule(pageCount, 1);
            JobHandle build = new BuildCommandsJob
            {
                PageCounts = pageCounts, Visible = visible, Keys = keys, KeyOrder = _keyOrder, KeyParts = _keyParts, Parts = _parts,
                GroupClass = _groupClass, Classes = _classes, Batch = _batch, SplitMask = splitMask, Output = output, Stats = _stats,
                StatsOffset = shadow ? 2 : 0, KeyCount = groups * MaxLods,
                Indirect = indirect != null,
                IndirectVisible = indirect != null ? indirect.VisibleCpu : _dummyInts,
                IndirectArgs = indirect != null ? indirect.ArgsCpu : _dummyArgs,
                IndirectCounts = indirect != null ? indirect.Counts : _dummyInts,
                VisibleHandle = indirect != null ? indirect.Visible.bufferHandle : default,
                VisibleWindowBytes = 0u, // raw buffer mode: the whole buffer is bound (a window is for constant buffer platforms)
                ArgsHandle = indirect != null ? indirect.Args.bufferHandle : default,
            }.Schedule(cull);
            JobHandle done = JobHandle.CombineDependencies(planes.Dispose(build), splits.Dispose(build));
            if (indirect != null)
            {
                return JobHandle.CombineDependencies(done, build); // the slot keeps its scratch
            }

            done = JobHandle.CombineDependencies(done, groupCull.Dispose(build), visible.Dispose(build));
            return JobHandle.CombineDependencies(done, keys.Dispose(build), pageCounts.Dispose(build));
        }

        /// <summary>Squared switch distance: metres as given, or from a screen height (stored negative) and the camera.</summary>
        private static float SwitchSq(float v, float size, float lodFactor)
        {
            if (v >= float.MaxValue * 0.5f)
            {
                return float.MaxValue;
            }

            float d = v >= 0f ? v : lodFactor <= 0f ? float.MaxValue : size * lodFactor / -v;
            return d >= 1e18f ? float.MaxValue : d * d;
        }

        private static void FreeOutput(BatchCullingOutputDrawCommands result)
        {
            if (result.drawCommands != null)
            {
                UnsafeUtility.Free(result.drawCommands, Allocator.TempJob);
            }

            if (result.drawRanges != null)
            {
                UnsafeUtility.Free(result.drawRanges, Allocator.TempJob);
            }

            if (result.visibleInstances != null)
            {
                UnsafeUtility.Free(result.visibleInstances, Allocator.TempJob);
            }
        }

        [BurstCompile]
        private struct RelativeMatricesJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<PackedMatrix> Source;
            [WriteOnly] public NativeArray<PackedMatrix> Destination;
            public float3 Offset;

            public void Execute(int i)
            {
                PackedMatrix m = Source[i];
                m.C3 -= Offset;
                Destination[i] = m;
            }
        }

        [BurstCompile]
        private struct WriteJob : IJob
        {
            [ReadOnly] public NativeArray<int> PageList;
            public int Count;
            [ReadOnly] public NativeArray<InstanceCullData> SrcCull;
            [ReadOnly] public NativeArray<PackedMatrix> SrcMatrices;
            [ReadOnly] public NativeArray<float4> SrcTints;
            public NativeArray<InstanceCullData> Cull;
            public NativeArray<PackedMatrix> Matrices;
            public NativeArray<float4> Tints;
            public NativeArray<PageInfo> Pages;
            public NativeArray<byte> Changed;

            public unsafe void Execute()
            {
                for (int i = 0; i < PageList.Length; i++)
                {
                    int page = PageList[i];
                    int src = i * PageSize;
                    int count = math.min(PageSize, Count - src);
                    int dst = page * PageSize;

                    // Unchanged pages (same count and bytes) are skipped: editing a tile re-uploads only what moved.
                    if (Pages[page].Count == count &&
                        UnsafeUtility.MemCmp((PackedMatrix*)SrcMatrices.GetUnsafeReadOnlyPtr() + src, (PackedMatrix*)Matrices.GetUnsafeReadOnlyPtr() + dst, (long)count * PackedMatrix.Size) == 0 &&
                        UnsafeUtility.MemCmp((float4*)SrcTints.GetUnsafeReadOnlyPtr() + src, (float4*)Tints.GetUnsafeReadOnlyPtr() + dst, (long)count * 16) == 0 &&
                        UnsafeUtility.MemCmp((InstanceCullData*)SrcCull.GetUnsafeReadOnlyPtr() + src, (InstanceCullData*)Cull.GetUnsafeReadOnlyPtr() + dst,
                            (long)count * UnsafeUtility.SizeOf<InstanceCullData>()) == 0)
                    {
                        continue;
                    }

                    Changed[i] = 1;
                    NativeArray<InstanceCullData>.Copy(SrcCull, src, Cull, dst, count);
                    NativeArray<PackedMatrix>.Copy(SrcMatrices, src, Matrices, dst, count);
                    NativeArray<float4>.Copy(SrcTints, src, Tints, dst, count);
                    float3 min = new float3(float.MaxValue), max = new float3(float.MinValue);
                    for (int k = 0; k < count; k++)
                    {
                        InstanceCullData c = SrcCull[src + k];
                        min = math.min(min, c.Center - c.Radius);
                        max = math.max(max, c.Center + c.Radius);
                    }

                    Pages[page] = new PageInfo { Min = min, Max = max, Count = count };
                }
            }
        }

        [BurstCompile]
        private struct CullPagesJob : IJobParallelFor
        {
            [ReadOnly, NativeDisableContainerSafetyRestriction] public NativeArray<PageInfo> Pages;
            [ReadOnly, NativeDisableContainerSafetyRestriction] public NativeArray<InstanceCullData> Instances;
            [ReadOnly] public NativeArray<GroupCull> Groups;
            [ReadOnly] public NativeArray<float4> Planes;
            [ReadOnly] public NativeArray<int2> Splits;
            public float3 Camera;
            public float DensityScale;
            public float MaxDistanceSq;
            [NativeDisableParallelForRestriction] public NativeArray<int> Visible;
            [NativeDisableParallelForRestriction] public NativeArray<int> Keys;
            public NativeArray<int> PageCounts;

            public void Execute(int page)
            {
                PageInfo info = Pages[page];
                int n = 0;
                if (info.Count > 0 && math.distancesq(math.clamp(Camera, info.Min, info.Max), Camera) <= MaxDistanceSq &&
                    BoxVisible((info.Min + info.Max) * 0.5f, (info.Max - info.Min) * 0.5f))
                {
                    int start = page * PageSize;
                    for (int i = 0; i < info.Count; i++)
                    {
                        InstanceCullData d = Instances[start + i];
                        if ((uint)d.Group >= (uint)Groups.Length || d.DensityValue >= DensityScale)
                        {
                            continue;
                        }

                        GroupCull g = Groups[d.Group];
                        float dsq = math.distancesq(d.Center, Camera);
                        if (g.Enabled == 0 || dsq > g.DrawDistanceSq || !SphereVisible(d.Center, d.Radius))
                        {
                            continue;
                        }

                        float scaled = dsq / math.max(1e-4f, d.Scale * d.Scale);
                        int lod = math.csum(math.select(int4.zero, new int4(1), scaled >= g.SwitchSqLo)) +
                                  math.csum(math.select(int4.zero, new int4(1), scaled >= g.SwitchSqHi));
                        lod = math.min(lod, g.LodCount - 1);
                        Visible[start + n] = start + i;
                        Keys[start + n] = d.Group * MaxLods + lod;
                        n++;
                    }
                }

                PageCounts[page] = n;
            }

            private bool SphereVisible(float3 c, float r)
            {
                for (int s = 0; s < Splits.Length; s++)
                {
                    int2 range = Splits[s];
                    bool inside = true;
                    for (int p = range.x; p < range.x + range.y && inside; p++)
                    {
                        float4 plane = Planes[p];
                        inside = math.dot(plane.xyz, c) + plane.w >= -r;
                    }

                    if (inside)
                    {
                        return true;
                    }
                }

                return false;
            }

            private bool BoxVisible(float3 c, float3 e)
            {
                for (int s = 0; s < Splits.Length; s++)
                {
                    int2 range = Splits[s];
                    bool inside = true;
                    for (int p = range.x; p < range.x + range.y && inside; p++)
                    {
                        float4 plane = Planes[p];
                        inside = math.dot(plane.xyz, c) + plane.w + math.dot(math.abs(plane.xyz), e) >= 0f;
                    }

                    if (inside)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        [BurstCompile]
        private struct BuildCommandsJob : IJob
        {
            [ReadOnly] public NativeArray<int> PageCounts;
            [ReadOnly] public NativeArray<int> Visible;
            [ReadOnly] public NativeArray<int> Keys;
            [ReadOnly] public NativeArray<int> KeyOrder;
            [ReadOnly] public NativeArray<int2> KeyParts;
            [ReadOnly] public NativeArray<PartIds> Parts;
            [ReadOnly] public NativeArray<int> GroupClass;
            [ReadOnly] public NativeArray<BatchFilterSettings> Classes;
            public BatchID Batch;
            public uint SplitMask;
            public NativeArray<BatchCullingOutputDrawCommands> Output;
            [NativeDisableContainerSafetyRestriction] public NativeArray<int> Stats;
            public int StatsOffset;
            public int KeyCount;

            // Indirect draws (T-43): visible indices and arguments go to the pass's slot instead of the output.
            public bool Indirect;
            [NativeDisableContainerSafetyRestriction] public NativeArray<int> IndirectVisible;
            [NativeDisableContainerSafetyRestriction] public NativeArray<GraphicsBuffer.IndirectDrawIndexedArgs> IndirectArgs;
            [NativeDisableContainerSafetyRestriction] public NativeArray<int> IndirectCounts;
            public GraphicsBufferHandle VisibleHandle;
            public uint VisibleWindowBytes;
            public GraphicsBufferHandle ArgsHandle;

            public void Execute()
            {
                var counts = new NativeArray<int>(math.max(1, KeyCount), Allocator.Temp);
                for (int p = 0; p < PageCounts.Length; p++)
                {
                    int start = p * PageSize;
                    for (int k = 0; k < PageCounts[p]; k++)
                    {
                        counts[Keys[start + k]]++;
                    }
                }

                var offsets = new NativeArray<int>(math.max(1, KeyCount), Allocator.Temp);
                int total = 0, commands = 0, ranges = 0, lastClass = -1;
                for (int o = 0; o < KeyOrder.Length; o++)
                {
                    int key = KeyOrder[o];
                    offsets[key] = total;
                    int c = counts[key];
                    if (c == 0 || KeyParts[key].y == 0)
                    {
                        continue;
                    }

                    total += c;
                    commands += KeyParts[key].y;
                    int cls = GroupClass[key / MaxLods];
                    if (cls != lastClass)
                    {
                        ranges++;
                        lastClass = cls;
                    }
                }

                Stats[StatsOffset] = total;
                Stats[StatsOffset + 1] = commands;
                var result = new BatchCullingOutputDrawCommands();
                if (commands == 0)
                {
                    Output[0] = result;
                    return;
                }

                if (Indirect)
                {
                    result.indirectDrawCommands = (BatchDrawCommandIndirect*)UnsafeUtility.Malloc((long)commands * UnsafeUtility.SizeOf<BatchDrawCommandIndirect>(), 16, Allocator.TempJob);
                    result.indirectDrawCommandCount = commands;
                    IndirectCounts[0] = total;
                    IndirectCounts[1] = commands;
                }
                else
                {
                    result.visibleInstances = (int*)UnsafeUtility.Malloc((long)total * sizeof(int), 16, Allocator.TempJob);
                    result.drawCommands = (BatchDrawCommand*)UnsafeUtility.Malloc((long)commands * UnsafeUtility.SizeOf<BatchDrawCommand>(), 16, Allocator.TempJob);
                    result.visibleInstanceCount = total;
                    result.drawCommandCount = commands;
                }

                result.drawRanges = (BatchDrawRange*)UnsafeUtility.Malloc((long)ranges * UnsafeUtility.SizeOf<BatchDrawRange>(), 16, Allocator.TempJob);
                result.drawRangeCount = ranges;

                // Scatter visible indices by key (keys without parts were not given room: skip them).
                for (int p = 0; p < PageCounts.Length; p++)
                {
                    int start = p * PageSize;
                    for (int k = 0; k < PageCounts[p]; k++)
                    {
                        int key = Keys[start + k];
                        if (KeyParts[key].y == 0)
                        {
                            continue;
                        }

                        if (Indirect)
                        {
                            IndirectVisible[offsets[key]++] = Visible[start + k];
                        }
                        else
                        {
                            result.visibleInstances[offsets[key]++] = Visible[start + k];
                        }
                    }
                }

                int command = 0, range = -1;
                lastClass = -1;
                for (int o = 0; o < KeyOrder.Length; o++)
                {
                    int key = KeyOrder[o];
                    int c = counts[key];
                    int2 parts = KeyParts[key];
                    if (c == 0 || parts.y == 0)
                    {
                        continue;
                    }

                    int cls = GroupClass[key / MaxLods];
                    if (cls != lastClass)
                    {
                        range++;
                        lastClass = cls;
                        result.drawRanges[range] = new BatchDrawRange
                        {
                            drawCommandsType = Indirect ? BatchDrawCommandType.Indirect : BatchDrawCommandType.Direct,
                            drawCommandsBegin = (uint)command, drawCommandsCount = 0, filterSettings = Classes[cls],
                        };
                    }

                    uint visibleOffset = (uint)(offsets[key] - c); // offsets now point past the key's run
                    for (int pi = parts.x; pi < parts.x + parts.y; pi++)
                    {
                        PartIds part = Parts[pi];
                        if (Indirect)
                        {
                            IndirectArgs[command] = new GraphicsBuffer.IndirectDrawIndexedArgs
                            {
                                indexCountPerInstance = part.IndexCount, instanceCount = (uint)c, startIndex = part.IndexStart,
                                baseVertexIndex = (uint)part.BaseVertex, startInstance = 0,
                            };
                            result.indirectDrawCommands[command] = new BatchDrawCommandIndirect
                            {
                                flags = BatchDrawCommandFlags.None,
                                batchID = Batch,
                                materialID = part.Material,
                                splitVisibilityMask = (ushort)SplitMask,
                                sortingPosition = 0,
                                visibleOffset = visibleOffset,
                                meshID = part.Mesh,
                                topology = part.Topology,
                                visibleInstancesBufferHandle = VisibleHandle,
                                visibleInstancesBufferWindowOffset = 0,
                                visibleInstancesBufferWindowSizeBytes = VisibleWindowBytes,
                                indirectArgsBufferHandle = ArgsHandle,
                                indirectArgsBufferOffset = (uint)(command * GraphicsBuffer.IndirectDrawIndexedArgs.size),
                            };
                            command++;
                            result.drawRanges[range].drawCommandsCount++;
                            continue;
                        }

                        result.drawCommands[command++] = new BatchDrawCommand
                        {
                            visibleOffset = visibleOffset,
                            visibleCount = (uint)c,
                            batchID = Batch,
                            materialID = part.Material,
                            meshID = part.Mesh,
                            submeshIndex = (ushort)part.SubMesh,
                            splitVisibilityMask = (ushort)SplitMask,
                            flags = BatchDrawCommandFlags.None,
                            sortingPosition = 0,
                        };
                        result.drawRanges[range].drawCommandsCount++;
                    }
                }

                Output[0] = result;
            }
        }
    }
}
