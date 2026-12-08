using System.Runtime.CompilerServices;
using LowPolyWorldbuilder.Core;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>Which side of a target plane or height an op may change (ST-03, ST-04).</summary>
    public enum PlaneMode : byte
    {
        /// <summary>Removes terrain above the target and fills below it.</summary>
        Both = 0,

        /// <summary>Only removes terrain above the target.</summary>
        CutOnly = 1,

        /// <summary>Only fills space below the target.</summary>
        FillOnly = 2,
    }

    /// <summary>
    /// Flatten (T-10, ST-03): moves the surface under a brush towards a plane given by a point and a normal. The new
    /// distance is the old one blended towards the plane's distance by the brush weight times the strength, so a
    /// full-weight voxel lands exactly on the plane.
    /// </summary>
    public struct PlaneOp : IFieldOp
    {
        /// <summary>The placed brush (footprint and falloff).</summary>
        public BrushShape Shape;

        /// <summary>A point on the plane, in metres.</summary>
        public float3 Point;

        /// <summary>Unit plane normal, pointing out of the solid side.</summary>
        public float3 Normal;

        /// <summary>Cut, fill or both.</summary>
        public PlaneMode Mode;

        /// <summary>Strength 0 to 1.</summary>
        public float Strength;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>A flatten op. A zero normal means world up.</summary>
        public static PlaneOp Create(in BrushShape shape, float3 point, float3 normal, PlaneMode mode, float strength, float voxelSize)
        {
            return new PlaneOp
            {
                Shape = shape,
                Point = point,
                Normal = math.normalizesafe(normal, new float3(0f, 1f, 0f)),
                Mode = mode,
                Strength = math.saturate(strength),
                VoxelSize = voxelSize,
            };
        }

        /// <inheritdoc/>
        public Aabb Bounds => Shape.WorldBounds;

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
            float3 position = (float3)voxel * VoxelSize;
            float w = math.saturate(BrushMath.BrushWeightWorld(position, Shape) * Strength);
            if (w <= 0f)
            {
                return result;
            }

            float plane = math.clamp(math.dot(position - Point, Normal) / VoxelSize, -FieldConstants.MaxDistance, FieldConstants.MaxDistance);
            float target = Combine(result.Distance, plane, Mode);
            result.Distance += w * (target - result.Distance);
            return result;
        }

        /// <summary>Target distance of a voxel: the plane's distance, limited to cutting or filling.</summary>
        /// <param name="current">Distance before the edit, in voxels.</param>
        /// <param name="plane">Signed distance to the target surface (positive above), in voxels.</param>
        /// <param name="mode">Cut, fill or both.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Combine(float current, float plane, PlaneMode mode)
        {
            switch (mode)
            {
                case PlaneMode.CutOnly:
                    return math.max(current, plane);
                case PlaneMode.FillOnly:
                    return math.min(current, plane);
                default:
                    return plane;
            }
        }
    }
}
