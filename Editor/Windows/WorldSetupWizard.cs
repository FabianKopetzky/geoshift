using System;
using System.Linq;
using LowPolyWorldbuilder.Editor.Core;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>Setup wizard (WA-01, WA-04): name, resolution, sizes and starting state; creates asset, data and scene.</summary>
    public sealed class WorldSetupWizard : EditorWindow
    {
        private const int CustomPresetIndex = -1;

        [SerializeField] private string _name = "NewWorld";
        [SerializeField] private string _folder = "Assets/_WorldData";
        [SerializeField] private int _preset = ResolutionPreset.DefaultIndex;
        [SerializeField] private float _customVoxelSize = 1f;
        [SerializeField] private int _chunkSize = 64;
        [SerializeField] private int _tileSize = 128;
        [SerializeField] private Vector2Int _tileCount = new Vector2Int(4, 4);
        [SerializeField] private WorldStartState _startState = WorldStartState.Flat;
        [SerializeField] private float _baseHeight;

        /// <summary>Opens the wizard.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/New World...", priority = 0)]
        public static void Open()
        {
            var window = GetWindow<WorldSetupWizard>(true, "New Low Poly World");
            window.minSize = new Vector2(380, 330);
        }

        private void OnGUI()
        {
            ResolutionPreset[] presets = ResolutionPreset.All();
            _name = EditorGUILayout.TextField("Name", _name);
            _folder = EditorGUILayout.TextField("Folder", _folder);

            string[] presetNames = presets.Select(p => p.Name).Append("Custom").ToArray();
            int shown = _preset == CustomPresetIndex ? presets.Length : _preset;
            shown = EditorGUILayout.Popup("Resolution", shown, presetNames);
            _preset = shown == presets.Length ? CustomPresetIndex : shown;
            if (_preset == CustomPresetIndex)
            {
                _customVoxelSize = Mathf.Clamp(EditorGUILayout.FloatField("Voxel size (m)", _customVoxelSize), 0.25f, 8f);
            }

            _chunkSize = EditorGUILayout.IntPopup("Chunk size", _chunkSize, new[] { "32 m", "64 m", "128 m" }, new[] { 32, 64, 128 });
            _tileSize = EditorGUILayout.IntPopup("Tile size", _tileSize, new[] { "64 m", "128 m", "256 m" }, new[] { 64, 128, 256 });
            _tileCount = Vector2Int.Max(Vector2Int.one, EditorGUILayout.Vector2IntField("Tiles (X, Z)", _tileCount));
            _startState = (WorldStartState)EditorGUILayout.EnumPopup("Start with", _startState);
            if (_startState == WorldStartState.Flat)
            {
                _baseHeight = EditorGUILayout.FloatField("Ground height (m)", _baseHeight);
            }

            float voxel = _preset == CustomPresetIndex ? _customVoxelSize : presets[_preset].VoxelSize;
            EditorGUILayout.HelpBox(
                $"World size about {_tileCount.x * _tileSize} × {_tileCount.y * _tileSize} m. Tiles can be added later in any direction; " +
                "they start flat and blend into their neighbours.", MessageType.Info);

            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Create World", GUILayout.Height(28)))
            {
                try
                {
                    WorldAsset asset = WorldCreator.Create(new WorldCreationSettings
                    {
                        Name = _name,
                        Folder = _folder,
                        VoxelSize = voxel,
                        ChunkSize = _chunkSize,
                        TileSize = _tileSize,
                        TileCount = new int2(_tileCount.x, _tileCount.y),
                        StartState = _startState,
                        BaseHeight = _baseHeight,
                    });
                    EditorGUIUtility.PingObject(asset);
                    Close();
                }
                catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
                {
                    EditorUtility.DisplayDialog("New Low Poly World", e.Message, "OK");
                }
            }
        }
    }
}
