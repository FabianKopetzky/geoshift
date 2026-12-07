using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Terrain.Meshing
{
    /// <summary>
    /// Copies a <see cref="MeshBuildResult"/> into a <see cref="Mesh"/> with <c>SetVertexBufferData</c> and
    /// <c>SetIndexBufferData</c>, without managed intermediate arrays. Uses 16-bit indices when the mesh has at most
    /// 65,535 vertices. Holds the vertex layout, so keep one instance per owner (for example per mesh view).
    /// </summary>
    public sealed class MeshUploader
    {
        private const MeshUpdateFlags Flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices |
                                              MeshUpdateFlags.DontNotifyMeshUsers;

        private readonly VertexAttributeDescriptor[] _layout = new VertexAttributeDescriptor[TerrainVertex.AttributeCount];

        /// <summary>Creates an uploader.</summary>
        public MeshUploader()
        {
            TerrainVertex.FillLayout(_layout);
        }

        /// <summary>Replaces the content of <paramref name="mesh"/> with the result. Vertex positions stay relative to the result's origin.</summary>
        public void Upload(in MeshBuildResult result, Mesh mesh)
        {
            int vertexCount = result.Vertices.Length;
            int indexCount = result.Indices.Length;
            mesh.SetVertexBufferParams(vertexCount, _layout);
            mesh.SetVertexBufferData(result.Vertices.AsArray(), 0, 0, vertexCount, 0, Flags);

            if (vertexCount <= ushort.MaxValue)
            {
                mesh.SetIndexBufferParams(indexCount, IndexFormat.UInt16);
                var shortIndices = new NativeArray<ushort>(indexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                ToUInt16(result.Indices.AsArray(), shortIndices);
                mesh.SetIndexBufferData(shortIndices, 0, 0, indexCount, Flags);
                shortIndices.Dispose();
            }
            else
            {
                mesh.SetIndexBufferParams(indexCount, IndexFormat.UInt32);
                mesh.SetIndexBufferData(result.Indices.AsArray(), 0, 0, indexCount, Flags);
            }

            mesh.subMeshCount = 1;
            Bounds bounds = result.LocalBounds;
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, indexCount) { bounds = bounds, vertexCount = vertexCount }, Flags);
            mesh.bounds = bounds;
        }

        private static unsafe void ToUInt16(NativeArray<uint> source, NativeArray<ushort> destination)
        {
            MeshUploaderBurst.Narrow((uint*)source.GetUnsafeReadOnlyPtr(), (ushort*)destination.GetUnsafePtr(), source.Length);
        }
    }

    /// <summary>Burst helpers of <see cref="MeshUploader"/>.</summary>
    [BurstCompile]
    internal static unsafe class MeshUploaderBurst
    {
        /// <summary>Converts 32-bit indices to 16-bit (all values must be below 65,536).</summary>
        [BurstCompile]
        public static void Narrow(uint* source, ushort* destination, int count)
        {
            for (int i = 0; i < count; i++)
            {
                destination[i] = (ushort)source[i];
            }
        }
    }
}
