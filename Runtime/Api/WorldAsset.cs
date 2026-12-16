using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Zones;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming.Assets;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// A world (WA-01, DS-01): settings and the tile extent. Bulk data lives in the sibling data folder
    /// <c>&lt;WorldName&gt;.worlddata/</c>, never in the asset or the scene.
    /// </summary>
    /// <remarks>
    /// The extent is a set of square terrain tiles (DECISIONS.md P-6) that also serve as storage tiles (DS-03). A tile is a
    /// whole number of bricks: about <see cref="TileSize"/> metres (exactly, when the brick size divides it).
    /// </remarks>
    [CreateAssetMenu(menuName = "Geoshift/World", fileName = "NewWorld", order = 0)]
    public sealed class WorldAsset : ScriptableObject
    {
        /// <summary>Data folder suffix.</summary>
        public const string DataFolderSuffix = ".worlddata";

        /// <summary>Supported tile sizes in metres.</summary>
        public static int[] SupportedTileSizes() => new[] { 64, 128, 256 };

        [SerializeField] private string _guid = "";
        [SerializeField] private float _voxelSize = 1f;
        [SerializeField] private int _chunkSize = 64;
        [SerializeField, Range(1, 6)] private int _lodLevels = 4;
        [SerializeField] private int _farTileChunks = 8;
        [SerializeField] private ShadingStyle _shadingStyle = ShadingStyle.Faceted;
        [SerializeField, Range(1f, 60f)] private float _hybridAngle = 12f;
        [SerializeField, Range(0f, 1f)] private float _jitter = 0.5f;
        [SerializeField, Range(2f, 16f), Tooltip("Rocky style: mean size of the large rock facets in metres.")]
        private float _rockFacetSize = 8f;
        [SerializeField, Range(0f, 1f), Tooltip("Rocky style: how strongly facets tilt against each other; at 0 they follow the surface.")]
        private float _rockRelief = 0.5f;
        [SerializeField, Range(0f, 1f), Tooltip("Rocky style: how much of the surface is chipped into smaller facets.")]
        private float _rockDetail = 0.3f;
        [SerializeField, Range(0f, 1f), Tooltip("Rocky style: width of the bevels between facets.")]
        private float _rockBevel = 0.35f;
        [SerializeField] private string _dataFolderName = "";
        [SerializeField] private int _tileSize = 128;
        [SerializeField] private float _baseHeight;
        [SerializeField] private int _groundBrickY = FieldConstants.NoGround;
        [SerializeField] private List<Vector2Int> _tiles = new List<Vector2Int>();
        [SerializeField] private MaterialPalette _palette;
        [SerializeField] private MaterialBlendMode _materialBlendMode = MaterialBlendMode.Blended;
        [SerializeField, Range(0, MaterialPalette.MaxEntries - 1)] private int _baseMaterial = 1;
        [SerializeField, Tooltip("Runtime settings for this world; empty uses the project's (Project Settings > Geoshift).")]
        private WorldSettings _settings;
        [SerializeField, Tooltip("Foliage types used by this world. The index is the type ID stored with every instance: entries are only appended, never reordered.")]
        private List<FoliageType> _foliageTypes = new List<FoliageType>();
        [SerializeField, Tooltip("Placed objects as last baked (written by the bake into the data folder).")]
        private WorldObjectRegistry _objectRegistry;
        [SerializeField, Tooltip("Prefabs of GameObject-mode objects and elements as last baked (written by the bake into the data folder).")]
        private WorldPrefabRegistry _prefabRegistry;
        [SerializeField, Tooltip("Properties zones of this world can carry (ZN-02). Empty: zones have no properties.")]
        private ZoneSchema _zoneSchema;

        [SerializeField, Tooltip("The captured map of this world (T-36), shown by the map UI and used by world.Map.")]
        private MapAsset _map;

        /// <summary>The captured map (T-36); null means <c>world.Map</c> has markers but no map coordinates.</summary>
        public MapAsset Map { get => _map; set => _map = value; }

        /// <summary>The zone schema (T-34, ZN-02); null means zones carry no properties.</summary>
        public ZoneSchema ZoneSchema { get => _zoneSchema; set => _zoneSchema = value; }

        /// <summary>Stable identifier of the world.</summary>
        public string Guid => _guid;

        /// <summary>Voxel edge length in metres (the resolution; changing it is a Resample, TC-03).</summary>
        public float VoxelSize { get => _voxelSize; set => _voxelSize = value; }

        /// <summary>
        /// Runtime chunk edge length in metres (CH-02, 16 to 512 m, default 64). Rounded to whole bricks by
        /// <see cref="CreateChunkGrid"/>. Changing it only invalidates the bake cache (WA-07).
        /// </summary>
        public int ChunkSize { get => _chunkSize; set => _chunkSize = Mathf.Clamp(value, (int)ChunkGrid.MinChunkSize, (int)ChunkGrid.MaxChunkSize); }

        /// <summary>
        /// Terrain LOD levels baked per chunk (TC-10): LOD0 at the authored resolution, each next level at double the cell
        /// size. Default 4, up to 6 (fewer if the chunk is too small for the coarsest cells).
        /// </summary>
        public int LodLevels { get => _lodLevels; set => _lodLevels = Mathf.Clamp(value, 1, 6); }

        /// <summary>
        /// Far tile edge in chunks for the distant terrain proxy (TC-13, T-20): one merged ultra-coarse mesh per far tile.
        /// Default 8 (8 × 8 chunks); 0 bakes no proxy. Rounded to a power of two up to 32.
        /// </summary>
        public int FarTileChunks { get => _farTileChunks; set => _farTileChunks = value <= 0 ? 0 : Mathf.Clamp(Mathf.NextPowerOfTwo(value), 1, 32); }

        /// <summary>The runtime chunk grid for the current voxel and chunk size.</summary>
        public ChunkGrid CreateChunkGrid() => new ChunkGrid(_voxelSize, FieldConstants.BrickShift, _chunkSize);

        /// <summary>Seed of the mesh jitter, derived from <see cref="Guid"/>: the editor view and the bake use the same one.</summary>
        public uint MeshSeed
        {
            get
            {
                uint seed = 0u;
                foreach (char c in _guid ?? "")
                {
                    seed = Hash.Combine(seed, c);
                }

                return seed;
            }
        }

        /// <summary>Default shading style (TC-04).</summary>
        public ShadingStyle ShadingStyle { get => _shadingStyle; set => _shadingStyle = value; }

        /// <summary>Hybrid shading threshold in degrees.</summary>
        public float HybridAngle { get => _hybridAngle; set => _hybridAngle = value; }

        /// <summary>Material palette of the terrain (MP-01); null uses the built-in default palette.</summary>
        public MaterialPalette Palette { get => _palette; set => _palette = value; }

        /// <summary>World-level material blend mode (MP-03): Blended or Hard-Edged. Switching is instant.</summary>
        public MaterialBlendMode MaterialBlendMode { get => _materialBlendMode; set => _materialBlendMode = value; }

        /// <summary>Base material: what new flat tiles start with and what the Erase paint tool paints back (MP-10).</summary>
        public int BaseMaterial { get => _baseMaterial; set => _baseMaterial = Mathf.Clamp(value, 0, MaterialPalette.MaxEntries - 1); }

        /// <summary>
        /// Runtime settings and quality presets of this world (RT-40); null uses the project-wide settings
        /// (<see cref="WorldSettings.LoadProjectSettings"/>).
        /// </summary>
        public WorldSettings SettingsOverride { get => _settings; set => _settings = value; }

        /// <summary>
        /// Foliage types of the world (T-23). The index is the type ID instances store; the list only grows, so a
        /// removed type leaves a null slot and IDs never change meaning.
        /// </summary>
        public IReadOnlyList<FoliageType> FoliageTypes => _foliageTypes;

        /// <summary>
        /// The placed objects as last baked (T-29): prototypes, records and merged materials. The bake writes it into the
        /// data folder and sets it here, so builds include every mesh and material the baked chunks use.
        /// </summary>
        public WorldObjectRegistry ObjectRegistry { get => _objectRegistry; set => _objectRegistry = value; }

        /// <summary>
        /// Prefabs of GameObject-mode objects and elements, their tags and the placements loaded by distance or always, as
        /// last baked (T-30, D-4). Read at runtime through the default <see cref="RegistryAssetProvider"/>.
        /// </summary>
        public WorldPrefabRegistry PrefabRegistry { get => _prefabRegistry; set => _prefabRegistry = value; }

        /// <summary>The type ID of a foliage type, registering it at the end of <see cref="FoliageTypes"/> if needed.</summary>
        public int RegisterFoliageType(FoliageType type)
        {
            if (type == null)
            {
                throw new ArgumentNullException(nameof(type));
            }

            int index = _foliageTypes.IndexOf(type);
            if (index >= 0)
            {
                return index;
            }

            if (_foliageTypes.Count >= FoliageInstance.MaxTypes)
            {
                throw new InvalidOperationException($"A world holds at most {FoliageInstance.MaxTypes} foliage types.");
            }

            _foliageTypes.Add(type);
#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetDirty(this);
#endif
            return _foliageTypes.Count - 1;
        }

        /// <summary>Mesh vertex jitter, 0 to 1 (TC-05).</summary>
        public float Jitter { get => _jitter; set => _jitter = value; }

        /// <summary>Rocky style: mean size of the large rock facets in metres (2 to 16).</summary>
        public float RockFacetSize { get => _rockFacetSize; set => _rockFacetSize = Mathf.Clamp(value, 2f, 16f); }

        /// <summary>Rocky style: how strongly facets tilt against each other, 0 to 1; at 0 they follow the surface.</summary>
        public float RockRelief { get => _rockRelief; set => _rockRelief = Mathf.Clamp01(value); }

        /// <summary>Rocky style: how much of the surface is chipped into smaller facets, 0 to 1.</summary>
        public float RockDetail { get => _rockDetail; set => _rockDetail = Mathf.Clamp01(value); }

        /// <summary>Rocky style: width of the bevels between facets, 0 to 1.</summary>
        public float RockBevel { get => _rockBevel; set => _rockBevel = Mathf.Clamp01(value); }

        /// <summary>
        /// The mesher's rock facets for this world: enabled only in the <see cref="ShadingStyle.Rocky"/> style. The
        /// editor view and the bake both use it, so what the editor shows is what ships.
        /// </summary>
        public RockFacets RockFacets
        {
            get
            {
                if (_shadingStyle != ShadingStyle.Rocky)
                {
                    return default;
                }

                return new RockFacets
                {
                    CellVoxels = _rockFacetSize / Mathf.Max(0.01f, _voxelSize),
                    Relief = _rockRelief,
                    Detail = _rockDetail,
                    Bevel = _rockBevel,
                    Seed = Hash.Combine(MeshSeed, 0x524F434Bu),
                };
            }
        }

        /// <summary>
        /// Mesher settings of the editor view and the bake (jitter, seed, rock facets) at LOD 0. The Rocky style uses no
        /// jitter: its facets already break the grid, and jitter would only push vertices across facet borders.
        /// </summary>
        public MeshSettings CreateMeshSettings() =>
            new MeshSettings { Jitter = EffectiveJitter, Seed = MeshSeed, Rock = RockFacets };

        /// <summary>The jitter the mesher uses: <see cref="Jitter"/>, or 0 in the Rocky style.</summary>
        public float EffectiveJitter => _shadingStyle == ShadingStyle.Rocky ? 0f : _jitter;

        /// <summary>
        /// Name of the data folder next to the asset: <c>&lt;AssetName&gt;.worlddata</c> until it is pinned by the first
        /// <see cref="GetDataFolderPath"/> in the editor (renaming the asset afterwards keeps the folder).
        /// </summary>
        public string DataFolderName => string.IsNullOrEmpty(_dataFolderName) ? name + DataFolderSuffix : _dataFolderName;

        /// <summary>Nominal tile edge length in metres (64, 128 or 256).</summary>
        public int TileSize
        {
            get => _tileSize;
            set
            {
                if (Array.IndexOf(SupportedTileSizes(), value) < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value), "Tile size must be 64, 128 or 256 m.");
                }

                _tileSize = value;
            }
        }

        /// <summary>Height of new flat tiles in metres.</summary>
        public float BaseHeight { get => _baseHeight; set => _baseHeight = value; }

        /// <summary>Ground level of the field (absent bricks below it are solid, DECISIONS.md T02-4).</summary>
        public int GroundBrickY { get => _groundBrickY; set => _groundBrickY = value; }

        /// <summary>Brick edge length in metres.</summary>
        public float BrickWorldSize => FieldConstants.BrickSize * _voxelSize;

        /// <summary>Tile edge length in bricks: the nominal size rounded to whole bricks.</summary>
        public int TileSizeBricks => math.max(1, (int)math.round(_tileSize / BrickWorldSize));

        /// <summary>Actual tile edge length in metres.</summary>
        public float TileWorldSize => TileSizeBricks * BrickWorldSize;

        /// <summary>Tiles of the extent.</summary>
        public IReadOnlyList<Vector2Int> Tiles => _tiles;

        /// <summary>True if the tile is part of the extent.</summary>
        public bool ContainsTile(int2 tile) => _tiles.Contains(new Vector2Int(tile.x, tile.y));

        /// <summary>Adds a tile to the extent. Returns false if it was already there.</summary>
        public bool AddTile(int2 tile)
        {
            if (ContainsTile(tile))
            {
                return false;
            }

            _tiles.Add(new Vector2Int(tile.x, tile.y));
            return true;
        }

        /// <summary>Removes a tile from the extent. Returns false if it was not there.</summary>
        public bool RemoveTile(int2 tile) => _tiles.Remove(new Vector2Int(tile.x, tile.y));

        /// <summary>Replaces the extent with a rectangle of tiles from <paramref name="min"/> to <paramref name="max"/> (inclusive).</summary>
        public void SetTileRect(int2 min, int2 max)
        {
            _tiles.Clear();
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    _tiles.Add(new Vector2Int(x, z));
                }
            }
        }

        /// <summary>World-space XZ rectangle of a tile (min, max) in metres.</summary>
        public float4 TileRect(int2 tile)
        {
            float size = TileWorldSize;
            return new float4((float2)tile * size, (float2)(tile + 1) * size);
        }

        /// <summary>Tile containing a world position.</summary>
        public int2 WorldToTile(float3 position) => (int2)math.floor(position.xz / TileWorldSize);

        private void OnEnable()
        {
            if (string.IsNullOrEmpty(_guid))
            {
                _guid = System.Guid.NewGuid().ToString("N");
            }
        }

#if UNITY_EDITOR
        /// <summary>Absolute path of the data folder next to the asset (editor only); null if the asset is not saved.</summary>
        public string GetDataFolderPath()
        {
            string assetPath = UnityEditor.AssetDatabase.GetAssetPath(this);
            if (string.IsNullOrEmpty(assetPath))
            {
                return null;
            }

            if (string.IsNullOrEmpty(_dataFolderName))
            {
                _dataFolderName = name + DataFolderSuffix;
                UnityEditor.EditorUtility.SetDirty(this);
            }

            string folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(assetPath));
            return System.IO.Path.Combine(folder ?? "", _dataFolderName);
        }
#endif
    }
}
