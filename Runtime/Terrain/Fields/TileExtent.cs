using System;
using LowPolyWorldbuilder.Core;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>
    /// The world extent as a set of square tiles (DECISIONS.md P-6), in a form jobs can read. Meshing clips to it: only
    /// voxel columns inside a tile produce surface, so the terrain ends with an open edge at the extent border.
    /// </summary>
    /// <remarks>Modify only while no job that reads it is running (the mesh view completes its jobs inside <c>Update</c>).</remarks>
    public struct TileExtent : IDisposable
    {
        /// <summary>Tile coordinates (X, Z).</summary>
        public NativeParallelHashSet<int2> Tiles;

        /// <summary>Tile edge length in bricks.</summary>
        public int TileBricks;

        /// <summary>Creates an empty extent.</summary>
        public static TileExtent Create(int tileBricks, Allocator allocator, int capacity = 64)
        {
            if (tileBricks < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(tileBricks));
            }

            return new TileExtent { Tiles = new NativeParallelHashSet<int2>(capacity, allocator), TileBricks = tileBricks };
        }

        /// <summary>True once created. A default (not created) extent means "no clipping".</summary>
        public bool IsCreated => Tiles.IsCreated;

        /// <summary>Tile containing a brick.</summary>
        public int2 BrickToTile(int3 brick) => CoordMath.FloorDiv(brick.xz, TileBricks);

        /// <summary>True if the brick's column lies in a tile of the extent.</summary>
        public bool ContainsBrick(int3 brick) => Tiles.Contains(BrickToTile(brick));

        /// <summary>True if the voxel column (X, Z) lies in a tile of the extent.</summary>
        public bool ContainsColumn(int2 voxelXZ, int brickShift) => Tiles.Contains(CoordMath.FloorDiv(voxelXZ >> brickShift, TileBricks));

        /// <summary>Inclusive brick range (X, Z) of a tile.</summary>
        public int4 TileBrickRect(int2 tile) => new int4(tile * TileBricks, tile * TileBricks + TileBricks - 1);

        /// <summary>Frees the tile set.</summary>
        public void Dispose()
        {
            if (Tiles.IsCreated)
            {
                Tiles.Dispose();
            }
        }
    }
}
