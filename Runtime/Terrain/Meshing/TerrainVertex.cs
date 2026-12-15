using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Terrain.Meshing
{
    /// <summary>
    /// Terrain vertex (Implementation Tickets 3.8, TC-23), 24 bytes (20 before the T-42 follow-up): position, packed normal and a colour channel that
    /// carries <see cref="Voxel.MatA"/>, <see cref="Voxel.MatB"/>, <see cref="Voxel.Blend"/> and <see cref="Voxel.Tint"/>
    /// as four unorm8 values. No UVs; shaders decode materials from the colour and texture triplanar.
    /// </summary>
    /// <remarks>Positions are relative to the mesh's origin (<see cref="MeshBuildResult.Origin"/>), in metres.</remarks>
    [StructLayout(LayoutKind.Sequential)]
    public struct TerrainVertex
    {
        /// <summary>Position in metres relative to the mesh origin.</summary>
        public float3 Position;

        /// <summary>Unit normal as four snorm8 values (x, y, z, 0), x in the lowest byte.</summary>
        public uint Normal;

        /// <summary>Material data as four unorm8 values: MatA, MatB, Blend, Tint (MatA in the lowest byte).</summary>
        public uint Materials;

        /// <summary>
        /// Third material of a seam triangle (T-42 follow-up) as four unorm8 values: MatC, weight of MatC, 0, 0. Zero
        /// (MatC 0 at weight 0) everywhere else.
        /// </summary>
        public uint Materials2;

        /// <summary>Number of vertex attributes in <see cref="FillLayout"/>.</summary>
        public const int AttributeCount = 4;

        /// <summary>Writes the vertex layout for <c>Mesh.SetVertexBufferParams</c> into <paramref name="layout"/> (length <see cref="AttributeCount"/>).</summary>
        public static void FillLayout(VertexAttributeDescriptor[] layout)
        {
            layout[0] = new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3);
            layout[1] = new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4);
            layout[2] = new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4);
            layout[3] = new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.UNorm8, 4);
        }

        /// <summary>Packs a unit vector into four snorm8 values.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint PackNormal(float3 n)
        {
            int3 q = (int3)math.round(math.clamp(n, -1f, 1f) * 127f);
            return (uint)(q.x & 0xFF) | ((uint)(q.y & 0xFF) << 8) | ((uint)(q.z & 0xFF) << 16);
        }

        /// <summary>Unpacks a normal written by <see cref="PackNormal"/>.</summary>
        public static float3 UnpackNormal(uint packed)
        {
            return new float3((sbyte)(byte)packed, (sbyte)(byte)(packed >> 8), (sbyte)(byte)(packed >> 16)) * (1f / 127f);
        }

        /// <summary>The voxel's material bytes as stored in <see cref="Materials"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint PackMaterials(in Voxel voxel) => voxel.MaterialBits;
    }
}
