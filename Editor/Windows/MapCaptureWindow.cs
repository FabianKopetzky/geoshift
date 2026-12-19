using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Maps;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Maps;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>
    /// Window > Geoshift > Map Capture (MM-01, T-36): choose the region, resolution, styles and contour lines,
    /// and render the loaded world into tiled textures and a <see cref="MapAsset"/>.
    /// </summary>
    public sealed class MapCaptureWindow : EditorWindow
    {
        private bool _wholeWorld = true;
        private Rect _region = new Rect(-500f, -500f, 1000f, 1000f);
        private float _pixelsPerMetre = 1f;
        private int _tilePixels = 1024;
        private bool _shaded = true, _materials, _flat, _custom;
        private Material _customMaterial;
        private float _contour;
        private float _azimuth = 315f, _elevation = 45f;
        private string _folder = "Assets/_WorldData/Maps";
        private string _name = "Map";
        private string _status = "";
        private Vector2 _scroll;

        /// <summary>Opens the window.</summary>
        [MenuItem("Window/Geoshift/Map Capture")]
        public static void Open() => GetWindow<MapCaptureWindow>("Map Capture");

        internal void OnGUI()
        {
            AuthoringContext context = WorldTool.FindContext();
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            if (context == null)
            {
                EditorGUILayout.HelpBox("Open a scene with a loaded world (a World Authoring object) to capture its map.", MessageType.Info);
                EditorGUILayout.EndScrollView();
                return;
            }

            EditorGUILayout.LabelField("Region", EditorStyles.boldLabel);
            _wholeWorld = EditorGUILayout.Toggle("Whole world", _wholeWorld);
            Rect region = _region;
            if (_wholeWorld)
            {
                region = MapCapture.WholeWorld(context.Field, context.Extent);
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.RectField("Rectangle (x, z)", region);
                }
            }
            else
            {
                _region = EditorGUILayout.RectField("Rectangle (x, z)", _region);
                region = _region;
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Output", EditorStyles.boldLabel);
            _pixelsPerMetre = Mathf.Max(0.05f, EditorGUILayout.FloatField("Pixels per metre", _pixelsPerMetre));
            _tilePixels = EditorGUILayout.IntPopup("Tile size", _tilePixels, new[] { "512", "1024", "2048", "4096" }, new[] { 512, 1024, 2048, 4096 });
            int pxW = Mathf.CeilToInt(region.width * _pixelsPerMetre), pxH = Mathf.CeilToInt(region.height * _pixelsPerMetre);
            int tiles = Mathf.Max(1, Mathf.CeilToInt(pxW / (float)_tilePixels)) * Mathf.Max(1, Mathf.CeilToInt(pxH / (float)_tilePixels));
            EditorGUILayout.HelpBox($"{pxW} × {pxH} px in {tiles} tile(s) of {_tilePixels} px per style.", MessageType.None);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Styles (one layer each)", EditorStyles.boldLabel);
            _shaded = EditorGUILayout.ToggleLeft("Shaded (height tint and hillshade)", _shaded);
            _materials = EditorGUILayout.ToggleLeft("Material colours (palette)", _materials);
            _flat = EditorGUILayout.ToggleLeft("Flat (for zone-based styling)", _flat);
            _custom = EditorGUILayout.ToggleLeft("Custom material", _custom);
            if (_custom)
            {
                _customMaterial = (Material)EditorGUILayout.ObjectField(new GUIContent("Material", "Receives _LPW_Color, _LPW_Data and _LPW_HeightRange."), _customMaterial, typeof(Material), false);
            }

            _contour = Mathf.Max(0f, EditorGUILayout.FloatField(new GUIContent("Contour interval (m)", "0 draws no contour lines."), _contour));
            _azimuth = EditorGUILayout.Slider("Light direction", _azimuth, 0f, 360f);
            _elevation = EditorGUILayout.Slider("Light height", _elevation, 5f, 90f);

            EditorGUILayout.Space();
            _folder = EditorGUILayout.TextField("Folder", _folder);
            _name = EditorGUILayout.TextField("Name", _name);

            var styles = new List<MapStyle>();
            if (_shaded) { styles.Add(MapStyle.Shaded); }
            if (_materials) { styles.Add(MapStyle.MaterialColours); }
            if (_flat) { styles.Add(MapStyle.Flat); }
            if (_custom && _customMaterial != null) { styles.Add(MapStyle.Custom); }

            using (new EditorGUI.DisabledScope(styles.Count == 0 || string.IsNullOrWhiteSpace(_name) || !_folder.StartsWith("Assets")))
            {
                if (GUILayout.Button("Capture", GUILayout.Height(28f)))
                {
                    Capture(context, region, styles);
                }
            }

            if (!string.IsNullOrEmpty(_status))
            {
                EditorGUILayout.HelpBox(_status, MessageType.Info);
            }

            EditorGUILayout.EndScrollView();
        }

        private void Capture(AuthoringContext context, Rect region, List<MapStyle> styles)
        {
            var settings = new MapCaptureSettings
            {
                WorldMin = region.min, WorldSize = region.size, PixelsPerMetre = _pixelsPerMetre, TilePixels = _tilePixels, Styles = styles,
                ContourInterval = _contour, CustomMaterial = _customMaterial, LightAzimuth = _azimuth, LightElevation = _elevation,
            };
            try
            {
                string[] parts = _folder.Split('/');
                string path = parts[0];
                for (int i = 1; i < parts.Length; i++)
                {
                    if (!AssetDatabase.IsValidFolder(path + "/" + parts[i]))
                    {
                        AssetDatabase.CreateFolder(path, parts[i]);
                    }

                    path += "/" + parts[i];
                }

                EditorUtility.DisplayProgressBar("Map Capture", "Rendering and importing...", 0.5f);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                context.EnsureFieldLoaded(); // the capture renders the whole region (lazy loading, T-43)
                MapAsset map = MapCapture.CaptureToAssets(context.Field, context.Extent, context.Asset.Palette, settings, _folder, _name, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(context.Asset)));
                _status = $"Captured {map.Layers.Count} layer(s), {map.TilesX} × {map.TilesY} tiles, in {sw.Elapsed.TotalSeconds:0.0} s.";
                Selection.activeObject = map;
                EditorGUIUtility.PingObject(map);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }
    }
}
