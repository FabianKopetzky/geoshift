using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Streaming.Instancing
{
    /// <summary>
    /// An object-to-world matrix in the 3 × 4 layout BatchRendererGroup shaders read for <c>unity_ObjectToWorld</c>:
    /// four columns of three floats (48 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PackedMatrix
    {
        /// <summary>Size in bytes.</summary>
        public const int Size = 48;

        /// <summary>Column 0 (rotation and scale, X axis).</summary>
        public float3 C0;

        /// <summary>Column 1 (Y axis).</summary>
        public float3 C1;

        /// <summary>Column 2 (Z axis).</summary>
        public float3 C2;

        /// <summary>Column 3 (translation).</summary>
        public float3 C3;

        /// <summary>Packs a rotation, a per-axis scale and a translation.</summary>
        public static PackedMatrix TRS(float3 position, quaternion rotation, float3 scale)
        {
            var r = new float3x3(rotation);
            return new PackedMatrix { C0 = r.c0 * scale.x, C1 = r.c1 * scale.y, C2 = r.c2 * scale.z, C3 = position };
        }

        /// <summary>The full 4 × 4 matrix.</summary>
        public float4x4 ToFloat4x4() => new float4x4(new float4(C0, 0f), new float4(C1, 0f), new float4(C2, 0f), new float4(C3, 1f));

        /// <summary>Transforms a point.</summary>
        public float3 TransformPoint(float3 p) => C0 * p.x + C1 * p.y + C2 * p.z + C3;
    }

    /// <summary>What the culling jobs know about one instance (32 bytes): bounding sphere, size, draw group and thinning hash.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct InstanceCullData
    {
        /// <summary>World centre of the bounding sphere.</summary>
        public float3 Center;

        /// <summary>Bounding sphere radius in metres.</summary>
        public float Radius;

        /// <summary>Largest scale component (LOD distances grow with it).</summary>
        public float Scale;

        /// <summary>Draw group from <see cref="InstanceBatchRenderer.AddGroup"/>.</summary>
        public int Group;

        /// <summary>Per-instance hash: the instance is kept while <c>hash / 2^32 &lt; density scale</c> (FO-34).</summary>
        public uint Hash;

        /// <summary>
        /// Free for the layer that writes the instance (T-33): objects keep their draw group here while hidden, foliage
        /// its index in the chunk blob.
        /// </summary>
        public int Id;

        /// <summary>The density value of the hash, 0 to 1: kept while it is below the density scale.</summary>
        public float DensityValue => (Hash >> 8) * (1f / 16777216f);
    }

    /// <summary>One mesh and material drawn for a LOD level of a draw group.</summary>
    public struct InstanceDrawPart
    {
        /// <summary>The mesh.</summary>
        public Mesh Mesh;

        /// <summary>Submesh index.</summary>
        public int SubMesh;

        /// <summary>Material; must use a DOTS-instancing shader (such as <c>LowPolyWorldbuilder/FoliageLit</c>).</summary>
        public Material Material;
    }

    /// <summary>One LOD level of a draw group.</summary>
    public sealed class InstanceLodDesc
    {
        /// <summary>The parts drawn at this level.</summary>
        public readonly List<InstanceDrawPart> Parts = new List<InstanceDrawPart>(2);

        /// <summary>
        /// Distance in metres (at scale 1) at which the next level takes over, or 0 to use
        /// <see cref="ScreenRelativeHeight"/>. Ignored on the last level (the draw distance ends it).
        /// </summary>
        public float SwitchDistance;

        /// <summary>LODGroup-style screen height below which the next level takes over (used when <see cref="SwitchDistance"/> is 0).</summary>
        public float ScreenRelativeHeight;
    }

    /// <summary>A draw group: instances that share meshes, materials, LODs and render settings (one foliage type variant).</summary>
    public sealed class InstanceGroupDesc
    {
        /// <summary>LOD levels, finest first (at most <see cref="InstanceBatchRenderer.MaxLods"/>).</summary>
        public readonly List<InstanceLodDesc> Lods = new List<InstanceLodDesc>(3);

        /// <summary>Instances farther than this (metres) are not drawn.</summary>
        public float DrawDistance = 200f;

        /// <summary>Object size for screen-height LOD switches (the LODGroup size).</summary>
        public float LodSize = 1f;

        /// <summary>Shadow casting.</summary>
        public ShadowCastingMode Shadows = ShadowCastingMode.On;

        /// <summary>True to receive shadows.</summary>
        public bool ReceiveShadows = true;

        /// <summary>GameObject layer used for camera culling masks.</summary>
        public int Layer;

        /// <summary>Rendering layer mask (URP light layers).</summary>
        public uint RenderingLayerMask = 1u;
    }
}
