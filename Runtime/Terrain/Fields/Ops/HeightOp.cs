using LowPolyWorldbuilder.Core;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>
    /// Level (T-10, ST-04): brings the terrain under a brush to an absolute world height. The brush acts as a vertical
    /// column: its weight is taken in the horizontal slice through the brush centre, and the op reaches from the brush
    /// down or up to the target height. Optional limits cap how far the surface may move down (<see cref="MaxCut"/>) or
    /// up (<see cref="MaxFill"/>), so terrain far from the target moves only part of the way (DECISIONS T10-2).
    /// </summary>
    public struct HeightOp : IFieldOp
    {
        /// <summary>Largest cut or fill limit in voxels; larger limits are clamped (they widen the read region).</summary>
        public const float MaxLimitVoxels = 32f;

        /// <summary>The placed brush (footprint and falloff).</summary>
        public BrushShape Shape;

        /// <summary>Target height in metres.</summary>
        public float Height;

        /// <summary>Cut, fill or both.</summary>
        public PlaneMode Mode;

        /// <summary>Strength 0 to 1.</summary>
        public float Strength;

        /// <summary>Largest downward move of the surface in metres; 0 means no limit.</summary>
        public float MaxCut;

        /// <summary>Largest upward move of the surface in metres; 0 means no limit.</summary>
        public float MaxFill;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>A level op. Limits of 0 mean unlimited; limits are clamped to <see cref="MaxLimitVoxels"/>.</summary>
        public static HeightOp Create(in BrushShape shape, float height, PlaneMode mode, float strength, float voxelSize, float maxCut = 0f,
            float maxFill = 0f)
        {
            float limit = MaxLimitVoxels * voxelSize;
            return new HeightOp
            {
                Shape = shape,
                Height = height,
                Mode = mode,
                Strength = math.saturate(strength),
                MaxCut = math.clamp(maxCut, 0f, limit),
                MaxFill = math.clamp(maxFill, 0f, limit),
                VoxelSize = voxelSize,
            };
        }

        /// <inheritdoc/>
        public Aabb Bounds
        {
            get
            {
                Aabb b = Shape.WorldBounds;
                float reach = math.cmax(Shape.Extents) + 2f * VoxelSize;
                float low = math.min(Height, Shape.Center.y) - reach;
                float high = math.max(Height, Shape.Center.y) + reach;
                return new Aabb(new float3(b.Min.x, low, b.Min.z), new float3(b.Max.x, high, b.Max.z));
            }
        }

        /// <inheritdoc/>
        public int ReadMargin => (int)math.ceil(math.max(MaxCut, MaxFill) / VoxelSize) + 1;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
        }

        /// <inheritdoc/>
        public FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)
        {
            var result = new FieldSample { Distance = current.DistanceVoxels, MaterialBits = current.MaterialBits };
            float3 position = (float3)voxel * VoxelSize;
            float w = math.saturate(BrushMath.BrushWeightWorld(new float3(position.x, Shape.Center.y, position.z), Shape) * Strength);
            if (w <= 0f)
            {
                return result;
            }

            float d = result.Distance;
            float plane = math.clamp((position.y - Height) / VoxelSize, -FieldConstants.MaxDistance, FieldConstants.MaxDistance);
            float target = d;
            if (Mode != PlaneMode.FillOnly)
            {
                // A voxel above the target is removed unless the surface is more than MaxCut above it: the old field
                // shifted down by MaxCut bounds the cut.
                float cut = MaxCut > 0f ? math.min(plane, source.Sample((float3)voxel + new float3(0f, MaxCut / VoxelSize, 0f))) : plane;
                target = math.max(target, cut);
            }

            if (Mode != PlaneMode.CutOnly)
            {
                float fill = MaxFill > 0f ? math.max(plane, source.Sample((float3)voxel - new float3(0f, MaxFill / VoxelSize, 0f))) : plane;
                target = math.min(target, fill);
            }

            result.Distance = d + w * (target - d);
            return result;
        }
    }
}
