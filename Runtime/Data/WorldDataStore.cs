using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using LowPolyWorldbuilder.Core;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Data
{
    /// <summary>
    /// A world's data folder (<c>&lt;WorldName&gt;.worlddata/</c>, DS-01 to DS-03): reads and writes terrain tile files
    /// with checksums, atomic replacement with a <c>.bak</c> backup (NF-Q01), format migration (DS-04) and a dirty-tile
    /// set. Works on <see cref="TileData"/>; converting a terrain field to tiles is <c>Terrain.Fields.FieldTileSerializer</c>.
    /// </summary>
    public sealed class WorldDataStore
    {
        /// <summary>Subfolder of the terrain tiles.</summary>
        public const string TerrainFolderName = "terrain";

        /// <summary>Extension of terrain tile files.</summary>
        public const string TerrainTileExtension = ".lpwt";

        /// <summary>Subfolder of the foliage tiles (T-23).</summary>
        public const string FoliageFolderName = "foliage";

        /// <summary>Extension of foliage tile files.</summary>
        public const string FoliageTileExtension = ".lpwf";

        /// <summary>"LPWF" in little-endian byte order: the magic of foliage tile files.</summary>
        public const uint FoliageMagic = 0x4657504C;

        /// <summary>Current body format version of foliage tile files.</summary>
        public const int FoliageVersion = 1;

        private const string LogCategory = "Data";
        private readonly Crc32 _crc = new Crc32();
        private readonly HashSet<int2> _dirty = new HashSet<int2>();

        /// <summary>Opens (does not create) a data folder.</summary>
        /// <param name="folder">Absolute path of the data folder.</param>
        /// <param name="registry">Format versions and migrators; a default registry if null.</param>
        public WorldDataStore(string folder, FormatRegistry registry = null)
        {
            Folder = folder ?? throw new ArgumentNullException(nameof(folder));
            Registry = registry ?? new FormatRegistry();
        }

        /// <summary>Absolute path of the data folder.</summary>
        public string Folder { get; }

        /// <summary>Folder of the terrain tile files.</summary>
        public string TerrainFolder => Path.Combine(Folder, TerrainFolderName);

        /// <summary>Folder of the foliage tile files.</summary>
        public string FoliageFolder => Path.Combine(Folder, FoliageFolderName);

        /// <summary>Format versions and migrators.</summary>
        public FormatRegistry Registry { get; }

        /// <summary>Tiles changed since they were last saved.</summary>
        public IReadOnlyCollection<int2> DirtyTiles => _dirty;

        /// <summary>Test hook passed to <see cref="AtomicFile.Write"/>: called after the temporary file is written.</summary>
        internal Action<string> AfterTempWritten { get; set; }

        /// <summary>Creates the folder structure if it does not exist.</summary>
        public void EnsureCreated() => Directory.CreateDirectory(TerrainFolder);

        /// <summary>Path of a terrain tile file.</summary>
        public string TilePath(int2 tile) => Path.Combine(TerrainFolder, string.Format(CultureInfo.InvariantCulture, "tile_{0}_{1}{2}", tile.x, tile.y, TerrainTileExtension));

        /// <summary>True if the tile has a file.</summary>
        public bool HasTile(int2 tile) => File.Exists(TilePath(tile));

        /// <summary>Tiles that have a file.</summary>
        public List<int2> ListTiles() => ListTileFiles(TerrainFolder, TerrainTileExtension);

        /// <summary>Path of a foliage tile file.</summary>
        public string FoliageTilePath(int2 tile) => Path.Combine(FoliageFolder, string.Format(CultureInfo.InvariantCulture, "tile_{0}_{1}{2}", tile.x, tile.y, FoliageTileExtension));

        /// <summary>Tiles that have a foliage file.</summary>
        public List<int2> ListFoliageTiles() => ListTileFiles(FoliageFolder, FoliageTileExtension);

        /// <summary>
        /// Reads the body of a foliage tile file (checksum verified, migrated to <see cref="FoliageVersion"/>); null if it
        /// has no file. A damaged file falls back to its <c>.bak</c> as terrain tiles do. Decoding the body is
        /// <c>Foliage.FoliageTileSerializer</c>'s job.
        /// </summary>
        public byte[] ReadFoliageTile(int2 tile)
        {
            string path = FoliageTilePath(tile);
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                return TileFile.Unwrap(File.ReadAllBytes(path), FoliageMagic, _crc, Registry, out _);
            }
            catch (InvalidDataException e)
            {
                string backup = path + AtomicFile.BackupSuffix;
                if (!File.Exists(backup))
                {
                    throw;
                }

                WorldLog.Warning(LogCategory, $"Foliage tile {tile} is damaged ({e.Message}); loading the backup.");
                return TileFile.Unwrap(File.ReadAllBytes(backup), FoliageMagic, _crc, Registry, out _);
            }
        }

        /// <summary>Writes a foliage tile body atomically with header and checksum; null deletes the file.</summary>
        public void WriteFoliageTile(int2 tile, byte[] body)
        {
            string path = FoliageTilePath(tile);
            if (body == null)
            {
                if (File.Exists(path))
                {
                    AtomicFile.Delete(path);
                }

                return;
            }

            Directory.CreateDirectory(FoliageFolder);
            AtomicFile.Write(path, TileFile.Wrap(FoliageMagic, Registry.GetCurrentVersion(FoliageMagic), body, _crc), AfterTempWritten);
        }

        private static List<int2> ListTileFiles(string folder, string extension)
        {
            var tiles = new List<int2>();
            if (!Directory.Exists(folder))
            {
                return tiles;
            }

            foreach (string file in Directory.GetFiles(folder, "tile_*" + extension))
            {
                string[] parts = Path.GetFileNameWithoutExtension(file).Split('_');
                if (parts.Length == 3 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
                    int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int z))
                {
                    tiles.Add(new int2(x, z));
                }
            }

            tiles.Sort((a, b) => a.y != b.y ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));
            return tiles;
        }

        /// <summary>
        /// Reads a tile; null if it has no file. A damaged file (checksum or format error) falls back to its
        /// <c>.bak</c> with a warning; if both are unreadable the exception is rethrown.
        /// </summary>
        public TileData ReadTile(int2 tile)
        {
            string path = TilePath(tile);
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                return TileFile.Read(File.ReadAllBytes(path), _crc, Registry);
            }
            catch (InvalidDataException e)
            {
                string backup = path + AtomicFile.BackupSuffix;
                if (!File.Exists(backup))
                {
                    throw;
                }

                WorldLog.Warning(LogCategory, $"Tile {tile} is damaged ({e.Message}); loading the backup.");
                return TileFile.Read(File.ReadAllBytes(backup), _crc, Registry);
            }
        }

        /// <summary>Writes a tile atomically at the current format version; a tile without bricks deletes the file.</summary>
        public void WriteTile(TileData tile)
        {
            string path = TilePath(tile.Tile);
            if (tile.Bricks.Count == 0)
            {
                if (File.Exists(path))
                {
                    AtomicFile.Delete(path);
                }

                _dirty.Remove(tile.Tile);
                return;
            }

            int version = Registry.GetCurrentVersion(TileFile.Magic);
            AtomicFile.Write(path, TileFile.Write(tile, _crc, version), AfterTempWritten);
            _dirty.Remove(tile.Tile);
        }

        /// <summary>Marks a tile as changed.</summary>
        public void MarkTileDirty(int2 tile) => _dirty.Add(tile);

        /// <summary>Forgets all changes.</summary>
        public void ClearDirty() => _dirty.Clear();

        /// <summary>Writes every dirty tile with content from <paramref name="export"/>.</summary>
        /// <returns>Number of tiles written or deleted.</returns>
        public int SaveDirtyTiles(Func<int2, TileData> export)
        {
            var tiles = new List<int2>(_dirty);
            foreach (int2 tile in tiles)
            {
                WriteTile(export(tile));
            }

            return tiles.Count;
        }
    }
}
