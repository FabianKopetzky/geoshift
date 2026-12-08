using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>How a cave op combines its solid with the field.</summary>
    public enum CaveOpMode : byte
    {
        /// <summary>Carves the shape (smooth difference): the cave.</summary>
        Subtract = 0,

        /// <summary>Adds the shape (smooth union).</summary>
        Add = 1,

        /// <summary>Keeps only the part of the field inside the shape: the volume a carve would remove (preview).</summary>
        Intersect = 2,
    }

    /// <summary>Noise and floor settings shared by the cave ops (T-11, ST-08).</summary>
    public struct CaveShapeSettings
    {
        /// <summary>Radius variation as a fraction of the radius, 0 to 1.</summary>
        public float RadiusNoise;

        /// <summary>Domain-warp displacement in metres (wobble of the walls and the path).</summary>
        public float Wobble;

        /// <summary>Wavelength of the noise in metres.</summary>
        public float NoiseScale;

        /// <summary>Floor flattening, 0 (round) to 1 (floor through the centre): the fraction of the radius cut off the bottom.</summary>
        public float Floor;

        /// <summary>Noise seed.</summary>
        public uint Seed;

        /// <summary>Blend width with the old surface, 0 (hard) to 1 (two voxels).</summary>
        public float Blend;

        /// <summary>Defaults: some radius noise and wobble, a walkable floor.</summary>
        public static CaveShapeSettings Default => new CaveShapeSettings
        {
            RadiusNoise = 0.25f, Wobble = 1f, NoiseScale = 8f, Floor = 0.4f, Seed = 1u, Blend = 0.5f,
        };

        /// <summary>Signed combination of a field distance <paramref name="d"/> with a shape distance <paramref name="s"/> (both in voxels).</summary>
        public static float Combine(float d, float s, CaveOpMode mode, float blend)
        {
            float k = blend * 2f;
            switch (mode)
            {
                case CaveOpMode.Add:
                    return SdfCombine.SmoothUnion(d, s, k);
                case CaveOpMode.Intersect:
                    return math.max(d, s);
                default:
                    return SdfCombine.SmoothDifference(d, s, k);
            }
        }
    }

    /// <summary>
    /// Tunnel (T-11, ST-08): a tube along a polyline of up to <see cref="MaxNodes"/> nodes with a radius per node. The
    /// distance is the union of exact round cones between nodes, taken in domain-warped space (<see cref="Noise.Warp"/>,
    /// wobble), with fractal noise on the radius, and a floor term that cuts the lowest part of the tube flat (a plane
    /// across the tube, <see cref="CaveShapeSettings.Floor"/> of the radius below the centre line) so the tunnel is walkable.
    /// A single node gives a noisy sphere (Freehand dabs).
    /// </summary>
    public unsafe struct CapsuleSweepOp : IFieldOp
    {
        /// <summary>Largest number of path nodes.</summary>
        public const int MaxNodes = 32;

        /// <summary>Nodes: x, y, z position in metres and radius in metres, four floats per node.</summary>
        public fixed float Nodes[MaxNodes * 4];

        /// <summary>Nodes in use.</summary>
        public int NodeCount;

        /// <summary>Noise, floor and blend.</summary>
        public CaveShapeSettings Shape;

        /// <summary>Carve, add or intersect.</summary>
        public CaveOpMode Mode;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>Creates a tunnel op from node positions and radii (metres). Extra nodes beyond <see cref="MaxNodes"/> are an error.</summary>
        public static CapsuleSweepOp Create(IReadOnlyList<float3> positions, IReadOnlyList<float> radii, in CaveShapeSettings shape, CaveOpMode mode,
            float voxelSize)
        {
            if (positions == null || radii == null || positions.Count != radii.Count)
            {
                throw new ArgumentException("Positions and radii must have the same length.");
            }

            if (positions.Count == 0 || positions.Count > MaxNodes)
            {
                throw new ArgumentException($"A tunnel needs 1 to {MaxNodes} nodes.", nameof(positions));
            }

            var op = new CapsuleSweepOp { NodeCount = positions.Count, Shape = shape, Mode = mode, VoxelSize = voxelSize };
            op.Shape.NoiseScale = math.max(op.Shape.NoiseScale, voxelSize);
            for (int i = 0; i < positions.Count; i++)
            {
                op.Nodes[i * 4] = positions[i].x;
                op.Nodes[i * 4 + 1] = positions[i].y;
                op.Nodes[i * 4 + 2] = positions[i].z;
                op.Nodes[i * 4 + 3] = math.max(radii[i], 0.5f * voxelSize);
            }

            return op;
        }

        /// <summary>Position of node <paramref name="i"/>.</summary>
        public float3 Position(int i) => new float3(Nodes[i * 4], Nodes[i * 4 + 1], Nodes[i * 4 + 2]);

        /// <summary>Radius of node <paramref name="i"/>.</summary>
        public float Radius(int i) => Nodes[i * 4 + 3];

        /// <inheritdoc/>
        public Aabb Bounds
        {
            get
            {
                var min = new float3(float.MaxValue);
                var max = new float3(float.MinValue);
                for (int i = 0; i < NodeCount; i++)
                {
                    float r = Radius(i) * (1f + Shape.RadiusNoise) + Shape.Wobble + 2f * VoxelSize;
                    min = math.min(min, Position(i) - r);
                    max = math.max(max, Position(i) + r);
                }

                return new Aabb(min, max);
            }
        }

        /// <inheritdoc/>
        public int ReadMargin => 1;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
        }

        /// <summary>Signed distance of the tunnel solid at a world position, in metres.</summary>
        public float ShapeDistance(float3 p)
        {
            float frequency = 1f / Shape.NoiseScale;
            float3 q = Shape.Wobble > 0f ? Noise.Warp(p, Shape.Seed, Shape.Wobble, frequency) : p;
            float best = float.MaxValue;
            float centreY = 0f;
            float radius = Radius(0);
            if (NodeCount == 1)
            {
                best = math.distance(q, Position(0)) - radius;
                centreY = Position(0).y;
            }

            for (int i = 0; i < NodeCount - 1; i++)
            {
                float3 a = Position(i);
                float3 b = Position(i + 1);
                float d = SweptOp.RoundCone(q, a, b, Radius(i), Radius(i + 1));
                if (d < best)
                {
                    best = d;
                    float3 ba = b - a;
                    float t = math.saturate(math.dot(q - a, ba) / math.max(math.dot(ba, ba), 1e-12f));
                    centreY = a.y + ba.y * t;
                    radius = math.lerp(Radius(i), Radius(i + 1), t);
                }
            }

            return CaveShape(best, p.y, centreY, radius, q, frequency);
        }

        /// <summary>Applies radius noise and the floor to a base distance (metres).</summary>
        internal float CaveShape(float d, float y, float centreY, float radius, float3 q, float frequency)
        {
            if (Shape.RadiusNoise > 0f)
            {
                d -= Shape.RadiusNoise * radius * Noise.Fbm(q * frequency, Shape.Seed + 0x51ED27u, 3);
            }

            if (Shape.Floor > 0f)
            {
                float floorY = centreY - radius * (1f - math.saturate(Shape.Floor));
                d = math.max(d, floorY - y);
            }

            return d;
        }

        /// <inheritdoc/>
        public FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)
        {
            var result = new FieldSample { Distance = current.DistanceVoxels, MaterialBits = current.MaterialBits };
            float s = ShapeDistance((float3)voxel * VoxelSize) / VoxelSize;
            if (Mode != CaveOpMode.Intersect && s > FieldConstants.MaxDistance + Shape.Blend * 2f)
            {
                return result;
            }

            result.Distance = CaveShapeSettings.Combine(result.Distance, s, Mode, Shape.Blend);
            return result;
        }
    }
}
