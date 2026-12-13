using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>
    /// Path / Ramp (T-38, ST-12): carves and fills a road bed along a curve. The nodes carry the road height (their y) and
    /// the half width of the bed. Along the smoothed curve (Catmull-Rom) the bed is flat across its width; beyond it, cut
    /// banks rise and fill banks fall away at <see cref="SlopeDegrees"/> until they meet the old terrain, up to
    /// <see cref="Reach"/> metres from the edge. The op is a pure signed distance combination: terrain above the
    /// cut surface is removed, space below the fill surface becomes solid, so it needs no column search and keeps overhangs
    /// and caves outside the bed (a cave under a fill is filled down to the bounds).
    /// </summary>
    public unsafe struct RampOp : IFieldOp
    {
        /// <summary>Largest number of user nodes.</summary>
        public const int MaxNodes = 32;

        /// <summary>Curve points per node segment after smoothing.</summary>
        public const int Subdivisions = 4;

        /// <summary>Largest number of curve points.</summary>
        public const int MaxPoints = (MaxNodes - 1) * Subdivisions + 1;

        /// <summary>Largest vertical reach of the embankments in metres (bounds the op's box).</summary>
        public const float MaxEmbankmentHeight = 48f;

        /// <summary>Curve points: x, y (road height), z and half width, four floats per point.</summary>
        public fixed float Points[MaxPoints * 4];

        /// <summary>Points in use.</summary>
        public int PointCount;

        /// <summary>Embankment slope in degrees from horizontal (10 to 80).</summary>
        public float SlopeDegrees;

        /// <summary>How far beyond the bed's edge the embankments reach, in metres.</summary>
        public float Reach;

        /// <summary>Blend of the bank edges in voxels (0 gives hard edges).</summary>
        public float SmoothVoxels;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        private Aabb _bounds;
        private float _tan;
        private float _cos;

        /// <summary>Creates a ramp op from nodes on the terrain (their y is the road height) and half widths in metres.</summary>
        public static RampOp Create(IReadOnlyList<float3> nodes, IReadOnlyList<float> halfWidths, float slopeDegrees, float reach, float voxelSize)
        {
            if (nodes == null || halfWidths == null || nodes.Count != halfWidths.Count)
            {
                throw new ArgumentException("Nodes and widths must have the same length.");
            }

            if (nodes.Count < 2 || nodes.Count > MaxNodes)
            {
                throw new ArgumentException($"A ramp needs 2 to {MaxNodes} nodes, got {nodes.Count}.");
            }

            var op = new RampOp
            {
                SlopeDegrees = math.clamp(slopeDegrees, 10f, 80f),
                Reach = math.clamp(reach, voxelSize, 200f),
                SmoothVoxels = 1.5f,
                VoxelSize = voxelSize,
            };
            op._tan = math.tan(math.radians(op.SlopeDegrees));
            op._cos = 1f / math.sqrt(1f + op._tan * op._tan);
            int count = 0;
            for (int i = 0; i < nodes.Count - 1; i++)
            {
                int i0 = math.max(i - 1, 0);
                int i3 = math.min(i + 2, nodes.Count - 1);
                for (int s = 0; s < Subdivisions; s++)
                {
                    float t = s / (float)Subdivisions;
                    float3 p = CatmullRom(nodes[i0], nodes[i], nodes[i + 1], nodes[i3], t);
                    float w = math.max(CatmullRom(halfWidths[i0], halfWidths[i], halfWidths[i + 1], halfWidths[i3], t), 0.5f * voxelSize);
                    op.SetPoint(count++, p, w);
                }
            }

            op.SetPoint(count++, nodes[nodes.Count - 1], math.max(halfWidths[nodes.Count - 1], 0.5f * voxelSize));
            op.PointCount = count;
            op.ComputeBounds();
            return op;
        }

        private static float3 CatmullRom(float3 p0, float3 p1, float3 p2, float3 p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (3f * p1 - p0 - 3f * p2 + p3) * t3);
        }

        private static float CatmullRom(float p0, float p1, float p2, float p3, float t) =>
            CatmullRom(new float3(p0, 0f, 0f), new float3(p1, 0f, 0f), new float3(p2, 0f, 0f), new float3(p3, 0f, 0f), t).x;

        private void SetPoint(int i, float3 p, float halfWidth)
        {
            Points[i * 4] = p.x;
            Points[i * 4 + 1] = p.y;
            Points[i * 4 + 2] = p.z;
            Points[i * 4 + 3] = halfWidth;
        }

        /// <summary>Curve point <paramref name="i"/> (position, road height in y).</summary>
        public float3 Position(int i) => new float3(Points[i * 4], Points[i * 4 + 1], Points[i * 4 + 2]);

        /// <summary>Half width of the bed at curve point <paramref name="i"/>.</summary>
        public float HalfWidth(int i) => Points[i * 4 + 3];

        private void ComputeBounds()
        {
            float3 lo = new float3(float.MaxValue);
            float3 hi = new float3(float.MinValue);
            float wMax = 0f;
            for (int i = 0; i < PointCount; i++)
            {
                lo = math.min(lo, Position(i));
                hi = math.max(hi, Position(i));
                wMax = math.max(wMax, HalfWidth(i));
            }

            float h = math.min(Reach * _tan, MaxEmbankmentHeight) + (FieldConstants.MaxDistance + 2f) * VoxelSize;
            float m = wMax + Reach + 2f * VoxelSize;
            _bounds = new Aabb(new float3(lo.x - m, lo.y - h, lo.z - m), new float3(hi.x + m, hi.y + h, hi.z + m));
        }

        /// <summary>
        /// Road height, half width and horizontal distance from the curve of a column; the distance is measured from the
        /// nearest point of the curve (rounded ends).
        /// </summary>
        public void Column(float2 xz, out float roadHeight, out float halfWidth, out float distance)
        {
            float best = float.MaxValue;
            int seg = 0;
            float bt = 0f;
            for (int i = 0; i < PointCount - 1; i++)
            {
                float2 a = new float2(Points[i * 4], Points[i * 4 + 2]);
                float2 ab = new float2(Points[i * 4 + 4], Points[i * 4 + 6]) - a;
                float t = math.saturate(math.dot(xz - a, ab) / math.max(math.dot(ab, ab), 1e-12f));
                float d2 = math.distancesq(xz, a + ab * t);
                if (d2 < best)
                {
                    best = d2;
                    seg = i;
                    bt = t;
                }
            }

            roadHeight = math.lerp(Points[seg * 4 + 1], Points[seg * 4 + 5], bt);
            halfWidth = math.lerp(Points[seg * 4 + 3], Points[seg * 4 + 7], bt);
            distance = math.sqrt(best);
        }

        /// <inheritdoc/>
        public Aabb Bounds => _bounds;

        /// <inheritdoc/>
        public int ReadMargin => 1;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
        }

        /// <inheritdoc/>
        public FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)
        {
            var result = new FieldSample { Distance = current.DistanceVoxels, MaterialBits = current.MaterialBits };
            float3 p = (float3)voxel * VoxelSize;
            Column(p.xz, out float road, out float half, out float distance);
            float over = math.max(0f, distance - half);
            if (over > Reach)
            {
                return result;
            }

            float height = over * _tan;
            float factor = math.lerp(1f, _cos, math.saturate(over / VoxelSize));
            float cut = (p.y - (road + height)) / VoxelSize * factor;
            float fill = (p.y - (road - height)) / VoxelSize * factor;
            float d = SdfCombine.SmoothMax(result.Distance, cut, SmoothVoxels);
            d = SdfCombine.SmoothMin(d, fill, SmoothVoxels);
            result.Distance = math.clamp(d, -FieldConstants.MaxDistance, FieldConstants.MaxDistance);
            return result;
        }
    }
}
