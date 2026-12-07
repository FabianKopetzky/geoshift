using LowPolyWorldbuilder.Core;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>
    /// Terrain operations on whole extent tiles (DECISIONS.md P-6): flat ground for a new world, and adding a tile that
    /// starts flat and blends into its neighbours.
    /// </summary>
    public static class TileOperations
    {
        /// <summary>Default width of the blend from a neighbour's edge height to the base height, in metres.</summary>
        public const float DefaultBlendMetres = 32f;

        /// <summary>
        /// Adds a tile to the extent and fills it with ground at <paramref name="baseHeight"/>. Near each side that
        /// touches an existing tile, the height blends from that tile's edge height to the base height over
        /// <paramref name="blendMetres"/>, so the new tile joins without a step.
        /// </summary>
        /// <returns>False if the tile was already part of the extent (nothing changes).</returns>
        public static bool AddTile(TerrainField field, ref TileExtent extent, int2 tile, float baseHeight, byte material,
            float blendMetres = DefaultBlendMetres)
        {
            if (extent.Tiles.Contains(tile))
            {
                return false;
            }

            HeightfieldSource heights = BlendedHeights(field, extent, tile, baseHeight, material, blendMetres);
            try
            {
                extent.Tiles.Add(tile);
                Generate(field, heights);
            }
            finally
            {
                heights.Dispose();
            }

            return true;
        }

        /// <summary>Fills a tile with flat ground at <paramref name="height"/> (the tile need not be in an extent).</summary>
        public static void FillFlat(TerrainField field, int2 tile, int tileBricks, float height, byte material)
        {
            int tileVoxels = tileBricks * field.BrickSize;
            HeightfieldSource heights = HeightfieldSource.CreateFlat(tile * tileVoxels, tileVoxels, height, material, Allocator.TempJob);
            try
            {
                Generate(field, heights);
            }
            finally
            {
                heights.Dispose();
            }
        }

        /// <summary>
        /// Height of the topmost surface crossing in a voxel column, searched from <paramref name="searchTop"/> down
        /// over <paramref name="searchVoxels"/> voxels. Returns false if the column has no crossing in that range.
        /// </summary>
        public static bool TrySurfaceHeight(TerrainField field, int2 column, float searchTop, int searchVoxels, out float height)
        {
            FieldSnapshot snapshot = field.Snapshot;
            int top = (int)math.ceil(searchTop / field.VoxelSize);
            float above = snapshot.GetVoxel(new int3(column.x, top, column.y)).DistanceVoxels;
            for (int y = top - 1; y > top - searchVoxels; y--)
            {
                float d = snapshot.GetVoxel(new int3(column.x, y, column.y)).DistanceVoxels;
                if (d < 0f && above >= 0f)
                {
                    float t = d / (d - above);
                    height = (y + t) * field.VoxelSize;
                    return true;
                }

                above = d;
            }

            height = 0f;
            return false;
        }

        /// <summary>Heights of a new tile: the base height, blended towards the edge heights of existing neighbours.</summary>
        public static HeightfieldSource BlendedHeights(TerrainField field, in TileExtent extent, int2 tile, float baseHeight, byte material,
            float blendMetres)
        {
            int tileVoxels = extent.TileBricks * field.BrickSize;
            int2 min = tile * tileVoxels;
            HeightfieldSource heights = HeightfieldSource.CreateFlat(min, tileVoxels, baseHeight, material, Allocator.TempJob);
            int blendVoxels = math.max(1, (int)math.round(blendMetres / field.VoxelSize));
            int searchVoxels = 2048;
            float searchTop = baseHeight + searchVoxels * 0.5f * field.VoxelSize;

            // Edge heights per side: -X, +X, -Z, +Z (sampled in the neighbour's border column).
            var edges = new NativeArray<float>(4 * tileVoxels, Allocator.Temp);
            var hasSide = new bool4(
                extent.Tiles.Contains(tile + new int2(-1, 0)), extent.Tiles.Contains(tile + new int2(1, 0)),
                extent.Tiles.Contains(tile + new int2(0, -1)), extent.Tiles.Contains(tile + new int2(0, 1)));
            for (int i = 0; i < tileVoxels; i++)
            {
                edges[i] = SampleEdge(field, hasSide.x, new int2(min.x - 1, min.y + i), baseHeight, searchTop, searchVoxels);
                edges[tileVoxels + i] = SampleEdge(field, hasSide.y, new int2(min.x + tileVoxels, min.y + i), baseHeight, searchTop, searchVoxels);
                edges[2 * tileVoxels + i] = SampleEdge(field, hasSide.z, new int2(min.x + i, min.y - 1), baseHeight, searchTop, searchVoxels);
                edges[3 * tileVoxels + i] = SampleEdge(field, hasSide.w, new int2(min.x + i, min.y + tileVoxels), baseHeight, searchTop, searchVoxels);
            }

            for (int z = 0; z < tileVoxels; z++)
            {
                for (int x = 0; x < tileVoxels; x++)
                {
                    // Distance in columns to each side; weight 1 at the border, 0 at the blend width.
                    var distance = new float4(x, tileVoxels - 1 - x, z, tileVoxels - 1 - z);
                    float4 weight = 1f - math.smoothstep(0f, blendVoxels, distance);
                    weight = math.select(float4.zero, weight, hasSide);
                    var edge = new float4(edges[z], edges[tileVoxels + z], edges[2 * tileVoxels + x], edges[3 * tileVoxels + x]);
                    float total = math.csum(weight);
                    float h = baseHeight;
                    if (total > 0f)
                    {
                        // Weighted mean of the touching edges, faded to the base height by the strongest weight.
                        float edgeMean = math.csum(weight * edge) / total;
                        h = math.lerp(baseHeight, edgeMean, math.cmax(weight));
                    }

                    heights.SetHeight(min + new int2(x, z), h);
                }
            }

            edges.Dispose();
            return heights;
        }

        private static float SampleEdge(TerrainField field, bool exists, int2 column, float baseHeight, float searchTop, int searchVoxels)
        {
            return exists && TrySurfaceHeight(field, column, searchTop, searchVoxels, out float h) ? h : baseHeight;
        }

        private static void Generate(TerrainField field, HeightfieldSource heights)
        {
            IntAabb bounds = heights.BrickBounds(field.VoxelSize, field.BrickSize);

            // Between the surface band and the implicit ground level the bricks must be written explicitly: air above
            // the surface when the ground level is higher, solid below it when the ground level is lower.
            if (field.GroundBrickY != FieldConstants.NoGround)
            {
                int3 min = bounds.Min;
                int3 max = bounds.Max;
                min.y = math.min(min.y, field.GroundBrickY);
                max.y = math.max(max.y, field.GroundBrickY - 1);
                bounds = new IntAabb(min, max);
            }

            FieldGenerator.Generate(field, heights, bounds);
            field.CommitEdits();
        }
    }
}
