using System.Runtime.InteropServices;
using LowPolyWorldbuilder.Streaming.Instancing;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>Header of an object chunk blob (64 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ObjectBlobHeader
    {
        /// <summary>"LPWO".</summary>
        public const uint MagicValue = 0x4F57504C;

        /// <summary>Format version.</summary>
        public const ushort CurrentVersion = 3;

        /// <summary>Size in bytes.</summary>
        public const int Size = 64;

        /// <summary>Magic number.</summary>
        public uint Magic;

        /// <summary>Format version.</summary>
        public ushort Version;

        /// <summary>Reserved (0).</summary>
        public ushort Reserved;

        /// <summary>Number of <see cref="ObjectInstanceData"/>.</summary>
        public int InstanceCount;

        /// <summary>Number of merged sections.</summary>
        public int SectionCount;

        /// <summary>Total merged vertices.</summary>
        public int VertexCount;

        /// <summary>Total merged indices.</summary>
        public int IndexCount;

        /// <summary>Origin of merged vertex positions (the chunk's corner).</summary>
        public float3 Origin;

        /// <summary>Number of <see cref="ObjectMergeRange"/> entries (v3, T-33).</summary>
        public int RangeCount;

        /// <summary>Reserved.</summary>
        public int3 Reserved2;

        /// <summary>Reserved.</summary>
        public int3 Reserved3;
    }

    /// <summary>Flags of an <see cref="ObjectInstanceData"/>.</summary>
    public static class ObjectInstanceFlags
    {
        /// <summary>The object overlaps several chunks: it is reference counted across them (CH-05).</summary>
        public const byte Shared = 1;

        /// <summary>GameObject mode: the root is inactive.</summary>
        public const byte Inactive = 2;
    }

    /// <summary>
    /// One placed object in a chunk blob (96 bytes): every mode is listed, so collision covers merged objects too.
    /// GameObject-mode objects (T-30) also carry their prefab index, layer and tag.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ObjectInstanceData
    {
        /// <summary>Size in bytes.</summary>
        public const int Size = 96;

        /// <summary>GUID key (<see cref="WorldObject.KeyOf"/>).</summary>
        public ulong Key;

        /// <summary>Prototype index.</summary>
        public int Prototype;

        /// <summary>Resolved <see cref="ObjectBatchMode"/>.</summary>
        public byte Mode;

        /// <summary><see cref="ObjectInstanceFlags"/>.</summary>
        public byte Flags;

        /// <summary>GameObject layer (GameObject mode).</summary>
        public byte Layer;

        /// <summary>Reserved (0).</summary>
        public byte Reserved;

        /// <summary>Root transform.</summary>
        public PackedMatrix Matrix;

        /// <summary>World bounding sphere centre.</summary>
        public float3 Center;

        /// <summary>World bounding sphere radius.</summary>
        public float Radius;

        /// <summary>GameObject mode: prefab index in the world's prefab registry (-1 otherwise).</summary>
        public int Prefab;

        /// <summary>GameObject mode: tag index in the prefab registry (-1 for untagged).</summary>
        public int Tag;

        /// <summary>Reserved (0).</summary>
        public int2 Reserved2;

        /// <summary>True if the object spans several chunks.</summary>
        public bool IsShared => (Flags & ObjectInstanceFlags.Shared) != 0;
    }

    /// <summary>One merged mesh of a chunk: the static objects sharing a material, layer and shadow mode (56 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ObjectSection
    {
        /// <summary>Size in bytes.</summary>
        public const int Size = 56;

        /// <summary>Index into <see cref="WorldObjectRegistry.MergedMaterials"/>.</summary>
        public int Material;

        /// <summary>GameObject layer.</summary>
        public int Layer;

        /// <summary>Shadow casting mode.</summary>
        public int Shadows;

        /// <summary>First vertex in the blob's vertex array.</summary>
        public int VertexStart;

        /// <summary>Vertex count.</summary>
        public int VertexCount;

        /// <summary>First index in the blob's index array; indices are relative to <see cref="VertexStart"/>.</summary>
        public int IndexStart;

        /// <summary>Index count.</summary>
        public int IndexCount;

        /// <summary>1 if the renderers receive shadows.</summary>
        public int ReceiveShadows;

        /// <summary>Bounds minimum relative to <see cref="ObjectBlobHeader.Origin"/>.</summary>
        public float3 BoundsMin;

        /// <summary>Bounds maximum relative to <see cref="ObjectBlobHeader.Origin"/>.</summary>
        public float3 BoundsMax;
    }

    /// <summary>Vertex of a merged mesh (36 bytes): position relative to the chunk origin, normal, colour and UV0 (Unity's attribute order).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ObjectVertex
    {
        /// <summary>Size in bytes.</summary>
        public const int Size = 36;

        /// <summary>Position.</summary>
        public float3 Position;

        /// <summary>Normal.</summary>
        public float3 Normal;

        /// <summary>Vertex colour (RGBA8).</summary>
        public uint Color;

        /// <summary>First UV channel.</summary>
        public float2 Uv;
    }

    /// <summary>
    /// The triangles one Merged object contributes to a merged section (v3, T-33): hiding the object collapses them.
    /// </summary>
    public struct ObjectMergeRange
    {
        /// <summary>Size in bytes.</summary>
        public const int Size = 24;

        /// <summary>The object's GUID key.</summary>
        public ulong Key;

        /// <summary>The merged section.</summary>
        public int Section;

        /// <summary>First index, relative to the section's first index.</summary>
        public int IndexStart;

        /// <summary>Index count.</summary>
        public int IndexCount;

        /// <summary>Reserved (0).</summary>
        public int Reserved;
    }

    /// <summary>
    /// Object chunk blob (T-29, layer <c>BakeLayers.Objects</c>): header, instances sorted by GUID key, merged sections,
    /// vertices, 32-bit indices and (v3) the merge range of each Merged object. Stored LZ4-compressed in the archive.
    /// </summary>
    public static class ObjectBlob
    {
        /// <summary>Uncompressed size of a blob.</summary>
        public static int RawSize(int instances, int sections, int vertices, int indices, int ranges = 0) =>
            ObjectBlobHeader.Size + instances * ObjectInstanceData.Size + sections * ObjectSection.Size + vertices * ObjectVertex.Size + indices * 4 +
            ranges * ObjectMergeRange.Size;

        /// <summary>Validates a blob and returns views of its arrays (valid while <paramref name="raw"/> is).</summary>
        public static unsafe bool TryRead(NativeArray<byte> raw, out ObjectBlobHeader header, out NativeArray<ObjectInstanceData> instances,
            out NativeArray<ObjectSection> sections, out NativeArray<ObjectVertex> vertices, out NativeArray<uint> indices) =>
            TryRead(raw, out header, out instances, out sections, out vertices, out indices, out _);

        /// <summary>Validates a blob and returns views of its arrays, including the merge ranges (v3).</summary>
        public static unsafe bool TryRead(NativeArray<byte> raw, out ObjectBlobHeader header, out NativeArray<ObjectInstanceData> instances,
            out NativeArray<ObjectSection> sections, out NativeArray<ObjectVertex> vertices, out NativeArray<uint> indices, out NativeArray<ObjectMergeRange> ranges)
        {
            ranges = default;
            header = default;
            instances = default;
            sections = default;
            vertices = default;
            indices = default;
            if (!raw.IsCreated || raw.Length < ObjectBlobHeader.Size)
            {
                return false;
            }

            UnsafeUtility.MemCpy(UnsafeUtility.AddressOf(ref header), raw.GetUnsafeReadOnlyPtr(), ObjectBlobHeader.Size);
            if (header.Magic != ObjectBlobHeader.MagicValue || header.Version != ObjectBlobHeader.CurrentVersion || header.InstanceCount < 0 || header.SectionCount < 0 ||
                header.VertexCount < 0 || header.IndexCount < 0 || header.RangeCount < 0 ||
                raw.Length != RawSize(header.InstanceCount, header.SectionCount, header.VertexCount, header.IndexCount, header.RangeCount))
            {
                return false;
            }

            int offset = ObjectBlobHeader.Size;
            instances = raw.GetSubArray(offset, header.InstanceCount * ObjectInstanceData.Size).Reinterpret<ObjectInstanceData>(1);
            offset += header.InstanceCount * ObjectInstanceData.Size;
            sections = raw.GetSubArray(offset, header.SectionCount * ObjectSection.Size).Reinterpret<ObjectSection>(1);
            offset += header.SectionCount * ObjectSection.Size;
            vertices = raw.GetSubArray(offset, header.VertexCount * ObjectVertex.Size).Reinterpret<ObjectVertex>(1);
            offset += header.VertexCount * ObjectVertex.Size;
            indices = raw.GetSubArray(offset, header.IndexCount * 4).Reinterpret<uint>(1);
            offset += header.IndexCount * 4;
            ranges = raw.GetSubArray(offset, header.RangeCount * ObjectMergeRange.Size).Reinterpret<ObjectMergeRange>(1);
            return true;
        }
    }
}
