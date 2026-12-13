using Unity.Mathematics;
using LowPolyWorldbuilder.Core;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>Primitive of a <see cref="StampOp"/>.</summary>
    public enum StampShape : byte
    {
        /// <summary>Ellipsoid with the stamp's size as radii.</summary>
        Sphere = 0,

        /// <summary>Box with the size as half extents.</summary>
        Box = 1,

        /// <summary>Capsule along local Y: radius is <c>Size.x</c>, half length (with caps) <c>Size.y</c>.</summary>
        Capsule = 2,

        /// <summary>Cone along local Y: base radius <c>Size.x</c> at the bottom, apex at the top, half height <c>Size.y</c>.</summary>
        Cone = 3,
    }

    /// <summary>How a <see cref="StampOp"/> combines its primitive with the terrain.</summary>
    public enum StampMode : byte
    {
        /// <summary>Adds the primitive (hard union).</summary>
        Add = 0,

        /// <summary>Removes the primitive (hard difference).</summary>
        Subtract = 1,

        /// <summary>Adds the primitive and blends it into the terrain over <see cref="StampOp.Smooth"/> metres.</summary>
        SmoothUnion = 2,

        /// <summary>Removes the primitive with a rounded edge of <see cref="StampOp.Smooth"/> metres.</summary>
        SmoothSubtract = 3,
    }

    /// <summary>
    /// Primitive stamp (T-38, ST-13): adds or subtracts a sphere, box, capsule or cone placed with a position, rotation and
    /// size, for blocking out arches, mesas and rock formations. The primitive is an exact signed distance function.
    /// </summary>
    public struct StampOp : IFieldOp
    {
        /// <summary>Primitive.</summary>
        public StampShape Shape;

        /// <summary>Add, subtract, smooth union or smooth subtract.</summary>
        public StampMode Mode;

        /// <summary>Centre in metres.</summary>
        public float3 Center;

        /// <summary>Rotation.</summary>
        public quaternion Rotation;

        /// <summary>Half extents or radii in metres (see <see cref="StampShape"/>).</summary>
        public float3 Size;

        /// <summary>Blend width in metres of the smooth modes.</summary>
        public float Smooth;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>A stamp op; sizes are at least half a voxel.</summary>
        public static StampOp Create(StampShape shape, StampMode mode, float3 center, quaternion rotation, float3 size, float smooth, float voxelSize)
        {
            return new StampOp
            {
                Shape = shape,
                Mode = mode,
                Center = center,
                Rotation = rotation,
                Size = math.max(size, 0.5f * voxelSize),
                Smooth = math.max(smooth, 0f),
                VoxelSize = voxelSize,
            };
        }

        /// <summary>Signed distance in metres from a world position to the primitive (negative inside).</summary>
        public float Distance(float3 world)
        {
            float3 q = math.mul(math.conjugate(Rotation), world - Center);
            switch (Shape)
            {
                case StampShape.Box:
                {
                    float3 d = math.abs(q) - Size;
                    return math.length(math.max(d, 0f)) + math.min(math.cmax(d), 0f);
                }

                case StampShape.Capsule:
                {
                    float r = Size.x;
                    float half = math.max(Size.y - r, 0f);
                    return math.length(q - new float3(0f, math.clamp(q.y, -half, half), 0f)) - r;
                }

                case StampShape.Cone:
                    return Cone(q, Size.y, Size.x);

                default:
                {
                    float k0 = math.length(q / Size);
                    float k1 = math.length(q / (Size * Size));
                    return k1 > 1e-8f ? k0 * (k0 - 1f) / k1 : -math.cmin(Size);
                }
            }
        }

        private static float Cone(float3 p, float h, float r1)
        {
            // Exact capped cone with the apex radius 0 (Quilez).
            var q = new float2(math.length(p.xz), p.y);
            var k1 = new float2(0f, h);
            var k2 = new float2(-r1, 2f * h);
            var ca = new float2(q.x - math.min(q.x, q.y < 0f ? r1 : 0f), math.abs(q.y) - h);
            float2 cb = q - k1 + k2 * math.clamp(math.dot(k1 - q, k2) / math.dot(k2, k2), 0f, 1f);
            float s = cb.x < 0f && ca.y < 0f ? -1f : 1f;
            return s * math.sqrt(math.min(math.dot(ca, ca), math.dot(cb, cb)));
        }

        /// <inheritdoc/>
        public Aabb Bounds
        {
            get
            {
                float r = math.length(Size) + Smooth + (FieldConstants.MaxDistance + 2f) * VoxelSize;
                return new Aabb(Center - r, Center + r);
            }
        }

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
            float s = math.clamp(Distance((float3)voxel * VoxelSize) / VoxelSize, -FieldConstants.MaxDistance, FieldConstants.MaxDistance);
            float k = Smooth / VoxelSize;
            switch (Mode)
            {
                case StampMode.Subtract:
                    result.Distance = SdfCombine.SmoothDifference(result.Distance, s, 0f);
                    break;
                case StampMode.SmoothSubtract:
                    result.Distance = SdfCombine.SmoothDifference(result.Distance, s, k);
                    break;
                case StampMode.SmoothUnion:
                    result.Distance = SdfCombine.SmoothUnion(result.Distance, s, k);
                    break;
                default:
                    result.Distance = SdfCombine.SmoothUnion(result.Distance, s, 0f);
                    break;
            }

            return result;
        }
    }
}
