using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>
    /// Converts the bricks of a <see cref="TerrainField"/> inside a storage tile's footprint to <see cref="TileData"/> and
    /// back (T-06). Channels are stored as the field holds them (DECISIONS.md T02-3, T06-1), so a palette brick costs
    /// about 1.4 KB before compression.
    /// </summary>
    /// <remarks>
    /// Payload: uniform distance (short) and uniform material bits (uint), material encoding (byte), palette count
    /// (byte), then the distance block if per voxel, then the palette block or raw material block. Flags bit 0: distances
    /// stored per voxel; bits 1-2: <see cref="MaterialEncoding"/>.
    /// </remarks>
    public static unsafe class FieldTileSerializer
    {
        private const int FixedBytes = 8;

        /// <summary>Tile containing a brick (tiles are <paramref name="tileBricks"/> bricks wide on X and Z).</summary>
        public static int2 BrickToTile(int3 brick, int tileBricks) => CoordMath.FloorDiv(brick.xz, tileBricks);

        /// <summary>Exports the bricks of one tile, sorted by coordinate (reproducible files).</summary>
        public static TileData ExportTile(TerrainField field, int2 tile, int tileBricks)
        {
            var data = new TileData { Tile = tile, BrickShift = field.BrickShift };
            FieldSnapshot snapshot = field.Snapshot;
            var coords = new List<int3>();
            for (int i = 0; i < snapshot.Records.Length; i++)
            {
                int3 c = snapshot.Records[i].Coord;
                if (BrickToTile(c, tileBricks).Equals(tile))
                {
                    coords.Add(c);
                }
            }

            coords.Sort(CompareCoords);
            foreach (int3 c in coords)
            {
                snapshot.TryGetRecord(c, out BrickRecord record);
                data.Bricks.Add(Encode(field, record));
            }

            return data;
        }

        /// <summary>Tiles that contain at least one stored brick.</summary>
        public static HashSet<int2> OccupiedTiles(TerrainField field, int tileBricks)
        {
            var tiles = new HashSet<int2>();
            FieldSnapshot snapshot = field.Snapshot;
            for (int i = 0; i < snapshot.Records.Length; i++)
            {
                tiles.Add(BrickToTile(snapshot.Records[i].Coord, tileBricks));
            }

            return tiles;
        }

        /// <summary>Removes every brick of a tile's footprint from the field.</summary>
        public static void ClearTile(TerrainField field, int2 tile, int tileBricks)
        {
            var coords = new NativeList<int3>(Allocator.Temp);
            field.GetBrickCoords(coords);
            foreach (int3 c in coords)
            {
                if (BrickToTile(c, tileBricks).Equals(tile))
                {
                    field.RemoveBrick(c);
                }
            }

            coords.Dispose();
        }

        /// <summary>Writes the bricks of a tile into the field (replacing bricks with the same coordinates).</summary>
        /// <exception cref="InvalidDataException">The tile was written with a different brick size, or a payload is malformed.</exception>
        public static void Import(TileData data, TerrainField field)
        {
            if (data.BrickShift != field.BrickShift)
            {
                throw new InvalidDataException($"Tile {data.Tile} uses {1 << data.BrickShift}³ bricks, the field {field.BrickSize}³.");
            }

            foreach (TileBrick brick in data.Bricks)
            {
                Decode(field, brick);
            }
        }

        private static TileBrick Encode(TerrainField field, in BrickRecord record)
        {
            bool denseDistances = record.Distances != IntPtr.Zero;
            int length = FixedBytes + (denseDistances ? field.DistanceBlockBytes : 0) + MaterialBytes(field, record.Encoding);
            var payload = new byte[length];
            fixed (byte* p = payload)
            {
                *(short*)p = record.Uniform.Distance;
                *(uint*)(p + 2) = record.Uniform.MaterialBits;
                p[6] = (byte)record.Encoding;
                p[7] = record.PaletteCount;
                int offset = FixedBytes;
                if (denseDistances)
                {
                    UnsafeUtility.MemCpy(p + offset, (void*)record.Distances, field.DistanceBlockBytes);
                    offset += field.DistanceBlockBytes;
                }

                int materialBytes = MaterialBytes(field, record.Encoding);
                if (materialBytes > 0)
                {
                    UnsafeUtility.MemCpy(p + offset, (void*)record.Materials, materialBytes);
                }
            }

            return new TileBrick
            {
                Coord = record.Coord,
                Flags = (byte)((denseDistances ? 1 : 0) | ((int)record.Encoding << 1)),
                Payload = payload,
            };
        }

        private static void Decode(TerrainField field, in TileBrick brick)
        {
            bool denseDistances = (brick.Flags & 1) != 0;
            var encoding = (MaterialEncoding)((brick.Flags >> 1) & 3);
            int expected = FixedBytes + (denseDistances ? field.DistanceBlockBytes : 0) + MaterialBytes(field, encoding);
            if (brick.Payload == null || brick.Payload.Length != expected || encoding > MaterialEncoding.Raw)
            {
                throw new InvalidDataException("Malformed brick " + brick.Coord);
            }

            fixed (byte* p = brick.Payload)
            {
                Voxel uniform = Voxel.FromBits(*(short*)p, *(uint*)(p + 2));
                int paletteCount = p[7];
                if (encoding == MaterialEncoding.Palette && (paletteCount < 2 || paletteCount > FieldConstants.PaletteCapacity))
                {
                    throw new InvalidDataException("Malformed palette in brick " + brick.Coord);
                }

                byte* distances = denseDistances ? p + FixedBytes : null;
                byte* materials = encoding != MaterialEncoding.Uniform ? p + FixedBytes + (denseDistances ? field.DistanceBlockBytes : 0) : null;
                field.WriteEncodedBrick(brick.Coord, uniform, (short*)distances, encoding, paletteCount, materials);
            }
        }

        private static int MaterialBytes(TerrainField field, MaterialEncoding encoding)
        {
            switch (encoding)
            {
                case MaterialEncoding.Palette:
                    return field.PaletteBlockBytes;
                case MaterialEncoding.Raw:
                    return field.RawBlockBytes;
                default:
                    return 0;
            }
        }

        private static int CompareCoords(int3 a, int3 b)
        {
            if (a.y != b.y)
            {
                return a.y.CompareTo(b.y);
            }

            return a.z != b.z ? a.z.CompareTo(b.z) : a.x.CompareTo(b.x);
        }
    }
}
