using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Zones;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// Connects a <see cref="WorldAsset"/>'s terrain field with its <see cref="WorldDataStore"/> (T-06): creates the
    /// field with the asset's settings, loads and saves tiles, and turns field edits into dirty tiles through its own
    /// <see cref="DirtyChannel"/>.
    /// </summary>
    public sealed class WorldStorage : IDisposable
    {
        private readonly NativeList<int3> _drained = new NativeList<int3>(256, Allocator.Persistent);
        private DirtyChannel _channel;
        private TerrainField _field;

        /// <summary>Creates storage for an asset and a data folder.</summary>
        public WorldStorage(WorldAsset asset, WorldDataStore store)
        {
            Asset = asset ? asset : throw new ArgumentNullException(nameof(asset));
            Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        /// <summary>The world settings.</summary>
        public WorldAsset Asset { get; }

        /// <summary>The data folder.</summary>
        public WorldDataStore Store { get; }

        /// <summary>Tile edge length in bricks.</summary>
        public int TileBricks => Asset.TileSizeBricks;

        /// <summary>Creates an empty field with the asset's voxel size and ground level.</summary>
        public TerrainField CreateField(NativeScope scope, int initialCapacity = 1 << 14)
        {
            return new TerrainField(scope, Asset.VoxelSize, FieldConstants.BrickShift, initialCapacity, Asset.GroundBrickY);
        }

        /// <summary>Creates an empty foliage grid with the world's tile size and type table (T-23).</summary>
        public FoliageGrid CreateFoliage(NativeScope scope) => new FoliageGrid(scope, Asset.TileWorldSize, new FoliageTypeTable(Asset.FoliageTypes));

        /// <summary>Loads every foliage tile file into a grid; nothing is dirty afterwards.</summary>
        /// <returns>Number of tiles loaded.</returns>
        public int LoadFoliage(FoliageGrid foliage) => FoliageTileSerializer.LoadAll(Store, foliage);

        /// <summary>Writes every changed foliage tile.</summary>
        /// <returns>Number of tiles written or deleted.</returns>
        public int SaveFoliage(FoliageGrid foliage) => FoliageTileSerializer.SaveDirty(Store, foliage);

        /// <summary>
        /// Loads the world's zones (T-34) from <c>zones.lpwz</c> and syncs the schema snapshot. A missing file gives an empty
        /// set; a damaged one is reported and replaced by an empty set (the file is kept until the next save).
        /// </summary>
        public ZoneSet LoadZones()
        {
            ZoneSet set = null;
            string path = System.IO.Path.Combine(Store.Folder, ZoneSet.FileName);
            if (System.IO.File.Exists(path))
            {
                try
                {
                    set = ZoneSet.FromBytes(System.IO.File.ReadAllBytes(path));
                }
                catch (System.IO.InvalidDataException e)
                {
                    UnityEngine.Debug.LogError("[Geoshift] Could not read " + path + ": " + e.Message);
                }
            }

            set ??= new ZoneSet();
            set.SyncSchema(Asset.ZoneSchema);
            set.MarkSaved();
            return set;
        }

        /// <summary>Writes the zones atomically if they changed (an empty set deletes the file).</summary>
        /// <returns>1 if a file was written or deleted, otherwise 0.</returns>
        public int SaveZones(ZoneSet zones)
        {
            if (zones == null || !zones.IsDirty)
            {
                return 0;
            }

            string path = System.IO.Path.Combine(Store.Folder, ZoneSet.FileName);
            if (zones.Zones.Count == 0)
            {
                AtomicFile.Delete(path);
            }
            else
            {
                System.IO.Directory.CreateDirectory(Store.Folder);
                AtomicFile.Write(path, zones.ToBytes());
            }

            zones.MarkSaved();
            return 1;
        }

        /// <summary>
        /// Loads the world's protection volumes (T-39) from <c>protection.lpwv</c>; a missing or damaged file gives an empty
        /// list (a damaged file is kept until the next save).
        /// </summary>
        public ProtectionList LoadProtection()
        {
            string path = System.IO.Path.Combine(Store.Folder, ProtectionList.FileName);
            if (System.IO.File.Exists(path))
            {
                try
                {
                    return ProtectionList.FromBytes(System.IO.File.ReadAllBytes(path));
                }
                catch (System.IO.InvalidDataException e)
                {
                    UnityEngine.Debug.LogError("[Geoshift] Could not read " + path + ": " + e.Message);
                }
            }

            return new ProtectionList();
        }

        /// <summary>Writes the protection volumes atomically if they changed (an empty list deletes the file).</summary>
        /// <returns>1 if a file was written or deleted, otherwise 0.</returns>
        public int SaveProtection(ProtectionList protection)
        {
            if (protection == null || !protection.IsDirty)
            {
                return 0;
            }

            string path = System.IO.Path.Combine(Store.Folder, ProtectionList.FileName);
            if (protection.Entries.Count == 0)
            {
                AtomicFile.Delete(path);
            }
            else
            {
                System.IO.Directory.CreateDirectory(Store.Folder);
                AtomicFile.Write(path, protection.ToBytes());
            }

            protection.MarkSaved();
            return 1;
        }

        /// <summary>Loads the markers authored in the World Scene (T-37) from <c>markers.lpwm</c>; a missing or damaged file gives an empty set.</summary>
        public MapMarkerSet LoadMarkers()
        {
            string path = System.IO.Path.Combine(Store.Folder, MapMarkerSet.FileName);
            if (System.IO.File.Exists(path))
            {
                try
                {
                    return MapMarkerSet.FromBytes(System.IO.File.ReadAllBytes(path));
                }
                catch (System.IO.InvalidDataException e)
                {
                    UnityEngine.Debug.LogError("[Geoshift] Could not read " + path + ": " + e.Message);
                }
            }

            return new MapMarkerSet();
        }

        /// <summary>Writes the authored markers if they differ from the file (an empty set deletes it).</summary>
        /// <returns>1 if a file was written or deleted, otherwise 0.</returns>
        public int SaveMarkers(MapMarkerSet markers)
        {
            if (markers == null)
            {
                return 0;
            }

            string path = System.IO.Path.Combine(Store.Folder, MapMarkerSet.FileName);
            bool exists = System.IO.File.Exists(path);
            if (markers.Markers.Count == 0)
            {
                if (!exists)
                {
                    return 0;
                }

                AtomicFile.Delete(path);
                return 1;
            }

            byte[] bytes = markers.ToBytes();
            if (exists && System.Linq.Enumerable.SequenceEqual(System.IO.File.ReadAllBytes(path), bytes))
            {
                return 0;
            }

            System.IO.Directory.CreateDirectory(Store.Folder);
            AtomicFile.Write(path, bytes);
            return 1;
        }

        /// <summary>Starts tracking edits of a field (one field per storage).</summary>
        public void Attach(TerrainField field)
        {
            Detach();
            _field = field ?? throw new ArgumentNullException(nameof(field));
            _channel = field.Dirty.CreateChannel("WorldStorage");
        }

        /// <summary>Stops tracking edits.</summary>
        public void Detach()
        {
            _channel?.Dispose();
            _channel = null;
            _field = null;
        }

        /// <summary>Loads every tile file into the field and forgets the resulting changes (nothing is dirty afterwards).</summary>
        /// <returns>Number of tiles loaded.</returns>
        public int LoadAll(TerrainField field)
        {
            List<int2> tiles = Store.ListTiles();
            foreach (int2 tile in tiles)
            {
                TileData data = Store.ReadTile(tile);
                if (data != null)
                {
                    FieldTileSerializer.Import(data, field);
                }
            }

            field.CommitEdits();
            _channel?.Clear();
            Store.ClearDirty();
            return tiles.Count;
        }

        /// <summary>Moves field changes into the store's dirty-tile set.</summary>
        public void CollectChanges()
        {
            if (_channel == null)
            {
                return;
            }

            _drained.Clear();
            _channel.Drain(_drained);
            for (int i = 0; i < _drained.Length; i++)
            {
                Store.MarkTileDirty(FieldTileSerializer.BrickToTile(_drained[i], TileBricks));
            }
        }

        /// <summary>Writes every dirty tile of the attached field.</summary>
        /// <returns>Number of tiles written or deleted.</returns>
        public int SaveDirty()
        {
            if (_field == null)
            {
                throw new InvalidOperationException("Attach a field first.");
            }

            CollectChanges();
            Store.EnsureCreated();
            TerrainField field = _field;
            return Store.SaveDirtyTiles(tile => FieldTileSerializer.ExportTile(field, tile, TileBricks));
        }

        /// <summary>Writes every tile of a field and deletes tile files that no longer have bricks.</summary>
        /// <returns>Number of tiles written.</returns>
        public int SaveAll(TerrainField field)
        {
            Store.EnsureCreated();
            HashSet<int2> occupied = FieldTileSerializer.OccupiedTiles(field, TileBricks);
            foreach (int2 tile in Store.ListTiles())
            {
                if (!occupied.Contains(tile))
                {
                    Store.WriteTile(new TileData { Tile = tile, BrickShift = field.BrickShift });
                }
            }

            foreach (int2 tile in occupied)
            {
                Store.WriteTile(FieldTileSerializer.ExportTile(field, tile, TileBricks));
            }

            _channel?.Clear();
            Store.ClearDirty();
            return occupied.Count;
        }

        /// <summary>Stops tracking and frees native memory.</summary>
        public void Dispose()
        {
            Detach();
            if (_drained.IsCreated)
            {
                _drained.Dispose();
            }
        }
    }
}
