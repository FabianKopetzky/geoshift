using System.Collections.Generic;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Data
{
    /// <summary>One stored brick of a tile: its coordinate, format flags and uncompressed payload.</summary>
    public struct TileBrick
    {
        /// <summary>Brick coordinate.</summary>
        public int3 Coord;

        /// <summary>Flags owned by the payload's producer (for terrain: which channels are stored per voxel).</summary>
        public byte Flags;

        /// <summary>Uncompressed payload.</summary>
        public byte[] Payload;
    }

    /// <summary>
    /// Content of one storage tile (DS-03): the bricks whose X and Z fall inside the tile's footprint. The Data module
    /// treats payloads as opaque bytes; <c>Terrain.Fields.FieldTileSerializer</c> fills and reads them.
    /// </summary>
    public sealed class TileData
    {
        /// <summary>Tile coordinate (X, Z).</summary>
        public int2 Tile;

        /// <summary>log2 of the brick edge length the payloads were written with.</summary>
        public int BrickShift;

        /// <summary>The bricks.</summary>
        public readonly List<TileBrick> Bricks = new List<TileBrick>();
    }
}
