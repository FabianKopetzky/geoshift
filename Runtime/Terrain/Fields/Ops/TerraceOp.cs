using Unity.Mathematics;
using LowPolyWorldbuilder.Core;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>
    /// Terrace (T-38, ST-09): turns the slopes under a brush into stepped shelves. The top surface height <c>h</c> of every
    /// column is mapped to a terraced height <c>H(h)</c> with flat treads at multiples of <see cref="Interval"/> (plus
    /// <see cref="Offset"/>) and risers between them; the column's surface is then shifted by <c>H(h) - h</c>, so the old
    /// field's shape is kept and only the height changes. Only columns whose surface faces up change.
    /// </summary>
    public struct TerraceOp : IFieldOp
    {
        /// <summary>Largest interval in voxels (a column moves by less than the column search reaches).</summary>
        public const float MaxIntervalVoxels = 10f;

        /// <summary>The placed brush (footprint and falloff).</summary>
        public BrushShape Shape;

        /// <summary>Height between two shelves in metres.</summary>
        public float Interval;

        /// <summary>World height of a shelf in metres (shelves lie at <c>Offset + k · Interval</c>).</summary>
        public float Offset;

        /// <summary>Riser share of the interval, 0.02 (steep steps, wide treads) to 1 (gentle waves).</summary>
        public float Slope;

        /// <summary>Strength 0 to 1.</summary>
        public float Strength;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>A terrace op; the interval is at least one voxel.</summary>
        public static TerraceOp Create(in BrushShape shape, float interval, float offset, float slope, float strength, float voxelSize)
        {
            return new TerraceOp
            {
                Shape = shape,
                Interval = math.clamp(interval, voxelSize, MaxIntervalVoxels * voxelSize),
                Offset = offset,
                Slope = math.clamp(slope, 0.02f, 1f),
                Strength = math.saturate(strength),
                VoxelSize = voxelSize,
            };
        }

        /// <summary>
        /// Terraced height of a surface height: flat treads at <c>offset + k · interval</c> joined by smooth risers that occupy
        /// the top <paramref name="slope"/> share of every interval.
        /// </summary>
        public static float Height(float height, float interval, float offset, float slope)
        {
            float s = (height - offset) / interval;
            float f = math.floor(s);
            float t = s - f;
            float r = math.clamp(slope, 0.02f, 1f);
            float u = math.saturate((t - (1f - r)) / r);
            u = u * u * (3f - 2f * u);
            return offset + (f + u) * interval;
        }

        /// <inheritdoc/>
        public Aabb Bounds
        {
            get
            {
                Aabb b = Shape.WorldBounds;
                float up = Interval + (SurfaceColumn.SearchVoxels + 2) * VoxelSize;
                return new Aabb(b.Min - new float3(0f, up, 0f), b.Max + new float3(0f, up, 0f));
            }
        }

        /// <inheritdoc/>
        public int ReadMargin => SurfaceColumn.SearchVoxels + (int)math.ceil(Interval / VoxelSize) + 2;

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
            if (w <= 0f
                || !SurfaceColumn.TryHeight(source, voxel.x, voxel.z, voxel.y + SurfaceColumn.SearchVoxels, voxel.y - SurfaceColumn.SearchVoxels, out float hv)
                || !SurfaceColumn.FacesUp(source, voxel.x, hv, voxel.z))
            {
                return result;
            }

            float h = hv * VoxelSize;
            float shift = (Height(h, Interval, Offset, Slope) - h) / VoxelSize * w;
            result.Distance = source.Sample((float3)voxel - new float3(0f, shift, 0f));
            return result;
        }
    }
}
