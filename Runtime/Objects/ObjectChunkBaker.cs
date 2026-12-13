using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Streaming.Instancing;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>
    /// Cuts a world's placed objects into chunk blobs (T-29, CH-05): every record goes to each chunk its bounds overlap
    /// (flagged shared when there are several), and the Merged objects of a chunk are combined per material, layer and
    /// shadow mode in a Burst job. Runs in the editor bake (mesh data is read on the main thread).
    /// </summary>
    public sealed class ObjectChunkBaker : IDisposable
    {
        /// <summary>Bumped when the blob content changes for the same input.</summary>
        public const int Revision = 3; // 2: blob v2 with GameObject-mode prefab, layer and tag (T-30); 3: merge ranges (T-33)

        private readonly ChunkGrid _grid;
        private readonly Dictionary<ChunkCoord, List<int>> _chunkRecords = new Dictionary<ChunkCoord, List<int>>();
        private readonly Dictionary<ChunkCoord, ulong> _hashes = new Dictionary<ChunkCoord, ulong>();
        private readonly List<ChunkCoord> _chunks = new List<ChunkCoord>();
        private readonly List<bool> _shared = new List<bool>();
        private readonly Dictionary<(Mesh, int), int4> _ranges = new Dictionary<(Mesh, int), int4>();
        private readonly Dictionary<Mesh, int> _meshStarts = new Dictionary<Mesh, int>();
        private WorldObjectRegistry _registry;
        private NativeList<ObjectVertex> _sourceVertices;
        private NativeList<uint> _sourceIndices;
        private NativeList<byte> _raw;
        private NativeList<byte> _output;

        /// <summary>Creates a baker for a chunk grid.</summary>
        public ObjectChunkBaker(ChunkGrid grid)
        {
            _grid = grid;
            _sourceVertices = new NativeList<ObjectVertex>(4096, Allocator.Persistent);
            _sourceIndices = new NativeList<uint>(8192, Allocator.Persistent);
            _raw = new NativeList<byte>(1 << 16, Allocator.Persistent);
            _output = new NativeList<byte>(1 << 16, Allocator.Persistent);
        }

        /// <summary>Chunks with at least one object, sorted by Z then X.</summary>
        public IReadOnlyList<ChunkCoord> Chunks => _chunks;

        /// <summary>Uncompressed blob of the last <see cref="Bake"/>.</summary>
        public NativeArray<byte> LastRawBlob => _raw.AsArray();

        /// <summary>Assigns the registry's records (Merged, Instanced and GameObject) to chunks and hashes each chunk.</summary>
        public void Prepare(WorldObjectRegistry registry)
        {
            _registry = registry;
            _chunkRecords.Clear();
            _hashes.Clear();
            _chunks.Clear();
            _shared.Clear();
            if (registry == null)
            {
                return;
            }

            IReadOnlyList<ObjectRecord> records = registry.Records;
            for (int r = 0; r < records.Count; r++)
            {
                ChunkRange(_grid, records[r].Bounds, out int2 min, out int2 max);
                _shared.Add(math.any(max != min));
                if (records[r].Mode == ObjectBatchMode.GameObject && records[r].LoadRule != Streaming.Assets.ElementLoadRule.WithChunk)
                {
                    continue; // by distance and always: the prefab registry's global placements (T-30)
                }

                for (int z = min.y; z <= max.y; z++)
                {
                    for (int x = min.x; x <= max.x; x++)
                    {
                        var chunk = new ChunkCoord(new int2(x, z));
                        if (!_chunkRecords.TryGetValue(chunk, out List<int> list))
                        {
                            list = new List<int>(8);
                            _chunkRecords.Add(chunk, list);
                            _chunks.Add(chunk);
                        }

                        list.Add(r);
                    }
                }
            }

            _chunks.Sort((a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X));
            foreach (ChunkCoord chunk in _chunks)
            {
                List<int> list = _chunkRecords[chunk];
                list.Sort((a, b) => records[a].Key.CompareTo(records[b].Key));
                _hashes[chunk] = HashChunk(chunk, list);
            }
        }

        /// <summary>Content hash of a chunk (0 if it has no objects).</summary>
        public ulong ChunkHash(ChunkCoord chunk) => _hashes.TryGetValue(chunk, out ulong h) ? h : 0UL;

        /// <summary>Records assigned to a chunk (indices into the registry's records), sorted by key.</summary>
        public IReadOnlyList<int> RecordsOf(ChunkCoord chunk) => _chunkRecords.TryGetValue(chunk, out List<int> list) ? list : (IReadOnlyList<int>)Array.Empty<int>();

        /// <summary>True if a record overlaps more than one chunk.</summary>
        public bool IsShared(int record) => _shared[record];

        /// <summary>True if a record is merged into its chunk's meshes (Merged mode, inside one chunk, mergeable prototype).</summary>
        public bool IsMerged(int record)
        {
            ObjectRecord r = _registry.Records[record];
            return r.Mode == ObjectBatchMode.Merged && !_shared[record] && r.Prototype >= 0 && _registry.Prototypes[r.Prototype].Mergeable;
        }

        /// <summary>
        /// Bakes one chunk and returns its LZ4-compressed blob (empty if the chunk has no objects). The array is valid
        /// until the next call.
        /// </summary>
        public NativeArray<byte> Bake(ChunkCoord chunk, out ChunkBakeStats stats)
        {
            stats = default;
            _raw.Clear();
            _output.Clear();
            if (_registry == null || !_chunkRecords.TryGetValue(chunk, out List<int> list))
            {
                return _output.AsArray();
            }

            IReadOnlyList<ObjectRecord> records = _registry.Records;
            IReadOnlyList<ObjectPrototype> prototypes = _registry.Prototypes;
            var origin = new float3(chunk.X * _grid.ChunkWorldSize, 0f, chunk.Z * _grid.ChunkWorldSize);
            var instances = new NativeList<ObjectInstanceData>(list.Count, Allocator.TempJob);
            var sections = new List<ObjectSection>(4);
            var sectionKeys = new List<int4>(4);
            var sectionPieces = new List<List<MergePiece>>(4);
            try
            {
                foreach (int r in list)
                {
                    ObjectRecord record = records[r];
                    bool shared = _shared[r];
                    bool merged = IsMerged(r);
                    var mode = record.Mode == ObjectBatchMode.Merged && !merged ? ObjectBatchMode.Instanced : record.Mode;
                    Bounds b = record.Bounds;
                    Matrix4x4 m = record.LocalToWorld;
                    instances.Add(new ObjectInstanceData
                    {
                        Key = record.Key,
                        Prototype = record.Prototype,
                        Mode = (byte)mode,
                        Flags = (byte)((shared ? ObjectInstanceFlags.Shared : 0) | (mode == ObjectBatchMode.GameObject && !record.Active ? ObjectInstanceFlags.Inactive : 0)),
                        Layer = (byte)math.clamp(record.Layer, 0, 31),
                        Prefab = mode == ObjectBatchMode.GameObject ? record.PrefabIndex : -1,
                        Tag = mode == ObjectBatchMode.GameObject ? record.TagIndex : -1,
                        Matrix = new PackedMatrix { C0 = ((float4)m.GetColumn(0)).xyz, C1 = ((float4)m.GetColumn(1)).xyz, C2 = ((float4)m.GetColumn(2)).xyz, C3 = ((float4)m.GetColumn(3)).xyz },
                        Center = b.center,
                        Radius = math.max(0.01f, b.extents.magnitude),
                    });

                    if (!merged)
                    {
                        continue;
                    }

                    ObjectPrototype proto = prototypes[record.Prototype];
                    if (proto.Lods.Count == 0)
                    {
                        continue;
                    }

                    foreach (ObjectMeshPart part in proto.Lods[0].Parts)
                    {
                        int material = _registry.MergedMaterialIndex(part.Material);
                        if (material < 0 || !TryGetRange(part.Mesh, part.SubMesh, out int4 range))
                        {
                            continue;
                        }

                        var key = new int4(material, proto.Layer, (int)proto.Shadows, proto.ReceiveShadows ? 1 : 0);
                        int s = sectionKeys.IndexOf(key);
                        if (s < 0)
                        {
                            s = sectionKeys.Count;
                            sectionKeys.Add(key);
                            sectionPieces.Add(new List<MergePiece>(8));
                            sections.Add(new ObjectSection { Material = key.x, Layer = key.y, Shadows = key.z, ReceiveShadows = key.w });
                        }

                        float4x4 toChunk = math.mul(float4x4.Translate(-origin), (float4x4)(m * part.LocalToRoot));
                        sectionPieces[s].Add(new MergePiece
                        {
                            Key = record.Key,
                            SourceVertex = range.x, VertexCount = range.y, SourceIndex = range.z, IndexCount = range.w, Matrix = toChunk,
                            NormalMatrix = math.transpose(math.inverse(new float3x3(toChunk))), Flip = math.determinant(new float3x3(toChunk)) < 0f ? 1 : 0,
                        });
                    }
                }

                // Lay out sections and pieces.
                var pieces = new NativeList<MergePiece>(16, Allocator.TempJob);
                int vertices = 0, indices = 0;
                for (int s = 0; s < sections.Count; s++)
                {
                    ObjectSection section = sections[s];
                    section.VertexStart = vertices;
                    section.IndexStart = indices;
                    int local = 0;
                    foreach (MergePiece piece in sectionPieces[s])
                    {
                        MergePiece p = piece;
                        p.Section = s;
                        p.TargetVertex = vertices + local;
                        p.TargetIndex = indices + section.IndexCount;
                        p.BaseVertex = local;
                        pieces.Add(p);
                        local += p.VertexCount;
                        section.IndexCount += p.IndexCount;
                    }

                    section.VertexCount = local;
                    vertices += local;
                    indices += section.IndexCount;
                    sections[s] = section;
                }

                var sectionArray = new NativeArray<ObjectSection>(sections.Count, Allocator.TempJob);
                for (int s = 0; s < sections.Count; s++)
                {
                    sectionArray[s] = sections[s];
                }

                var counts = new NativeArray<int>(2, Allocator.TempJob);
                try
                {
                    new EncodeJob
                    {
                        RangeCount = pieces.Length,
                        Instances = instances.AsArray(), Sections = sectionArray, Pieces = pieces.AsArray(), SourceVertices = _sourceVertices.AsArray(),
                        SourceIndices = _sourceIndices.AsArray(), Origin = origin, VertexCount = vertices, IndexCount = indices, Raw = _raw, Output = _output, Stats = counts,
                    }.Run();
                }
                finally
                {
                    pieces.Dispose();
                    sectionArray.Dispose();
                    counts.Dispose();
                }

                stats.RawBytes = _raw.Length;
                stats.CompressedBytes = _output.Length;
                stats.Instances = list.Count;
                stats.Sections = sections.Count;
                stats.Vertices = vertices;
                stats.Triangles = indices / 3;
                return _output.AsArray();
            }
            finally
            {
                instances.Dispose();
            }
        }

        /// <summary>The chunks (inclusive) whose XZ squares a bounds overlaps; a bounds ending exactly on a chunk edge does not reach the next chunk.</summary>
        public static void ChunkRange(ChunkGrid grid, Bounds bounds, out int2 min, out int2 max)
        {
            float size = grid.ChunkWorldSize;
            var lo = new float2(bounds.min.x, bounds.min.z);
            var hi = new float2(bounds.max.x, bounds.max.z);
            min = (int2)math.floor(lo / size);
            max = math.max(min, (int2)math.floor((hi - 1e-4f) / size));
        }

        /// <summary>Frees native memory.</summary>
        public void Dispose()
        {
            if (_raw.IsCreated)
            {
                _raw.Dispose();
                _output.Dispose();
                _sourceVertices.Dispose();
                _sourceIndices.Dispose();
            }
        }

        private ulong HashChunk(ChunkCoord chunk, List<int> list)
        {
            var hash = new Hash128();
            hash.Append(Revision);
            hash.Append(_grid.GetHashCode());
            hash.Append(chunk.X);
            hash.Append(chunk.Z);
            foreach (int r in list)
            {
                ObjectRecord record = _registry.Records[r];
                hash.Append(record.Guid ?? "");
                hash.Append(record.Prototype);
                hash.Append(record.Prototype >= 0 ? _registry.Prototypes[record.Prototype].Hash : "");
                hash.Append((int)record.Mode);
                hash.Append(_shared[r] ? 1 : 0);
                hash.Append(record.PrefabIndex);
                hash.Append(record.TagIndex);
                hash.Append(record.Layer);
                hash.Append(record.Active ? 1 : 0);
                for (int i = 0; i < 16; i++)
                {
                    hash.Append(record.LocalToWorld[i]);
                }

                if (IsMerged(r))
                {
                    foreach (ObjectMeshPart part in _registry.Prototypes[record.Prototype].Lods[0].Parts)
                    {
                        hash.Append(_registry.MergedMaterialIndex(part.Material));
                    }
                }
            }

            string text = hash.ToString();
            ulong h = 1469598103934665603UL;
            foreach (char c in text)
            {
                h = (h ^ c) * 1099511628211UL;
            }

            return h == 0UL ? 1UL : h;
        }

        /// <summary>Source range of a submesh: x = first vertex, y = vertex count, z = first index, w = index count (indices relative to x).</summary>
        private bool TryGetRange(Mesh mesh, int subMesh, out int4 range)
        {
            range = default;
            if (mesh == null || subMesh < 0 || subMesh >= mesh.subMeshCount)
            {
                return false;
            }

            if (_ranges.TryGetValue((mesh, subMesh), out range))
            {
                return range.y > 0 && range.w > 0;
            }

            if (!_meshStarts.TryGetValue(mesh, out int start))
            {
                start = _sourceVertices.Length;
                _meshStarts.Add(mesh, start);
                Vector3[] positions = mesh.vertices;
                Vector3[] normals = mesh.normals;
                Vector2[] uvs = mesh.uv;
                Color32[] colors = mesh.colors32;
                for (int i = 0; i < positions.Length; i++)
                {
                    Color32 c = i < colors.Length ? colors[i] : new Color32(255, 255, 255, 255);
                    _sourceVertices.Add(new ObjectVertex
                    {
                        Position = positions[i],
                        Normal = i < normals.Length ? (float3)normals[i] : new float3(0f, 1f, 0f),
                        Uv = i < uvs.Length ? (float2)uvs[i] : float2.zero,
                        Color = (uint)c.r | ((uint)c.g << 8) | ((uint)c.b << 16) | ((uint)c.a << 24),
                    });
                }
            }

            UnityEngine.Rendering.SubMeshDescriptor d = mesh.GetSubMesh(subMesh);
            if (d.topology != MeshTopology.Triangles || d.vertexCount <= 0)
            {
                _ranges[(mesh, subMesh)] = default;
                return false;
            }

            int indexStart = _sourceIndices.Length;
            int[] source = mesh.GetIndices(subMesh, true);
            for (int i = 0; i < source.Length; i++)
            {
                _sourceIndices.Add((uint)(source[i] - d.firstVertex));
            }

            range = new int4(start + d.firstVertex, d.vertexCount, indexStart, source.Length);
            _ranges[(mesh, subMesh)] = range;
            return range.y > 0 && range.w > 0;
        }

        private struct MergePiece
        {
            public int SourceVertex;
            public int VertexCount;
            public int SourceIndex;
            public int IndexCount;
            public int Section;
            public int TargetVertex;
            public int TargetIndex;
            public int BaseVertex;
            public int Flip;
            public ulong Key;
            public float4x4 Matrix;
            public float3x3 NormalMatrix;
        }

        [BurstCompile]
        private unsafe struct EncodeJob : IJob
        {
            [ReadOnly] public NativeArray<ObjectInstanceData> Instances;
            [ReadOnly] public NativeArray<ObjectSection> Sections;
            [ReadOnly] public NativeArray<MergePiece> Pieces;
            [ReadOnly] public NativeArray<ObjectVertex> SourceVertices;
            [ReadOnly] public NativeArray<uint> SourceIndices;
            public float3 Origin;
            public int VertexCount;
            public int IndexCount;
            public int RangeCount;
            public NativeList<byte> Raw;
            public NativeList<byte> Output;
            public NativeArray<int> Stats;

            public void Execute()
            {
                int n = Instances.Length, s = Sections.Length;
                Raw.ResizeUninitialized(ObjectBlob.RawSize(n, s, VertexCount, IndexCount, RangeCount));
                byte* dst = (byte*)Raw.GetUnsafePtr();
                var header = new ObjectBlobHeader
                {
                    Magic = ObjectBlobHeader.MagicValue, Version = ObjectBlobHeader.CurrentVersion, InstanceCount = n, SectionCount = s, VertexCount = VertexCount,
                    IndexCount = IndexCount, RangeCount = RangeCount, Origin = Origin,
                };
                UnsafeUtility.MemCpy(dst, UnsafeUtility.AddressOf(ref header), ObjectBlobHeader.Size);
                byte* p = dst + ObjectBlobHeader.Size;
                UnsafeUtility.MemCpy(p, Instances.GetUnsafeReadOnlyPtr(), (long)n * ObjectInstanceData.Size);
                p += n * ObjectInstanceData.Size;
                var sections = (ObjectSection*)p;
                UnsafeUtility.MemCpy(p, Sections.GetUnsafeReadOnlyPtr(), (long)s * ObjectSection.Size);
                p += s * ObjectSection.Size;
                var vertices = (ObjectVertex*)p;
                var indices = (uint*)(p + (long)VertexCount * ObjectVertex.Size);
                var ranges = (ObjectMergeRange*)(indices + IndexCount);
                for (int i = 0; i < s; i++)
                {
                    sections[i].BoundsMin = new float3(float.MaxValue);
                    sections[i].BoundsMax = new float3(float.MinValue);
                }

                for (int k = 0; k < Pieces.Length; k++)
                {
                    MergePiece piece = Pieces[k];
                    float3 lo = new float3(float.MaxValue), hi = new float3(float.MinValue);
                    for (int v = 0; v < piece.VertexCount; v++)
                    {
                        ObjectVertex source = SourceVertices[piece.SourceVertex + v];
                        source.Position = math.transform(piece.Matrix, source.Position);
                        source.Normal = math.normalizesafe(math.mul(piece.NormalMatrix, source.Normal), new float3(0f, 1f, 0f));
                        vertices[piece.TargetVertex + v] = source;
                        lo = math.min(lo, source.Position);
                        hi = math.max(hi, source.Position);
                    }

                    sections[piece.Section].BoundsMin = math.min(sections[piece.Section].BoundsMin, lo);
                    sections[piece.Section].BoundsMax = math.max(sections[piece.Section].BoundsMax, hi);
                    ranges[k] = new ObjectMergeRange
                    {
                        Key = piece.Key, Section = piece.Section, IndexStart = piece.TargetIndex - Sections[piece.Section].IndexStart, IndexCount = piece.IndexCount,
                    };
                    uint baseVertex = (uint)piece.BaseVertex;
                    for (int i = 0; i + 2 < piece.IndexCount; i += 3)
                    {
                        uint a = SourceIndices[piece.SourceIndex + i] + baseVertex;
                        uint b = SourceIndices[piece.SourceIndex + i + 1] + baseVertex;
                        uint c = SourceIndices[piece.SourceIndex + i + 2] + baseVertex;
                        int t = piece.TargetIndex + i;
                        indices[t] = a;
                        indices[t + 1] = piece.Flip != 0 ? c : b;
                        indices[t + 2] = piece.Flip != 0 ? b : c;
                    }
                }

                Output.ResizeUninitialized(Lz4.MaxCompressedLength(Raw.Length));
                int length = Lz4.Compress((byte*)Raw.GetUnsafeReadOnlyPtr(), Raw.Length, (byte*)Output.GetUnsafePtr(), Output.Length);
                Output.ResizeUninitialized(math.max(0, length));
                Stats[0] = Raw.Length;
                Stats[1] = Output.Length;
            }
        }
    }
}
