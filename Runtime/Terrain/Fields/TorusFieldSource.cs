using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

[assembly: RegisterGenericJobType(typeof(FieldGenerator.ClassifyJob<TorusFieldSource>))]
[assembly: RegisterGenericJobType(typeof(FieldGenerator.FillJob<TorusFieldSource>))]

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>A solid torus around the Y axis with an exact distance field. Used by tests and demos.</summary>
    public unsafe struct TorusFieldSource : IFieldSource
    {
        /// <summary>Center in metres.</summary>
        public float3 Center;

        /// <summary>Distance from the center to the middle of the tube, in metres.</summary>
        public float MajorRadius;

        /// <summary>Radius of the tube in metres.</summary>
        public float MinorRadius;

        /// <summary>Material of the solid.</summary>
        public byte Material;

        /// <summary>Signed distance in metres at a world position.</summary>
        public float Distance(float3 p)
        {
            float3 l = p - Center;
            var q = new float2(math.length(l.xz) - MajorRadius, l.y);
            return math.length(q) - MinorRadius;
        }

        /// <summary>Inclusive brick range that covers the torus plus the distance band.</summary>
        public IntAabb BrickBounds(float voxelSize, int brickSize)
        {
            float margin = (FieldConstants.MaxDistance + 1f) * voxelSize;
            var extent = new float3(MajorRadius + MinorRadius + margin, MinorRadius + margin, MajorRadius + MinorRadius + margin);
            float brickWorld = brickSize * voxelSize;
            return new IntAabb((int3)math.floor((Center - extent) / brickWorld), (int3)math.floor((Center + extent) / brickWorld));
        }

        /// <inheritdoc/>
        public BrickClass Classify(int3 voxelMin, int size, float voxelSize, out Voxel solidValue)
        {
            solidValue = FieldConstants.Solid(Material);
            float3 min = (float3)voxelMin * voxelSize;
            float3 max = (float3)(voxelMin + size - 1) * voxelSize;
            float halfDiagonal = math.length(max - min) * 0.5f;
            float d = Distance((min + max) * 0.5f);
            float band = FieldConstants.MaxDistance * voxelSize;
            if (d > halfDiagonal + band)
            {
                return BrickClass.Air;
            }

            return d < -(halfDiagonal + band) ? BrickClass.Solid : BrickClass.Surface;
        }

        /// <inheritdoc/>
        public void Fill(int3 voxelMin, int size, float voxelSize, Voxel* output)
        {
            int i = 0;
            for (int z = 0; z < size; z++)
            {
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        float3 p = (float3)(voxelMin + new int3(x, y, z)) * voxelSize;
                        output[i++] = Voxel.FromDistance(Distance(p) / voxelSize, Material);
                    }
                }
            }
        }
    }
}
