using LowPolyWorldbuilder.Core;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>
    /// Chamber (T-11, ST-08): a rotated ellipsoid with radius noise, wobble and a flattened floor
    /// (<see cref="CaveShapeSettings"/>), carved from, added to or intersected with the field.
    /// </summary>
    public struct EllipsoidOp : IFieldOp
    {
        /// <summary>Centre in metres.</summary>
        public float3 Center;

        /// <summary>Semi-axes in metres (local x, y, z).</summary>
        public float3 Radii;

        /// <summary>Rotation of the local axes.</summary>
        public quaternion Rotation;

        /// <summary>Noise, floor and blend.</summary>
        public CaveShapeSettings Shape;

        /// <summary>Carve, add or intersect.</summary>
        public CaveOpMode Mode;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>A chamber op.</summary>
        public static EllipsoidOp Create(float3 center, float3 radii, quaternion rotation, in CaveShapeSettings shape, CaveOpMode mode, float voxelSize)
        {
            var op = new EllipsoidOp
            {
                Center = center,
                Radii = math.max(radii, 0.5f * voxelSize),
                Rotation = rotation,
                Shape = shape,
                Mode = mode,
                VoxelSize = voxelSize,
            };
            op.Shape.NoiseScale = math.max(op.Shape.NoiseScale, voxelSize);
            return op;
        }

        /// <inheritdoc/>
        public Aabb Bounds
        {
            get
            {
                float r = math.cmax(Radii) * (1f + Shape.RadiusNoise) + Shape.Wobble + 2f * VoxelSize;
                return Aabb.FromCenterExtents(Center, new float3(r));
            }
        }

        /// <inheritdoc/>
        public int ReadMargin => 1;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
        }

        /// <summary>Signed distance of the chamber solid at a world position, in metres (a bound near the surface).</summary>
        public float ShapeDistance(float3 p)
        {
            float frequency = 1f / Shape.NoiseScale;
            float3 q = Shape.Wobble > 0f ? Noise.Warp(p, Shape.Seed, Shape.Wobble, frequency) : p;
            float3 l = math.mul(math.conjugate(Rotation), q - Center);
            float k0 = math.length(l / Radii);
            float k1 = math.length(l / (Radii * Radii));
            float d = k1 > 1e-6f ? k0 * (k0 - 1f) / k1 : -math.cmin(Radii);
            float radius = math.cmin(Radii);
            if (Shape.RadiusNoise > 0f)
            {
                d -= Shape.RadiusNoise * radius * Noise.Fbm(q * frequency, Shape.Seed + 0x51ED27u, 3);
            }

            if (Shape.Floor > 0f)
            {
                float floorY = Center.y - Radii.y * (1f - math.saturate(Shape.Floor));
                d = math.max(d, floorY - p.y);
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
