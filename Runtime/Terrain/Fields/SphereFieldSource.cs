using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

[assembly: RegisterGenericJobType(typeof(FieldGenerator.ClassifyJob<SphereFieldSource>))]
[assembly: RegisterGenericJobType(typeof(FieldGenerator.FillJob<SphereFieldSource>))]

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>A solid sphere with an exact distance field. Used by tests and demos.</summary>
    public unsafe struct SphereFieldSource : IFieldSource
    {
        /// <summary>Center in metres.</summary>
        public float3 Center;

        /// <summary>Radius in metres.</summary>
        public float Radius;

        /// <summary>Material of the solid.</summary>
        public byte Material;

        /// <summary>Inclusive brick range that covers the sphere plus the distance band.</summary>
        public IntAabb BrickBounds(float voxelSize, int brickSize)
        {
            float margin = Radius + (FieldConstants.MaxDistance + 1f) * voxelSize;
            float brickWorld = brickSize * voxelSize;
            return new IntAabb((int3)math.floor((Center - margin) / brickWorld), (int3)math.floor((Center + margin) / brickWorld));
        }

        /// <inheritdoc/>
        public BrickClass Classify(int3 voxelMin, int size, float voxelSize, out Voxel solidValue)
        {
            solidValue = FieldConstants.Solid(Material);
            float3 min = (float3)voxelMin * voxelSize;
            float3 max = (float3)(voxelMin + size - 1) * voxelSize;
            float3 center = (min + max) * 0.5f;
            float halfDiagonal = math.length(max - min) * 0.5f;
            float d = math.distance(center, Center) - Radius;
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
                        output[i++] = Voxel.FromDistance((math.distance(p, Center) - Radius) / voxelSize, Material);
                    }
                }
            }
        }
    }
}
