using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Maps
{
    /// <summary>Look of a captured map layer (MM-01).</summary>
    public enum MapStyle
    {
        /// <summary>Height tint (low to high) with hillshade.</summary>
        Shaded = 0,

        /// <summary>The palette's colours with a light hillshade.</summary>
        MaterialColours = 1,

        /// <summary>One neutral colour where terrain exists, for zone-based styling on top.</summary>
        Flat = 2,

        /// <summary>A style supplied in code (<c>MapCaptureSettings.CustomStyle</c>).</summary>
        Custom = 3,
    }

    /// <summary>One captured picture of the world in a style, cut into square tiles.</summary>
    [Serializable]
    public sealed class MapLayer
    {
        /// <summary>Display name (the style's name by default).</summary>
        public string Name = "";

        /// <summary>The style it was captured in.</summary>
        public MapStyle Style;

        /// <summary>The tiles, row by row from the south edge: index = <c>y * TilesX + x</c>. Each has a mip chain.</summary>
        public Texture2D[] Tiles = Array.Empty<Texture2D>();
    }

    /// <summary>
    /// The result of a map capture (MM-02, T-36): the captured layers and the transform between world and map. The map covers
    /// the world rectangle from <see cref="WorldMin"/> by <see cref="WorldSize"/> metres (x and z) at
    /// <see cref="PixelsPerMetre"/>; x grows east and the map's v axis grows north (+z), so a tile's bottom row is its southern edge.
    /// Tiles are all <see cref="TilePixels"/> square; the last row and column may hold transparent padding.
    /// </summary>
    [CreateAssetMenu(fileName = "Map", menuName = "Low Poly Worldbuilder/Map")]
    public sealed class MapAsset : ScriptableObject
    {
        [SerializeField] private string _worldGuid = "";
        [SerializeField] private Vector2 _worldMin;
        [SerializeField] private Vector2 _worldSize = new Vector2(1000f, 1000f);
        [SerializeField] private float _pixelsPerMetre = 1f;
        [SerializeField] private int _tilePixels = 1024;
        [SerializeField] private int _tilesX = 1;
        [SerializeField] private int _tilesY = 1;
        [SerializeField] private float _minHeight;
        [SerializeField] private float _maxHeight = 100f;
        [SerializeField] private List<MapLayer> _layers = new List<MapLayer>();
        [SerializeField] private bool _showZoneOverlay = true;
        [SerializeField, Tooltip("Marker types this map offers (T-37).")] private List<ScriptableObject> _markerTypes = new List<ScriptableObject>();

        /// <summary>GUID of the world the map was captured from.</summary>
        public string WorldGuid { get => _worldGuid; set => _worldGuid = value ?? ""; }

        /// <summary>South-west corner of the mapped rectangle in world (x, z) metres.</summary>
        public Vector2 WorldMin => _worldMin;

        /// <summary>Size of the mapped rectangle in metres.</summary>
        public Vector2 WorldSize => _worldSize;

        /// <summary>Capture resolution.</summary>
        public float PixelsPerMetre => _pixelsPerMetre;

        /// <summary>Edge of a tile texture in pixels.</summary>
        public int TilePixels => _tilePixels;

        /// <summary>Tile columns.</summary>
        public int TilesX => _tilesX;

        /// <summary>Tile rows.</summary>
        public int TilesY => _tilesY;

        /// <summary>Width of the mapped area in pixels (without padding).</summary>
        public int PixelWidth => Mathf.CeilToInt(_worldSize.x * _pixelsPerMetre - 1e-4f);

        /// <summary>Height of the mapped area in pixels (without padding).</summary>
        public int PixelHeight => Mathf.CeilToInt(_worldSize.y * _pixelsPerMetre - 1e-4f);

        /// <summary>Lowest terrain height captured, in metres.</summary>
        public float MinHeight => _minHeight;

        /// <summary>Highest terrain height captured, in metres.</summary>
        public float MaxHeight => _maxHeight;

        /// <summary>The captured layers.</summary>
        public IReadOnlyList<MapLayer> Layers => _layers;

        /// <summary>Whether zone outlines and labels are drawn over the map by default (MM-05).</summary>
        public bool ShowZoneOverlay { get => _showZoneOverlay; set => _showZoneOverlay = value; }

        /// <summary>Marker types the map offers (<c>MapMarkerType</c> assets, T-37).</summary>
        public List<ScriptableObject> MarkerTypes => _markerTypes;

        /// <summary>Sets the geometry of the map (the capture does this).</summary>
        public void SetGeometry(Vector2 worldMin, Vector2 worldSize, float pixelsPerMetre, int tilePixels, float minHeight, float maxHeight)
        {
            _worldMin = worldMin;
            _worldSize = worldSize;
            _pixelsPerMetre = Mathf.Max(0.01f, pixelsPerMetre);
            _tilePixels = Mathf.Max(16, tilePixels);
            _tilesX = Mathf.Max(1, Mathf.CeilToInt(PixelWidth / (float)_tilePixels));
            _tilesY = Mathf.Max(1, Mathf.CeilToInt(PixelHeight / (float)_tilePixels));
            _minHeight = minHeight;
            _maxHeight = maxHeight;
        }

        /// <summary>Replaces the layers.</summary>
        public void SetLayers(IEnumerable<MapLayer> layers)
        {
            _layers.Clear();
            _layers.AddRange(layers);
        }

        /// <summary>The layer in a style, or null.</summary>
        public MapLayer GetLayer(MapStyle style)
        {
            foreach (MapLayer l in _layers)
            {
                if (l.Style == style)
                {
                    return l;
                }
            }

            return null;
        }

        /// <summary>The tile texture of a layer, or null outside the grid.</summary>
        public Texture2D GetTile(MapLayer layer, int x, int y)
        {
            if (layer == null || x < 0 || y < 0 || x >= _tilesX || y >= _tilesY || y * _tilesX + x >= layer.Tiles.Length)
            {
                return null;
            }

            return layer.Tiles[y * _tilesX + x];
        }

        /// <summary>
        /// World position to normalised map coordinates: (0, 0) is the south-west corner of the mapped rectangle and (1, 1) the
        /// north-east one (MM-02). Outside the rectangle the values leave 0 to 1.
        /// </summary>
        public float2 WorldToMap(float3 world) => WorldToMap(world.xz);

        /// <summary>World (x, z) to normalised map coordinates.</summary>
        public float2 WorldToMap(float2 worldXZ) => (worldXZ - (float2)_worldMin) / (float2)_worldSize;

        /// <summary>Normalised map coordinates to world (x, z).</summary>
        public float2 MapToWorld(float2 map) => (float2)_worldMin + map * (float2)_worldSize;

        /// <summary>World position to a (fractional) pixel of the whole map; pixel centres lie at half integers.</summary>
        public float2 WorldToPixel(float3 world) => (world.xz - (float2)_worldMin) * _pixelsPerMetre;

        /// <summary>Pixel of the whole map (centres at half integers) to world (x, z).</summary>
        public float2 PixelToWorld(float2 pixel) => (float2)_worldMin + pixel / _pixelsPerMetre;
    }
}
