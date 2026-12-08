using LowPolyWorldbuilder.Core;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>What a <see cref="BrushOp"/> does.</summary>
    public enum BrushOpMode : byte
    {
        /// <summary>Adds terrain: moves the surface outwards along the push direction (ST-01).</summary>
        Raise = 0,

        /// <summary>Removes terrain: moves the surface inwards.</summary>
        Lower = 1,

        /// <summary>Relaxes the surface in 3D (ST-02).</summary>
        Smooth = 2,
    }

    /// <summary>Direction Raise and Lower push the surface.</summary>
    public enum PushDirection : byte
    {
        /// <summary>The surface normal averaged under the brush, so walls and overhangs move sideways (default).</summary>
        AveragedNormal = 0,

        /// <summary>World up.</summary>
        WorldUp = 1,
    }

    /// <summary>
    /// One brush dab as a field op (T-09): Raise/Lower displaces the surface along the averaged normal or world up and
    /// combines it with the old surface by smooth union or difference (ST-16); Smooth blends each distance towards its
    /// neighbourhood mean, optionally keeping the volume. The weight comes from <see cref="BrushMath.BrushWeight"/>;
    /// negative weights (Crater) turn a raise into a lower.
    /// </summary>
    public struct BrushOp : IFieldOp
    {
        /// <summary>Largest displacement of one dab in voxels (stays inside the stored distance band).</summary>
        public const float MaxStepVoxels = 1.5f;

        /// <summary>Displacement of one full-strength dab relative to the brush radius.</summary>
        public const float StepPerRadius = 0.08f;

        /// <summary>The placed brush.</summary>
        public BrushShape Shape;

        /// <summary>Raise, Lower or Smooth.</summary>
        public BrushOpMode Mode;

        /// <summary>Strength 0 to 1.</summary>
        public float Strength;

        /// <summary>Blend width of the union or difference with the old surface, 0 (hard) to 1 (two voxels).</summary>
        public float Blend;

        /// <summary>Push direction of Raise and Lower.</summary>
        public PushDirection Direction;

        /// <summary>Smooth keeps the enclosed volume (ST-02).</summary>
        public bool PreserveVolume;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>Push direction found by <see cref="Prepare"/>.</summary>
        public float3 PreparedDirection;

        /// <summary>Mean distance change that <see cref="Prepare"/> found Smooth would cause, removed again to keep the volume.</summary>
        public float VolumeCorrection;

        /// <summary>A Raise, Lower or Smooth op for a placed brush.</summary>
        public static BrushOp Create(in BrushShape shape, BrushOpMode mode, float strength, float voxelSize, float blend = 0.5f,
            PushDirection direction = PushDirection.AveragedNormal, bool preserveVolume = true)
        {
            return new BrushOp
            {
                Shape = shape,
                Mode = mode,
                Strength = math.saturate(strength),
                Blend = math.saturate(blend),
                Direction = direction,
                PreserveVolume = preserveVolume,
                VoxelSize = voxelSize,
                PreparedDirection = new float3(0f, 1f, 0f),
            };
        }

        /// <inheritdoc/>
        public Aabb Bounds => Shape.WorldBounds;

        /// <inheritdoc/>
        public int ReadMargin => 3;

        /// <summary>Displacement of a full-weight voxel in voxels.</summary>
        public float StepVoxels => math.min(MaxStepVoxels, StepPerRadius * math.cmax(Shape.Extents) / VoxelSize) * Strength;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
            bool push = Mode != BrushOpMode.Smooth;
            if (push && Direction == PushDirection.WorldUp)
            {
                PreparedDirection = new float3(0f, 1f, 0f);
                return;
            }

            if (!push && !PreserveVolume)
            {
                return;
            }

            // Sample the near-surface voxels under the brush (at most about 48³ samples).
            int stride = math.max(1, math.cmax(source.Size) / 48);
            float3 normalSum = float3.zero;
            float changeSum = 0f;
            float weightSum = 0f;
            for (int z = 1; z < source.Size.z - 1; z += stride)
            {
                for (int y = 1; y < source.Size.y - 1; y += stride)
                {
                    for (int x = 1; x < source.Size.x - 1; x += stride)
                    {
                        int3 v = source.Min + new int3(x, y, z);
                        float d = source.Distance(v);
                        if (math.abs(d) >= 1.5f)
                        {
                            continue;
                        }

                        float w = math.abs(BrushMath.BrushWeightWorld((float3)v * VoxelSize, Shape));
                        if (w <= 0f)
                        {
                            continue;
                        }

                        if (push)
                        {
                            normalSum += w * source.Gradient(v);
                        }
                        else
                        {
                            changeSum += w * (source.BoxAverage(v) - d);
                            weightSum += w;
                        }
                    }
                }
            }

            if (push)
            {
                PreparedDirection = math.normalizesafe(normalSum, new float3(0f, 1f, 0f));
            }
            else
            {
                VolumeCorrection = weightSum > 0f ? changeSum / weightSum : 0f;
            }
        }

        /// <inheritdoc/>
        public FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)
        {
            var result = new FieldSample { Distance = current.DistanceVoxels, MaterialBits = current.MaterialBits };
            float w = BrushMath.BrushWeightWorld((float3)voxel * VoxelSize, Shape);
            if (w == 0f)
            {
                return result;
            }

            float d = result.Distance;
            if (Mode == BrushOpMode.Smooth)
            {
                float k = math.saturate(Strength * math.abs(w));
                float target = source.BoxAverage(voxel) - (PreserveVolume ? VolumeCorrection : 0f);
                result.Distance = d + k * (target - d);
                return result;
            }

            // Signed amount: positive adds, negative removes. Crater weights below zero flip the action.
            float amount = (Mode == BrushOpMode.Raise ? 1f : -1f) * w;
            float h = StepVoxels * math.abs(amount);
            float blend = Blend * 2f * math.abs(w);
            if (amount > 0f)
            {
                float displaced = source.Sample((float3)voxel - PreparedDirection * h);
                result.Distance = SdfCombine.SmoothUnion(d, displaced, blend);
            }
            else
            {
                float displaced = source.Sample((float3)voxel + PreparedDirection * h);
                result.Distance = SdfCombine.SmoothMax(d, displaced, blend);
            }

            return result;
        }
    }
}
