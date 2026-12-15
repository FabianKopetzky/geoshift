using System;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Baking
{
    /// <summary>One section of a decoded terrain chunk (a range of <see cref="TerrainChunkMesh"/>'s lists).</summary>
    public struct TerrainSectionInfo
    {
        /// <summary>Section index along Y.</summary>
        public int SectionY;

        /// <summary>First vertex in <see cref="TerrainChunkMesh.Vertices"/>.</summary>
        public int VertexStart;

        /// <summary>Number of vertices.</summary>
        public int VertexCount;

        /// <summary>First index in <see cref="TerrainChunkMesh.Indices16"/> or <see cref="TerrainChunkMesh.Indices32"/>.</summary>
        public int IndexStart;

        /// <summary>Number of indices.</summary>
        public int IndexCount;

        /// <summary>True if the indices are 32-bit (more than 65,535 vertices).</summary>
        public bool Wide;

        /// <summary>Minimum vertex position relative to the section origin.</summary>
        public float3 BoundsMin;

        /// <summary>Maximum vertex position relative to the section origin.</summary>
        public float3 BoundsMax;

        /// <summary>First entry of this section in <see cref="TerrainChunkMesh.TriangleMaterials"/>.</summary>
        public int TriangleStart;

        /// <summary>Skirt indices stored right after the section's <see cref="IndexCount"/> indices (v3, T-19).</summary>
        public int SkirtIndexCount;
    }

    /// <summary>
    /// Decoded terrain of one chunk: render-ready vertices (the editor's <see cref="TerrainVertex"/> format, positions
    /// relative to each section's origin) and indices for every section. Reusable: decoding clears it first.
    /// </summary>
    public struct TerrainChunkMesh : IDisposable
    {
        /// <summary>Vertices of all sections.</summary>
        public NativeList<TerrainVertex> Vertices;

        /// <summary>16-bit indices of the sections that use them.</summary>
        public NativeList<ushort> Indices16;

        /// <summary>32-bit indices of the sections that need them.</summary>
        public NativeList<uint> Indices32;

        /// <summary>Sections in ascending Y order.</summary>
        public NativeList<TerrainSectionInfo> Sections;

        /// <summary>Dominant palette material per triangle, per section from <see cref="TerrainSectionInfo.TriangleStart"/> (TC-32).</summary>
        public NativeList<byte> TriangleMaterials;

        /// <summary>Allocates empty lists.</summary>
        public static TerrainChunkMesh Create(Allocator allocator, int vertexCapacity = 4096)
        {
            return new TerrainChunkMesh
            {
                Vertices = new NativeList<TerrainVertex>(vertexCapacity, allocator),
                Indices16 = new NativeList<ushort>(vertexCapacity * 6, allocator),
                Indices32 = new NativeList<uint>(16, allocator),
                Sections = new NativeList<TerrainSectionInfo>(8, allocator),
                TriangleMaterials = new NativeList<byte>(vertexCapacity * 2, allocator),
            };
        }

        /// <summary>True if allocated.</summary>
        public bool IsCreated => Vertices.IsCreated;

        /// <summary>Empties all lists (capacity is kept).</summary>
        public void Clear()
        {
            Vertices.Clear();
            Indices16.Clear();
            Indices32.Clear();
            Sections.Clear();
            TriangleMaterials.Clear();
        }

        /// <summary>Frees the lists.</summary>
        public void Dispose()
        {
            if (Vertices.IsCreated)
            {
                Vertices.Dispose();
                Indices16.Dispose();
                Indices32.Dispose();
                Sections.Dispose();
                TriangleMaterials.Dispose();
            }
        }
    }

    /// <summary>
    /// Terrain blob v3 (T-16, T-18, T-19, DS-05): the sections of one chunk at one LOD with quantised positions, packed
    /// normals, material colours, 16- or 32-bit indices (surface, then skirt triangles) and the dominant material per
    /// surface triangle (surface lookup, TC-32). The archive stores it LZ4-compressed (DECISIONS.md T16-4). Versions 1
    /// and 2 still decode (v1: the material table is derived on load).
    /// </summary>
    /// <remarks>
    /// <para>Layout (little endian): header { uint magic, ushort version, ushort sectionCount, int quantizeSteps,
    /// float voxelSize, int marginVoxels }, then per section { int sectionY, int vertexCount, int indexCount, int indexBytes,
    /// float3 boundsMin, float3 boundsMax, int skirtIndexCount } followed by its arrays, each padded to 4 bytes: positions (ushort × 3),
    /// normals (byte × 3, snorm), materials (uint), indices (ushort or uint), and from v2 the triangle materials
    /// (byte per triangle), and from v4 the second material word per vertex (uint, the third material of seam
    /// triangles) right after the materials.</para>
    /// <para>A position is stored as <c>q = round((p / voxelSize + marginVoxels) × steps)</c> per axis, where p is relative to
    /// the section origin; the mesher snapped it to that grid (<see cref="MeshSettings.QuantizeSteps"/>), so decoding is
    /// exact up to float rounding and neighbouring sections agree on shared vertices.</para>
    /// </remarks>
    public static unsafe class TerrainBlob
    {
        /// <summary>Magic number "LPTB".</summary>
        public const uint Magic = 0x4254504C;

        /// <summary>Current format version.</summary>
        public const ushort Version = 4;

        /// <summary>Header size in bytes.</summary>
        public const int HeaderBytes = 20;

        /// <summary>Section header size in bytes.</summary>
        public const int SectionHeaderBytes = 44;

        /// <summary>
        /// Largest power of two such that a section of <paramref name="sectionVoxels"/> voxels plus one voxel of
        /// padding fits into 16 bits at that many steps per voxel.
        /// </summary>
        /// <summary>
        /// The material that dominates a triangle: the triangle's corners share material A and B (the mesher splits
        /// triangles whose corners differ), so B dominates when the mean blend is above one half.
        /// </summary>
        public static byte DominantMaterial(uint a, uint b, uint c)
        {
            uint blend = ((a >> 16) & 0xFF) + ((b >> 16) & 0xFF) + ((c >> 16) & 0xFF);
            return blend * 2 > 3 * 255 ? (byte)(a >> 8) : (byte)a;
        }

        public static int QuantizeStepsFor(int sectionVoxels) => QuantizeStepsFor(sectionVoxels, 1);

        /// <summary>
        /// Steps per voxel for 16-bit positions covering <paramref name="marginVoxels"/> below the section origin and
        /// as many above its far side (coarse LOD cells and skirts reach beyond the section).
        /// </summary>
        public static int QuantizeStepsFor(int sectionVoxels, int marginVoxels)
        {
            int limit = 65535 / (sectionVoxels + 2 * marginVoxels);
            if (limit < 2)
            {
                throw new ArgumentOutOfRangeException(nameof(sectionVoxels), "Sections are too large for 16-bit positions.");
            }

            int steps = 1;
            while (steps * 2 <= math.min(limit, 1024))
            {
                steps *= 2;
            }

            return steps;
        }

        /// <summary>Starts a blob: clears <paramref name="blob"/> and writes the header with zero sections.</summary>
        public static void Begin(ref NativeList<byte> blob, int quantizeSteps, float voxelSize, int marginVoxels = 1)
        {
            blob.Clear();
            blob.ResizeUninitialized(HeaderBytes);
            byte* p = blob.GetUnsafePtr();
            *(uint*)p = Magic;
            *(ushort*)(p + 4) = Version;
            *(ushort*)(p + 6) = 0;
            *(int*)(p + 8) = quantizeSteps;
            *(float*)(p + 12) = voxelSize;
            *(int*)(p + 16) = marginVoxels;
        }

        /// <summary>Number of sections written so far.</summary>
        public static int SectionCount(in NativeList<byte> blob) => *(ushort*)(blob.GetUnsafeReadOnlyPtr() + 6);

        /// <summary>Appends a meshed section (positions relative to the section origin, snapped by the mesher).</summary>
        public static void AppendSection(ref NativeList<byte> blob, in MeshBuildResult mesh, int sectionY) =>
            AppendSection(ref blob, mesh, sectionY, default);

        /// <summary>Appends a section with skirt triangles (T-19; indices into the same vertices).</summary>
        public static void AppendSection(ref NativeList<byte> blob, in MeshBuildResult mesh, int sectionY, NativeList<uint> skirtIndices)
        {
            int vertexCount = mesh.Vertices.Length;
            int indexCount = mesh.Indices.Length;
            int skirtCount = skirtIndices.IsCreated ? skirtIndices.Length : 0;
            int indexBytes = vertexCount > ushort.MaxValue ? 4 : 2;
            int start = blob.Length;
            int size = SectionHeaderBytes + Align4(vertexCount * 6) + Align4(vertexCount * 3) + vertexCount * 8 +
                       Align4((indexCount + skirtCount) * indexBytes) + Align4(indexCount / 3);
            blob.ResizeUninitialized(start + size);
            byte* basePtr = blob.GetUnsafePtr();
            UnsafeUtility.MemClear(basePtr + start, size); // padding bytes must be zero: equal input, equal bytes (BK-04)
            int steps = *(int*)(basePtr + 8);
            float voxelSize = *(float*)(basePtr + 12);
            int bias = *(int*)(basePtr + 16) * steps;
            byte* p = basePtr + start;
            *(int*)p = sectionY;
            *(int*)(p + 4) = vertexCount;
            *(int*)(p + 8) = indexCount;
            *(int*)(p + 12) = indexBytes;
            *(float3*)(p + 16) = mesh.Bounds[0];
            *(float3*)(p + 28) = mesh.Bounds[1];
            *(int*)(p + 40) = skirtCount;
            p += SectionHeaderBytes;

            TerrainVertex* vertices = (TerrainVertex*)mesh.Vertices.GetUnsafeReadOnlyPtr();
            float scale = steps / voxelSize;
            ushort* positions = (ushort*)p;
            for (int i = 0; i < vertexCount; i++)
            {
                int3 q = (int3)math.round(vertices[i].Position * scale) + bias;
                q = math.clamp(q, 0, 65535);
                positions[i * 3] = (ushort)q.x;
                positions[i * 3 + 1] = (ushort)q.y;
                positions[i * 3 + 2] = (ushort)q.z;
            }

            p += Align4(vertexCount * 6);
            for (int i = 0; i < vertexCount; i++)
            {
                uint n = vertices[i].Normal;
                p[i * 3] = (byte)n;
                p[i * 3 + 1] = (byte)(n >> 8);
                p[i * 3 + 2] = (byte)(n >> 16);
            }

            p += Align4(vertexCount * 3);
            uint* materials = (uint*)p;
            for (int i = 0; i < vertexCount; i++)
            {
                materials[i] = vertices[i].Materials;
            }

            p += vertexCount * 4;
            uint* materials2 = (uint*)p;
            for (int i = 0; i < vertexCount; i++)
            {
                materials2[i] = vertices[i].Materials2;
            }

            p += vertexCount * 4;
            uint* indices = (uint*)mesh.Indices.GetUnsafeReadOnlyPtr();
            uint* skirt = skirtCount > 0 ? (uint*)skirtIndices.GetUnsafeReadOnlyPtr() : null;
            if (indexBytes == 2)
            {
                ushort* target = (ushort*)p;
                for (int i = 0; i < indexCount; i++)
                {
                    target[i] = (ushort)indices[i];
                }

                for (int i = 0; i < skirtCount; i++)
                {
                    target[indexCount + i] = (ushort)skirt[i];
                }
            }
            else
            {
                UnsafeUtility.MemCpy(p, indices, indexCount * 4L);
                if (skirtCount > 0)
                {
                    UnsafeUtility.MemCpy(p + indexCount * 4L, skirt, skirtCount * 4L);
                }
            }

            // v2: dominant material per triangle of the surface (TC-32 surface lookup); skirts have none.
            p += Align4((indexCount + skirtCount) * indexBytes);
            for (int t = 0; t < indexCount / 3; t++)
            {
                p[t] = DominantMaterial(vertices[indices[t * 3]].Materials, vertices[indices[t * 3 + 1]].Materials, vertices[indices[t * 3 + 2]].Materials);
            }

            ushort* count = (ushort*)(basePtr + 6);
            *count = (ushort)(*count + 1);
        }

        /// <summary>
        /// Decodes a blob into <paramref name="mesh"/> (cleared first).
        /// </summary>
        /// <returns>False if the blob is malformed or from an unknown version.</returns>
        public static bool Decode(byte* blob, int length, ref TerrainChunkMesh mesh)
        {
            mesh.Clear();
            int version = length >= HeaderBytes ? *(ushort*)(blob + 4) : 0;
            if (length < HeaderBytes || *(uint*)blob != Magic || version < 1 || version > Version)
            {
                return false;
            }

            int headerBytes = version >= 3 ? HeaderBytes : 16;
            int sectionHeaderBytes = version >= 3 ? SectionHeaderBytes : 40;
            if (length < headerBytes)
            {
                return false;
            }

            int sectionCount = *(ushort*)(blob + 6);
            int steps = *(int*)(blob + 8);
            float voxelSize = *(float*)(blob + 12);
            int bias = (version >= 3 ? *(int*)(blob + 16) : 1) * steps;
            float inverse = voxelSize / steps;
            int offset = headerBytes;
            for (int s = 0; s < sectionCount; s++)
            {
                if (offset + sectionHeaderBytes > length)
                {
                    return false;
                }

                byte* p = blob + offset;
                int vertexCount = *(int*)(p + 4);
                int indexCount = *(int*)(p + 8);
                int indexBytes = *(int*)(p + 12);
                int skirtCount = version >= 3 ? *(int*)(p + 40) : 0;
                int totalIndices = indexCount + skirtCount;
                int size = sectionHeaderBytes + Align4(vertexCount * 6) + Align4(vertexCount * 3) + vertexCount * (version >= 4 ? 8 : 4) + Align4(totalIndices * indexBytes) +
                           (version >= 2 ? Align4(indexCount / 3) : 0);
                if (vertexCount < 0 || indexCount < 0 || skirtCount < 0 || (indexBytes != 2 && indexBytes != 4) || offset + size > length)
                {
                    return false;
                }

                var info = new TerrainSectionInfo
                {
                    SectionY = *(int*)p,
                    VertexStart = mesh.Vertices.Length,
                    VertexCount = vertexCount,
                    IndexCount = indexCount,
                    Wide = indexBytes == 4,
                    BoundsMin = *(float3*)(p + 16),
                    BoundsMax = *(float3*)(p + 28),
                    TriangleStart = mesh.TriangleMaterials.Length,
                    SkirtIndexCount = skirtCount,
                };
                p += sectionHeaderBytes;

                int vertexStart = mesh.Vertices.Length;
                mesh.Vertices.ResizeUninitialized(vertexStart + vertexCount);
                TerrainVertex* vertices = (TerrainVertex*)mesh.Vertices.GetUnsafePtr() + vertexStart;
                ushort* positions = (ushort*)p;
                for (int i = 0; i < vertexCount; i++)
                {
                    var q = new int3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]);
                    vertices[i].Position = (float3)(q - bias) * inverse;
                }

                p += Align4(vertexCount * 6);
                for (int i = 0; i < vertexCount; i++)
                {
                    vertices[i].Normal = (uint)(p[i * 3] | (p[i * 3 + 1] << 8) | (p[i * 3 + 2] << 16));
                }

                p += Align4(vertexCount * 3);
                uint* materials = (uint*)p;
                for (int i = 0; i < vertexCount; i++)
                {
                    vertices[i].Materials = materials[i];
                    vertices[i].Materials2 = 0;
                }

                p += vertexCount * 4;
                if (version >= 4)
                {
                    uint* materials2 = (uint*)p;
                    for (int i = 0; i < vertexCount; i++)
                    {
                        vertices[i].Materials2 = materials2[i];
                    }

                    p += vertexCount * 4;
                }
                if (indexBytes == 2)
                {
                    info.IndexStart = mesh.Indices16.Length;
                    mesh.Indices16.ResizeUninitialized(info.IndexStart + totalIndices);
                    UnsafeUtility.MemCpy(mesh.Indices16.GetUnsafePtr() + info.IndexStart, p, totalIndices * 2L);
                }
                else
                {
                    info.IndexStart = mesh.Indices32.Length;
                    mesh.Indices32.ResizeUninitialized(info.IndexStart + totalIndices);
                    UnsafeUtility.MemCpy(mesh.Indices32.GetUnsafePtr() + info.IndexStart, p, totalIndices * 4L);
                }

                int triangles = indexCount / 3;
                mesh.TriangleMaterials.ResizeUninitialized(info.TriangleStart + triangles);
                byte* table = mesh.TriangleMaterials.GetUnsafePtr() + info.TriangleStart;
                if (version >= 2)
                {
                    UnsafeUtility.MemCpy(table, p + Align4(totalIndices * indexBytes), triangles);
                }
                else
                {
                    // v1 blobs (T-16) have no table: derive it from the vertex materials (same rule as the bake).
                    for (int t = 0; t < triangles; t++)
                    {
                        int3 corner = info.Wide
                            ? new int3((int)mesh.Indices32[info.IndexStart + t * 3], (int)mesh.Indices32[info.IndexStart + t * 3 + 1], (int)mesh.Indices32[info.IndexStart + t * 3 + 2])
                            : new int3(mesh.Indices16[info.IndexStart + t * 3], mesh.Indices16[info.IndexStart + t * 3 + 1], mesh.Indices16[info.IndexStart + t * 3 + 2]);
                        table[t] = DominantMaterial(vertices[corner.x].Materials, vertices[corner.y].Materials, vertices[corner.z].Materials);
                    }
                }

                mesh.Sections.Add(info);
                offset += size;
            }

            return true;
        }

        private static int Align4(int value) => (value + 3) & ~3;
    }
}
