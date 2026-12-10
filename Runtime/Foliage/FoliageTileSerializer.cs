using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Data;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// Converts foliage tiles to and from the body of <c>foliage/tile_x_z.lpwf</c> files (T-23), and loads or saves a
    /// whole <see cref="FoliageGrid"/> through a <see cref="WorldDataStore"/>.
    /// </summary>
    /// <remarks>
    /// Body (version 1): tile X and Z (int), tile size (float), base height (float), Y step (float); the tile's type
    /// table (count, then one GUID string per local type ID); the instance count; then the instances, 24 bytes each,
    /// whose type IDs are local to the file. Loading remaps them to the grid's <see cref="FoliageTypeTable"/>.
    /// Instances are stored uncompressed: random seeds and rotations leave little for Deflate to gain (DECISIONS T23-3).
    /// </remarks>
    public static class FoliageTileSerializer
    {
        /// <summary>Encodes a tile; null for an empty tile (deletes the file).</summary>
        public static unsafe byte[] Write(FoliageTile tile, FoliageTypeTable types)
        {
            if (tile == null || tile.Count == 0)
            {
                return null;
            }

            var copy = new FoliageInstance[tile.Count];
            tile.Instances.CopyTo(copy);
            var localOf = new Dictionary<int, int>();
            var guids = new List<string>();
            for (int i = 0; i < copy.Length; i++)
            {
                ref FoliageInstance inst = ref copy[i];
                int id = inst.TypeId;
                if (!localOf.TryGetValue(id, out int local))
                {
                    local = guids.Count;
                    localOf.Add(id, local);
                    guids.Add(types.GuidOf(id) ?? throw new InvalidOperationException($"Foliage type ID {id} is not in the type table."));
                }

                inst.TypeVariant = FoliageInstance.MakeTypeVariant(local, inst.Variant);
            }

            using (var stream = new MemoryStream(64 + guids.Count * 40 + copy.Length * FoliageInstance.Size))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(tile.Coord.x);
                writer.Write(tile.Coord.y);
                writer.Write(tile.Size);
                writer.Write(tile.Quantizer.Origin.y);
                writer.Write(tile.Quantizer.StepY);
                writer.Write(guids.Count);
                foreach (string g in guids)
                {
                    writer.Write(g);
                }

                writer.Write(copy.Length);
                writer.Flush();
                var bytes = new byte[copy.Length * FoliageInstance.Size];
                fixed (FoliageInstance* src = copy)
                fixed (byte* dst = bytes)
                {
                    UnsafeUtility.MemCpy(dst, src, bytes.Length);
                }

                writer.Write(bytes);
                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>Decodes a body into the grid's tile (replacing its content) and remaps type IDs.</summary>
        /// <exception cref="InvalidDataException">The body is inconsistent with the grid (tile size, truncated data).</exception>
        public static unsafe FoliageTile Read(byte[] body, FoliageGrid grid)
        {
            using (var reader = new BinaryReader(new MemoryStream(body)))
            {
                var coord = new int2(reader.ReadInt32(), reader.ReadInt32());
                float size = reader.ReadSingle();
                float baseY = reader.ReadSingle();
                float stepY = reader.ReadSingle();
                if (math.abs(size - grid.TileSize) > 1e-3f || math.abs(stepY - FoliageQuantizer.DefaultStepY) > 1e-9f)
                {
                    throw new InvalidDataException($"Foliage tile {coord} was written for {size} m tiles (world: {grid.TileSize} m).");
                }

                int typeCount = reader.ReadInt32();
                var remap = new int[typeCount];
                for (int i = 0; i < typeCount; i++)
                {
                    remap[i] = grid.Types.GetOrAdd(reader.ReadString());
                }

                int count = reader.ReadInt32();
                long remaining = body.Length - reader.BaseStream.Position;
                if (count < 0 || remaining != (long)count * FoliageInstance.Size)
                {
                    throw new InvalidDataException($"Foliage tile {coord} is truncated.");
                }

                var instances = new NativeArray<FoliageInstance>(count, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                try
                {
                    fixed (byte* src = body)
                    {
                        UnsafeUtility.MemCpy(instances.GetUnsafePtr(), src + reader.BaseStream.Position, remaining);
                    }

                    for (int i = 0; i < count; i++)
                    {
                        FoliageInstance inst = instances[i];
                        int local = inst.TypeId;
                        if (local >= typeCount)
                        {
                            throw new InvalidDataException($"Foliage tile {coord}: instance {i} has type {local} of {typeCount}.");
                        }

                        inst.TypeVariant = FoliageInstance.MakeTypeVariant(remap[local], inst.Variant);
                        instances[i] = inst;
                    }

                    FoliageTile tile = grid.GetOrCreateTile(coord, count);
                    tile.Clear();
                    tile.SetBaseHeight(baseY);
                    tile.AddQuantized(instances);
                    return tile;
                }
                finally
                {
                    instances.Dispose();
                }
            }
        }

        /// <summary>Loads every foliage tile file into the grid; nothing is dirty afterwards.</summary>
        /// <returns>Number of tiles loaded.</returns>
        public static int LoadAll(WorldDataStore store, FoliageGrid grid)
        {
            List<int2> tiles = store.ListFoliageTiles();
            foreach (int2 t in tiles)
            {
                byte[] body = store.ReadFoliageTile(t);
                if (body != null)
                {
                    Read(body, grid);
                }
            }

            grid.ClearDirty();
            return tiles.Count;
        }

        /// <summary>Writes every dirty tile of the grid (empty or removed tiles delete their file).</summary>
        /// <returns>Number of tiles written or deleted.</returns>
        public static int SaveDirty(WorldDataStore store, FoliageGrid grid)
        {
            var dirty = new List<int2>(grid.DirtyTiles);
            foreach (int2 t in dirty)
            {
                store.WriteFoliageTile(t, Write(grid.GetTile(t), grid.Types));
            }

            grid.ClearDirty();
            return dirty.Count;
        }

        /// <summary>Writes every tile of the grid and deletes foliage files of tiles without instances.</summary>
        /// <returns>Number of tiles written.</returns>
        public static int SaveAll(WorldDataStore store, FoliageGrid grid)
        {
            var written = new HashSet<int2>();
            foreach (int2 t in grid.SortedTiles())
            {
                byte[] body = Write(grid.GetTile(t), grid.Types);
                store.WriteFoliageTile(t, body);
                if (body != null)
                {
                    written.Add(t);
                }
            }

            foreach (int2 t in store.ListFoliageTiles())
            {
                if (!written.Contains(t))
                {
                    store.WriteFoliageTile(t, null);
                }
            }

            grid.ClearDirty();
            return written.Count;
        }
    }
}
