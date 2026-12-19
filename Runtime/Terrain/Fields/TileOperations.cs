using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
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
            float blendMetres = DefaultBlendMetres) => AddTile(field, ref extent, tile, baseHeight, material, blendMetres, null);

        /// <summary>
        /// <see cref="AddTile(TerrainField, ref TileExtent, int2, float, byte, float)"/> that tells
        /// <paramref name="recorder"/> about every brick before it is written, so the expansion can be undone.
        /// </summary>
        /// <returns>False if the tile was already part of the extent (nothing changes).</returns>
        public static bool AddTile(TerrainField field, ref TileExtent extent, int2 tile, float baseHeight, byte material,
            float blendMetres, IFieldEditRecorder recorder)
        {
            if (extent.Tiles.Contains(tile))
            {
                return false;
            }

            HeightfieldSource heights = BlendedHeights(field, extent, tile, baseHeight, material, blendMetres);
            try
            {
                extent.Tiles.Add(tile);
                Generate(field, heights, recorder);
                MarkBorderDirty(field, extent, tile);
                field.CommitEdits();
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
                Generate(field, heights, null);
            }
            finally
            {
                heights.Dispose();
            }
        }

        /// <summary>
        /// Removes a tile from the extent and deletes every brick in its columns, so the space holds no terrain data and
        /// a later <see cref="AddTile(TerrainField, ref TileExtent, int2, float, byte, float)"/> starts clean. Each brick
        /// is reported to <paramref name="recorder"/> (may be null) before it is removed.
        /// </summary>
        /// <returns>False if the tile was not part of the extent (nothing changes).</returns>
        public static bool RemoveTile(TerrainField field, ref TileExtent extent, int2 tile, IFieldEditRecorder recorder = null)
        {
            if (!extent.Tiles.Contains(tile))
            {
                return false;
            }

            List<int3> bricks = BricksInTile(field, extent.TileBricks, tile);
            foreach (int3 brick in bricks)
            {
                recorder?.BeforeBrickWrite(field, brick);
                field.RemoveBrick(brick);
            }

            extent.Tiles.Remove(tile);
            MarkBorderDirty(field, extent, tile);
            field.CommitEdits();
            return true;
        }

        /// <summary>Coordinates of the stored bricks whose columns lie in a tile.</summary>
        public static List<int3> BricksInTile(TerrainField field, int tileBricks, int2 tile)
        {
            var result = new List<int3>();
            using (var all = new NativeList<int3>(math.max(16, field.BrickCount), Allocator.Temp))
            {
                field.GetBrickCoords(all);
                for (int i = 0; i < all.Length; i++)
                {
                    if (math.all(CoordMath.FloorDiv(all[i].xz, tileBricks) == tile))
                    {
                        result.Add(all[i]);
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Marks the bricks of a tile and a one-brick ring around it as changed, over the height range the field holds
        /// there, so meshes along a changed extent border are rebuilt (the open edge moves with the extent).
        /// </summary>
        public static void MarkBorderDirty(TerrainField field, in TileExtent extent, int2 tile)
        {
            int tb = extent.TileBricks;
            int2 min = tile * tb - 1;
            int2 max = tile * tb + tb;
            int minY = int.MaxValue, maxY = int.MinValue;
            using (var all = new NativeList<int3>(math.max(16, field.BrickCount), Allocator.Temp))
            {
                field.GetBrickCoords(all);
                for (int i = 0; i < all.Length; i++)
                {
                    int3 b = all[i];
                    if (b.x >= min.x && b.x <= max.x && b.z >= min.y && b.z <= max.y)
                    {
                        minY = math.min(minY, b.y);
                        maxY = math.max(maxY, b.y);
                    }
                }
            }

            if (field.GroundBrickY != FieldConstants.NoGround)
            {
                minY = math.min(minY, field.GroundBrickY - 1);
                maxY = math.max(maxY, field.GroundBrickY);
            }

            if (minY > maxY)
            {
                return;
            }

            field.Dirty.MarkDirty(new IntAabb(new int3(min.x, minY, min.y), new int3(max.x, maxY, max.y)));
        }

        /// <summary>
        /// Height of the topmost surface crossing in a voxel column, searched from <paramref name="searchTop"/> down
        /// over <paramref name="searchVoxels"/> voxels. Returns false if the column has no crossing in that range.
        /// </summary>
        public static bool TrySurfaceHeight(TerrainField field, int2 column, float searchTop, int searchVoxels, out float height)
        {
            field.EnsureResident(new int3(column.x >> field.BrickShift, 0, column.y >> field.BrickShift), new int3(column.x >> field.BrickShift, 0, column.y >> field.BrickShift));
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

        private static void Generate(TerrainField field, HeightfieldSource heights, IFieldEditRecorder recorder)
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

            if (recorder != null)
            {
                for (int y = bounds.Min.y; y <= bounds.Max.y; y++)
                {
                    for (int z = bounds.Min.z; z <= bounds.Max.z; z++)
                    {
                        for (int x = bounds.Min.x; x <= bounds.Max.x; x++)
                        {
                            recorder.BeforeBrickWrite(field, new int3(x, y, z));
                        }
                    }
                }
            }

            FieldGenerator.Generate(field, heights, bounds);
            field.CommitEdits();
        }
    }
}
