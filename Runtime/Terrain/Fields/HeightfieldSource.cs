using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

[assembly: RegisterGenericJobType(typeof(FieldGenerator.ClassifyJob<HeightfieldSource>))]
[assembly: RegisterGenericJobType(typeof(FieldGenerator.FillJob<HeightfieldSource>))]

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>
    /// Ground given by one height per voxel column over a rectangle (flat starting state, new extent tiles, later
    /// heightmap import). The distance is the vertical distance to the surface, exact on flat ground and a close
    /// approximation on gentle slopes. Columns outside the rectangle use the nearest edge column.
    /// </summary>
    public unsafe struct HeightfieldSource : IFieldSource, IDisposable
    {
        /// <summary>Heights in metres, row-major (X fastest).</summary>
        [ReadOnly] public NativeArray<float> Heights;

        /// <summary>First voxel column (X, Z) of the rectangle.</summary>
        public int2 ColumnMin;

        /// <summary>Number of columns on X and Z.</summary>
        public int2 Size;

        /// <summary>Material of the ground.</summary>
        public byte Material;

        /// <summary>Creates a source for a rectangle of columns, every height set to <paramref name="height"/>.</summary>
        public static HeightfieldSource CreateFlat(int2 columnMin, int2 size, float height, byte material, Allocator allocator)
        {
            var source = new HeightfieldSource
            {
                Heights = new NativeArray<float>(size.x * size.y, allocator),
                ColumnMin = columnMin,
                Size = size,
                Material = material,
            };
            for (int i = 0; i < source.Heights.Length; i++)
            {
                source.Heights[i] = height;
            }

            return source;
        }

        /// <summary>Height of a voxel column in metres (clamped to the rectangle).</summary>
        public float HeightAt(int2 column)
        {
            int2 c = math.clamp(column - ColumnMin, 0, Size - 1);
            return Heights[c.y * Size.x + c.x];
        }

        /// <summary>Sets the height of a voxel column (must lie inside the rectangle).</summary>
        public void SetHeight(int2 column, float height)
        {
            int2 c = column - ColumnMin;
            Heights[c.y * Size.x + c.x] = height;
        }

        /// <summary>Lowest and highest height in the rectangle.</summary>
        public float2 HeightRange()
        {
            var range = new float2(float.MaxValue, float.MinValue);
            for (int i = 0; i < Heights.Length; i++)
            {
                range = new float2(math.min(range.x, Heights[i]), math.max(range.y, Heights[i]));
            }

            return range;
        }

        /// <summary>Inclusive brick range covering the rectangle and the distance band around all heights.</summary>
        public IntAabb BrickBounds(float voxelSize, int brickSize)
        {
            float2 range = HeightRange();
            float margin = (FieldConstants.MaxDistance + 1f) * voxelSize;
            float brickWorld = brickSize * voxelSize;
            int yMin = (int)math.floor((range.x - margin) / brickWorld);
            int yMax = (int)math.floor((range.y + margin) / brickWorld);
            int2 min = CoordMath.FloorDiv(ColumnMin, brickSize);
            int2 max = CoordMath.FloorDiv(ColumnMin + Size - 1, brickSize);
            return new IntAabb(new int3(min.x, yMin, min.y), new int3(max.x, yMax, max.y));
        }

        /// <inheritdoc/>
        public BrickClass Classify(int3 voxelMin, int size, float voxelSize, out Voxel solidValue)
        {
            solidValue = FieldConstants.Solid(Material);
            float low = float.MaxValue;
            float high = float.MinValue;
            for (int z = 0; z < size; z++)
            {
                for (int x = 0; x < size; x++)
                {
                    float h = HeightAt(voxelMin.xz + new int2(x, z));
                    low = math.min(low, h);
                    high = math.max(high, h);
                }
            }

            float band = FieldConstants.MaxDistance * voxelSize;
            float bottom = voxelMin.y * voxelSize;
            float top = (voxelMin.y + size - 1) * voxelSize;
            if (bottom > high + band)
            {
                return BrickClass.Air;
            }

            return top < low - band ? BrickClass.Solid : BrickClass.Surface;
        }

        /// <inheritdoc/>
        public void Fill(int3 voxelMin, int size, float voxelSize, Voxel* output)
        {
            for (int z = 0; z < size; z++)
            {
                for (int x = 0; x < size; x++)
                {
                    float h = HeightAt(voxelMin.xz + new int2(x, z));
                    for (int y = 0; y < size; y++)
                    {
                        float d = ((voxelMin.y + y) * voxelSize - h) / voxelSize;
                        output[(z * size + y) * size + x] = Voxel.FromDistance(d, Material);
                    }
                }
            }
        }

        /// <summary>Frees the heights.</summary>
        public void Dispose()
        {
            if (Heights.IsCreated)
            {
                Heights.Dispose();
            }
        }
    }
}
