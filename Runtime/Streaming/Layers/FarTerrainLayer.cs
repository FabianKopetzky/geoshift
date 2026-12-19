using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace LowPolyWorldbuilder.Streaming.Layers
{
    /// <summary>
    /// The distant terrain proxy (T-20, TC-13): one merged ultra-coarse mesh per far tile, baked under
    /// <see cref="BakeLayers.FarTerrain"/>. Independent of chunk streaming: every far tile within
    /// <see cref="FarDistance"/> of an interest source is loaded (at world load first) and stays resident for the
    /// session. Tiles are merged into draw groups of <see cref="GroupTiles"/> × GroupTiles tiles, one renderer each, so
    /// the proxy costs few draw calls. A per-chunk mask hides the proxy wherever <see cref="TerrainVisualLayer"/> shows a
    /// chunk; the proxy sits <see cref="Drop"/> metres low so the step at the border goes down; groups that loaded chunks
    /// cover completely or that lie beyond the far distance are not drawn at all.
    /// </summary>
    public sealed unsafe class FarTerrainLayer : IDisposable
    {
        private const MeshUpdateFlags Flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices |
                                              MeshUpdateFlags.DontNotifyMeshUsers;

        private static readonly int FarDropId = Shader.PropertyToID("_LPW_FarDrop");
        private static readonly int FarMaskId = Shader.PropertyToID("_LPW_FarMask");
        private static readonly int FarMaskInfoId = Shader.PropertyToID("_LPW_FarMaskInfo");
        private static readonly int DepthOffsetId = Shader.PropertyToID("_LPW_DepthOffset");
        private static readonly int FarCenterId = Shader.PropertyToID("_LPW_FarCenter");

        /// <summary>Shader keyword of the proxy variant of the terrain shader.</summary>
        public const string Keyword = "LPW_FAR_TERRAIN";

        private readonly IChunkSource _source;
        private readonly NativeScope _scope;
        private readonly Transform _root;
        private readonly int _layer;
        private readonly HideFlags _hideFlags;
        private readonly int _archiveLayer;
        private readonly Tile[] _tiles;
        private readonly Group[] _groups;
        private readonly Material _material;
        private readonly ChunkGrid _grid;
        private Texture2D _mask;
        private int _maskMask;
        private float _maskReach;
        private NativeArray<byte> _maskPixels;
        private readonly List<int> _queue = new List<int>(64);
        private readonly LoadSlot[] _slots;
        private readonly VertexAttributeDescriptor[] _layout = new VertexAttributeDescriptor[TerrainVertex.AttributeCount];
        private int _maskVersion = -1;
        private float3 _scannedPosition = new float3(float.NaN);
        private float2 _center = new float2(float.NaN);
        private int _scannedInterests = -1;
        private float _farDistance;
        private float _drop;
        private bool _disposed;

        private sealed class Tile
        {
            public int2 Coord;
            public float4 Rect; // min x, min z, max x, max z
            public int2[] DataChunks;
            public Group Group;
            public bool Requested;
            public bool Loaded;
            public bool InRange;
            public bool Covered;
        }

        private sealed class Group
        {
            public int2 Coord;
            public float3 Origin;
            public int TileCount;
            public int LoadedTiles;
            public NativeList<TerrainVertex> Vertices;
            public NativeList<uint> Indices;
            public float3 BoundsMin = new float3(float.MaxValue);
            public float3 BoundsMax = new float3(float.MinValue);
            public TerrainSectionRenderer Renderer;
            public IntPtr Token;
            public bool Dirty;
        }

        private sealed class LoadSlot
        {
            public readonly ChunkReadRequest Request = new ChunkReadRequest();
            public TerrainChunkMesh Mesh = TerrainChunkMesh.Create(Allocator.Persistent);
            public NativeArray<int> Ok = new NativeArray<int>(1, Allocator.Persistent);
            public JobHandle Decode;
            public int Tile = -1;
            public IntPtr Token;
        }

        /// <summary>Creates the layer for the far tiles an archive holds.</summary>
        /// <param name="source">Reads the tiles (far tile coordinates are passed as chunk coordinates).</param>
        /// <param name="tiles">Every far tile in the archive.</param>
        /// <param name="tileChunks">Far tile edge in chunks (from <see cref="BakeLayers.FarTileChunks"/>).</param>
        /// <param name="parent">Parent of the tile renderers.</param>
        /// <param name="material">Terrain material; the layer uses its own copy with <see cref="Keyword"/> enabled.</param>
        /// <param name="farDistance">Tiles within this distance of an interest source are loaded and drawn.</param>
        /// <param name="maskReach">
        /// How far from an interest source chunks can be shown (visual radius plus unload margin); sizes the chunk mask.
        /// </param>
        /// <param name="layer">Unity layer of the renderers.</param>
        /// <param name="scope">Optional native memory scope.</param>
        /// <param name="groupTiles">Far tiles per draw group edge.</param>
        /// <param name="hideFlags">Hide flags of the created objects (the editor's Streaming Preview uses DontSave).</param>
        public FarTerrainLayer(IChunkSource source, IReadOnlyList<int2> tiles, int tileChunks, Transform parent, Material material, float farDistance,
            float maskReach, int layer = 0, NativeScope scope = null, int groupTiles = 2, HideFlags hideFlags = HideFlags.None)
        {
            _hideFlags = hideFlags;
            GroupTiles = math.max(1, groupTiles);
            _source = source;
            _scope = scope;
            _layer = layer;
            TileChunks = math.max(1, tileChunks);
            _archiveLayer = BakeLayers.FarTerrain(TileChunks);
            TerrainVertex.FillLayout(_layout);
            ChunkGrid grid = source.Grid;
            TileWorldSize = TileChunks * grid.ChunkWorldSize;
            _farDistance = math.max(0f, farDistance);
            _drop = 4f * grid.VoxelSize;

            var go = new GameObject("Distant Terrain") { hideFlags = hideFlags };
            go.layer = layer;
            _root = go.transform;
            _root.SetParent(parent, false);

            _tiles = new Tile[tiles.Count];
            for (int i = 0; i < _tiles.Length; i++)
            {
                int2 c = tiles[i];
                var data = new List<int2>(TileChunks * TileChunks);
                for (int z = 0; z < TileChunks; z++)
                {
                    for (int x = 0; x < TileChunks; x++)
                    {
                        int2 chunk = c * TileChunks + new int2(x, z);
                        if (source.HasChunk(new ChunkCoord(chunk), BakeLayers.Terrain))
                        {
                            data.Add(chunk);
                        }
                    }
                }

                _tiles[i] = new Tile
                {
                    Coord = c,
                    Rect = new float4((float2)c * TileWorldSize, (float2)(c + 1) * TileWorldSize),
                    DataChunks = data.ToArray(),
                };
            }

            var groups = new Dictionary<int2, Group>();
            foreach (Tile t in _tiles)
            {
                int2 g = CoordMath.FloorDiv(t.Coord, GroupTiles);
                if (!groups.TryGetValue(g, out Group group))
                {
                    group = new Group { Coord = g, Origin = new float3(g.x * GroupTiles * TileWorldSize, 0f, g.y * GroupTiles * TileWorldSize) };
                    groups.Add(g, group);
                }

                group.TileCount++;
                t.Group = group;
            }

            _groups = new Group[groups.Count];
            groups.Values.CopyTo(_groups, 0);

            _material = new Material(material) { name = "LPW Distant Terrain", hideFlags = HideFlags.DontSave };
            _material.EnableKeyword(Keyword);
            _material.SetFloat(DepthOffsetId, 1f);
            _material.SetFloat(FarDropId, _drop);
            _grid = grid;
            _maskReach = math.max(0f, maskReach);
            CreateMask();

            _slots = new LoadSlot[2];
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i] = new LoadSlot();
                if (_scope != null)
                {
                    _slots[i].Token = _scope.TrackContainer("Streaming.FarTerrainLoad", 0);
                }
            }
        }

        /// <summary>Far tiles per draw group edge (default 2: one renderer per 2 × 2 tiles).</summary>
        public int GroupTiles { get; }

        /// <summary>Number of draw groups (one renderer each once loaded).</summary>
        public int GroupCount => _groups.Length;

        /// <summary>Far tile edge in chunks.</summary>
        public int TileChunks { get; }

        /// <summary>Far tile edge in metres.</summary>
        public float TileWorldSize { get; }

        /// <summary>Tiles within this distance (metres, to the nearest point of the tile) of an interest source are drawn.</summary>
        public float FarDistance
        {
            get => _farDistance;
            set
            {
                float far = math.max(0f, value);
                if (far == _farDistance)
                {
                    return;
                }

                _farDistance = far;
                CreateMask();
                _maskVersion = -1;
                _scannedInterests = -1;
            }
        }

        /// <summary>
        /// How far from an interest source chunks can be shown (visual radius plus unload margin). Sizes the chunk mask
        /// and the drop; set it when the visual radius changes at runtime (T-21). A larger mask is created only when needed.
        /// </summary>
        public float MaskReach
        {
            get => _maskReach;
            set
            {
                value = math.max(0f, value);
                if (value == _maskReach)
                {
                    return;
                }

                _maskReach = value;
                CreateMask();
                _maskVersion = -1;
                _scannedInterests = -1;
            }
        }

        /// <summary>
        /// Metres the proxy is lowered, so it meets loaded chunks below their edge (default 4 voxels). Applies in full
        /// within the loaded radius around the first interest source and fades out to twice that distance, so the far
        /// silhouette keeps its true height.
        /// </summary>
        public float Drop
        {
            get => _drop;
            set
            {
                _drop = math.max(0f, value);
                _material.SetFloat(FarDropId, _drop);
            }
        }

        /// <summary>The proxy material (the terrain material with <see cref="Keyword"/>).</summary>
        public Material Material => _material;

        /// <summary>Number of far tiles in the archive.</summary>
        public int TileCount => _tiles.Length;

        /// <summary>Number of far tiles loaded so far (they stay loaded).</summary>
        public int LoadedTileCount { get; private set; }

        /// <summary>Number of draw groups currently drawn (loaded, in range and not covered by loaded chunks): one draw call each per pass.</summary>
        public int DrawnGroupCount { get; private set; }

        /// <summary>Triangles of the drawn groups.</summary>
        public long DrawnTriangleCount { get; private set; }

        /// <summary>Triangles of all loaded tiles.</summary>
        public long LoadedTriangleCount { get; private set; }

        /// <summary>Main-thread time of the last <see cref="Tick"/> in milliseconds.</summary>
        public double LastTickMilliseconds { get; private set; }

        /// <summary>True when every tile within the far distance has loaded.</summary>
        public bool IsReady => _queue.Count == 0 && !AnySlotBusy();

        /// <summary>Fraction of the tiles within range that have loaded (1 when there are none).</summary>
        public float Progress
        {
            get
            {
                int inRange = 0;
                int loaded = 0;
                for (int i = 0; i < _tiles.Length; i++)
                {
                    if (_tiles[i].Requested)
                    {
                        inRange++;
                        loaded += _tiles[i].Loaded ? 1 : 0;
                    }
                }

                return inRange == 0 ? 1f : (float)loaded / inRange;
            }
        }

        /// <summary>The renderer of a draw group (null before its first tile loads), 0 to <see cref="GroupCount"/> - 1.</summary>
        public MeshRenderer GetGroupRenderer(int index) => _groups[index].Renderer?.Renderer;

        /// <summary>
        /// Per frame, after the chunk streamer: queues tiles that came within range, uploads finished loads and
        /// refreshes the mask when the set of shown chunks changed. Allocation-free.
        /// </summary>
        /// <param name="interests">Interest sources the far distance is measured from.</param>
        /// <param name="near">The chunk terrain layer the proxy steps aside for; null shows the proxy everywhere.</param>
        public void Tick(InterestSet interests, TerrainVisualLayer near)
        {
            if (_disposed)
            {
                return;
            }

            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            bool visibilityChanged = ScanRange(interests);
            if (PollLoads())
            {
                UploadGroups();
                visibilityChanged = true;
            }

            StartLoads();
            int version = near != null ? near.ActiveVersion : 0;
            if (version != _maskVersion)
            {
                _maskVersion = version;
                RebuildMask(near);
                visibilityChanged = true;
            }

            if (visibilityChanged)
            {
                UpdateVisibility();
            }

            LastTickMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        /// <summary>Completes loads in flight and destroys the renderers, material and mask.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (LoadSlot slot in _slots)
            {
                if (slot.Tile >= 0)
                {
                    slot.Decode.Complete();
                    _source.EndRead(slot.Request);
                }

                slot.Request.Dispose();
                slot.Mesh.Dispose();
                slot.Ok.Dispose();
                if (_scope != null)
                {
                    _scope.UntrackContainer(slot.Token);
                }
            }

            foreach (Group g in _groups)
            {
                g.Renderer?.Destroy();
                g.Renderer = null;
                FreeGroupData(g);
            }

            DestroyObject(_material);
            DestroyObject(_mask);
            _maskPixels.Dispose();
            if (_root != null)
            {
                DestroyObject(_root.gameObject);
            }
        }

        /// <summary>
        /// Sizes the toroidal chunk mask: wide enough that a proxy pixel within the far distance never reads the cell of
        /// a shown chunk on the other side of the viewer. Recreated only if the size changes.
        /// </summary>
        private void CreateMask()
        {
            float reach = _farDistance + TileWorldSize * 1.5f + _maskReach;
            int size = math.clamp(math.ceilpow2((int)math.ceil(reach / _grid.ChunkWorldSize) + 2), 16, 1024);
            if (_mask == null || _maskMask + 1 != size)
            {
                if (_mask != null)
                {
                    DestroyObject(_mask);
                    _maskPixels.Dispose();
                }

                _maskMask = size - 1;
                _mask = new Texture2D(size, size, TextureFormat.R8, false, true)
                {
                    name = "LPW Distant Terrain Mask",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Repeat,
                    hideFlags = HideFlags.DontSave,
                };
                _maskPixels = new NativeArray<byte>(size * size, Allocator.Persistent);
                _mask.SetPixelData(_maskPixels, 0);
                _mask.Apply(false, false);
                _material.SetTexture(FarMaskId, _mask);
            }

            // Full drop up to where chunks can be shown, fading to none at twice that distance from the interest source.
            float dropReach = math.max(_grid.ChunkWorldSize, _maskReach);
            _material.SetVector(FarMaskInfoId, new Vector4(1f / _grid.ChunkWorldSize, _maskMask, dropReach, 1f / dropReach));
        }

        private bool ScanRange(InterestSet interests)
        {
            // Re-check the ranges only when a source moved by an eighth of a tile or the set changed.
            float3 first = float3.zero;
            int active = 0;
            for (int i = 0; i < interests.Count; i++)
            {
                if (interests[i].IsActive)
                {
                    if (active == 0)
                    {
                        first = interests.WorldPosition(i);
                    }

                    active++;
                }
            }

            // The drop is centred on the first interest source (the loaded area); a material property, no allocation.
            if (active > 0 && math.any(first.xz != _center))
            {
                _center = first.xz;
                _material.SetVector(FarCenterId, new Vector4(_center.x, _center.y, 0f, 0f));
            }

            if (interests.Version == _scannedInterests && active <= 1 && math.distancesq(first.xz, _scannedPosition.xz) < math.square(TileWorldSize * 0.125f))
            {
                return false;
            }

            _scannedInterests = interests.Version;
            _scannedPosition = first;
            float far2 = _farDistance * _farDistance;
            bool changed = false;
            for (int t = 0; t < _tiles.Length; t++)
            {
                Tile tile = _tiles[t];
                bool inRange = false;
                for (int i = 0; i < interests.Count && !inRange && _farDistance > 0f; i++)
                {
                    IInterestSource s = interests[i];
                    if (s.IsActive)
                    {
                        float2 p = interests.WorldPosition(s).xz;
                        float2 d = math.max(math.max(tile.Rect.xy - p, p - tile.Rect.zw), 0f);
                        inRange = math.lengthsq(d) <= far2;
                    }
                }

                if (inRange != tile.InRange)
                {
                    tile.InRange = inRange;
                    changed = true;
                }

                if (inRange && !tile.Requested)
                {
                    tile.Requested = true;
                    _queue.Add(t);
                }
            }

            return changed;
        }

        private void StartLoads()
        {
            for (int i = 0; i < _slots.Length && _queue.Count > 0; i++)
            {
                LoadSlot slot = _slots[i];
                if (slot.Tile >= 0)
                {
                    continue;
                }

                int t = _queue[_queue.Count - 1];
                _queue.RemoveAt(_queue.Count - 1);
                slot.Tile = t;
                slot.Ok[0] = 0;
                JobHandle read = _source.BeginRead(slot.Request, new ChunkCoord(_tiles[t].Coord), _archiveLayer);
                slot.Decode = new DecodeJob { Raw = slot.Request.Raw, Mesh = slot.Mesh, Ok = slot.Ok }.Schedule(read);
            }
        }

        private bool PollLoads()
        {
            bool uploaded = false;
            for (int i = 0; i < _slots.Length; i++)
            {
                LoadSlot slot = _slots[i];
                if (slot.Tile < 0 || !slot.Decode.IsCompleted)
                {
                    continue;
                }

                slot.Decode.Complete();
                _source.EndRead(slot.Request);
                Tile tile = _tiles[slot.Tile];
                slot.Tile = -1;
                tile.Loaded = true;
                LoadedTileCount++;
                tile.Group.LoadedTiles++;
                if (slot.Ok[0] != 0 && slot.Mesh.Sections.Length > 0)
                {
                    Append(tile, slot.Mesh);
                }

                uploaded = true;

                if (_scope != null)
                {
                    _scope.UpdateContainer(slot.Token, slot.Mesh.Vertices.Capacity * (long)UnsafeUtility.SizeOf<TerrainVertex>());
                }
            }

            return uploaded;
        }

        /// <summary>Adds a loaded tile's mesh to its group (positions moved to the group origin).</summary>
        private void Append(Tile tile, TerrainChunkMesh data)
        {
            Group g = tile.Group;
            if (!g.Vertices.IsCreated)
            {
                g.Vertices = new NativeList<TerrainVertex>(4096, Allocator.Persistent);
                g.Indices = new NativeList<uint>(12288, Allocator.Persistent);
                if (_scope != null)
                {
                    g.Token = _scope.TrackContainer("Streaming.FarTerrainGroup", 0);
                }
            }

            float3 offset = new float3(tile.Rect.x, 0f, tile.Rect.y) - g.Origin;
            for (int sIndex = 0; sIndex < data.Sections.Length; sIndex++)
            {
                TerrainSectionInfo s = data.Sections[sIndex];
                float3 sectionOffset = offset + new float3(0f, s.SectionY * _source.Grid.VoxelSize, 0f);
                uint baseVertex = (uint)g.Vertices.Length;
                for (int v = 0; v < s.VertexCount; v++)
                {
                    TerrainVertex vertex = data.Vertices[s.VertexStart + v];
                    vertex.Position += sectionOffset;
                    g.Vertices.Add(vertex);
                }

                int indexCount = s.IndexCount + s.SkirtIndexCount;
                for (int k = 0; k < indexCount; k++)
                {
                    uint index = s.Wide ? data.Indices32[s.IndexStart + k] : data.Indices16[s.IndexStart + k];
                    g.Indices.Add(baseVertex + index);
                }

                g.BoundsMin = math.min(g.BoundsMin, s.BoundsMin + sectionOffset);
                g.BoundsMax = math.max(g.BoundsMax, s.BoundsMax + sectionOffset);
                LoadedTriangleCount += indexCount / 3;
            }

            g.Dirty = true;
            if (_scope != null)
            {
                _scope.UpdateContainer(g.Token, g.Vertices.Capacity * (long)UnsafeUtility.SizeOf<TerrainVertex>() + g.Indices.Capacity * 4L);
            }
        }

        /// <summary>Uploads groups that received tiles; frees a group's CPU copy once all its tiles are in.</summary>
        private void UploadGroups()
        {
            foreach (Group g in _groups)
            {
                if (g.Dirty && g.Vertices.IsCreated && g.Indices.Length > 0)
                {
                    g.Dirty = false;
                    if (g.Renderer == null)
                    {
                        g.Renderer = new TerrainSectionRenderer(_root, _material, _hideFlags, _layer, ShadowCastingMode.Off);
                        g.Renderer.GameObject.name = "Far Terrain Group";
                        g.Renderer.Renderer.receiveShadows = false;
                        g.Renderer.Renderer.enabled = false;
                    }

                    Mesh mesh = g.Renderer.Mesh;
                    mesh.SetVertexBufferParams(g.Vertices.Length, _layout);
                    mesh.SetVertexBufferData(g.Vertices.AsArray(), 0, 0, g.Vertices.Length, 0, Flags);
                    mesh.SetIndexBufferParams(g.Indices.Length, IndexFormat.UInt32);
                    mesh.SetIndexBufferData(g.Indices.AsArray(), 0, 0, g.Indices.Length, Flags);

                    // The drop moves the surface down: widen the bounds so culling never drops a visible group.
                    float3 size = g.BoundsMax - g.BoundsMin + new float3(0f, 2f * _drop + 1f, 0f);
                    var bounds = new Bounds((g.BoundsMin + g.BoundsMax) * 0.5f, size);
                    mesh.subMeshCount = 1;
                    mesh.SetSubMesh(0, new SubMeshDescriptor(0, g.Indices.Length) { bounds = bounds, vertexCount = g.Vertices.Length }, Flags);
                    mesh.bounds = bounds;
                    g.Renderer.Show(new int3(g.Coord.x, 0, g.Coord.y), g.Origin);
                }

                if (!g.Dirty && g.LoadedTiles == g.TileCount)
                {
                    FreeGroupData(g);
                }
            }
        }

        private void FreeGroupData(Group g)
        {
            if (!g.Vertices.IsCreated)
            {
                return;
            }

            g.Vertices.Dispose();
            g.Indices.Dispose();
            if (_scope != null)
            {
                _scope.UntrackContainer(g.Token);
            }
        }

        private void RebuildMask(TerrainVisualLayer near)
        {
            byte* p = (byte*)_maskPixels.GetUnsafePtr();
            UnsafeUtility.MemClear(p, _maskPixels.Length);
            int size = _maskMask + 1;
            if (near != null)
            {
                for (int i = 0; i < near.ActiveChunkCount; i++)
                {
                    int2 c = near.GetActiveChunk(i).Value & _maskMask;
                    p[c.y * size + c.x] = 255;
                }
            }

            _mask.SetPixelData(_maskPixels, 0);
            _mask.Apply(false, false);
            for (int t = 0; t < _tiles.Length; t++)
            {
                Tile tile = _tiles[t];
                bool covered = near != null;
                for (int i = 0; i < tile.DataChunks.Length && covered; i++)
                {
                    int2 c = tile.DataChunks[i] & _maskMask;
                    covered = p[c.y * size + c.x] != 0;
                }

                tile.Covered = covered;
            }
        }

        private void UpdateVisibility()
        {
            int drawn = 0;
            long triangles = 0;
            foreach (Group g in _groups)
            {
                if (g.Renderer == null)
                {
                    continue;
                }

                bool inRange = false;
                bool covered = true;
                foreach (Tile t in _tiles)
                {
                    if (t.Group == g)
                    {
                        inRange |= t.InRange;
                        covered &= t.Covered || !t.Loaded;
                    }
                }

                bool draw = inRange && !covered;
                MeshRenderer r = g.Renderer.Renderer;
                if (r.enabled != draw)
                {
                    r.enabled = draw;
                }

                if (draw)
                {
                    drawn++;
                    triangles += g.Renderer.Mesh.GetIndexCount(0) / 3;
                }
            }

            DrawnGroupCount = drawn;
            DrawnTriangleCount = triangles;
        }

        private bool AnySlotBusy()
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i].Tile >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static void DestroyObject(Object obj)
        {
            if (obj == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Object.Destroy(obj);
            }
            else
            {
                Object.DestroyImmediate(obj);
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
