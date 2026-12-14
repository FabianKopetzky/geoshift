using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Baking;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>
    /// Bake window, first version (T-16): chunk size, Bake, Clean, progress with cancel, and the last bake's statistics.
    /// Menu: Tools > Low Poly Worldbuilder > Bake.
    /// </summary>
    public sealed class BakeWindow : EditorWindow
    {
        private const string Tab = "Terrain";

        [SerializeField] private WorldAsset _world;
        private string _report;
        private WorldAsset _reportFor;

        /// <summary>Opens the window.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Bake", priority = 20)]
        public static void Open()
        {
            var window = GetWindow<BakeWindow>("LPW Bake");
            window.minSize = new Vector2(360, 260);
        }

        private void OnEnable()
        {
            BakeService.instance.Finished += OnFinished;
        }

        private void OnDisable()
        {
            BakeService.instance.Finished -= OnFinished;
        }

        private void OnFinished(BakeStatistics stats)
        {
            _reportFor = null;
            Repaint();
        }

        private void Update()
        {
            if (BakeService.instance.IsRunning)
            {
                Repaint();
            }
        }

        internal void OnGUI()
        {
            if (_world == null)
            {
                _world = FindSceneWorld();
            }

            GUILayout.Toolbar(0, new[] { Tab });
            _world = (WorldAsset)EditorGUILayout.ObjectField("World", _world, typeof(WorldAsset), false);
            if (_world == null)
            {
                EditorGUILayout.HelpBox("Pick a world asset, or open a world scene.", MessageType.Info);
                return;
            }

            BakeService service = BakeService.instance;
            using (new EditorGUI.DisabledScope(service.IsRunning))
            {
                ChunkSizeField();
                EditorGUI.BeginChangeCheck();
                int levels = EditorGUILayout.IntSlider(new GUIContent("LOD levels", "Terrain levels of detail baked per chunk (each next level at double the cell size)."),
                    _world.LodLevels, 1, 6);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_world, "Change LOD Levels");
                    _world.LodLevels = levels;
                    EditorUtility.SetDirty(_world);
                }

                EditorGUI.BeginChangeCheck();
                int far = EditorGUILayout.IntPopup(new GUIContent("Distant terrain", "Merged ultra-coarse proxy per far tile, shown beyond the loaded area."),
                    _world.FarTileChunks, new[] { new GUIContent("Off"), new GUIContent("4 × 4 chunks"), new GUIContent("8 × 8 chunks"), new GUIContent("16 × 16 chunks") },
                    new[] { 0, 4, 8, 16 });
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_world, "Change Distant Terrain");
                    _world.FarTileChunks = far;
                    EditorUtility.SetDirty(_world);
                }
            }

            ChunkGrid grid = _world.CreateChunkGrid();
            EditorGUILayout.LabelField("Chunk", $"{grid.ChunkWorldSize:0.##} m ({grid.ChunkBricks} bricks), sections {grid.ChunkWorldSize:0.##} m cubes");
            EditorGUILayout.Space();

            if (service.IsRunning)
            {
                Rect r = EditorGUILayout.GetControlRect(false, 20f);
                EditorGUI.ProgressBar(r, service.Progress, $"{service.Phase} {service.Progress * 100f:0}%");
                if (GUILayout.Button("Cancel"))
                {
                    service.Cancel();
                }
            }
            else
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Bake", GUILayout.Height(28)))
                    {
                        service.StartBake(_world);
                    }

                    if (GUILayout.Button("Clean", GUILayout.Height(28), GUILayout.Width(80)) &&
                        EditorUtility.DisplayDialog("Clean bake", "Delete the bake cache and archive of '" + _world.name + "'? The next bake rebuilds everything.", "Clean", "Cancel"))
                    {
                        BakeService.Clean(_world);
                        _reportFor = null;
                    }
                }
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Last bake", EditorStyles.boldLabel);
            if (_reportFor != _world)
            {
                _reportFor = _world;
                _report = BakeService.ReadLastReport(_world);
            }

            EditorGUILayout.HelpBox(string.IsNullOrEmpty(_report) ? "Not baked yet." : _report, MessageType.None);
            DrawReport(_world);
            string archive = ArchivePaths.EditorArchive(_world.Guid);
            if (File.Exists(archive))
            {
                EditorGUILayout.LabelField("Archive", $"{new FileInfo(archive).Length / 1048576.0:N1} MB");
                if (GUILayout.Button("Show archive in Explorer"))
                {
                    EditorUtility.RevealInFinder(archive);
                }
            }
        }

        /// <summary>
        /// Draws the bake report (T-41) of a world: totals, warnings, the ten most expensive chunks with a focus button, and
        /// the chunk cost heatmap switch and metric. Also used by the World window's Bake tab.
        /// </summary>
        public static void DrawReport(WorldAsset world)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Bake report", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                bool on = GUILayout.Toggle(ChunkCostHeatmap.Enabled, new GUIContent(" Cost heatmap", EditorGUIUtility.IconContent("d_SceneViewFx").image,
                    "Colours every chunk in the Scene view by the chosen metric."), "Button", GUILayout.Height(22), GUILayout.Width(130));
                if (on != ChunkCostHeatmap.Enabled)
                {
                    ChunkCostHeatmap.Enabled = on;
                }

                ChunkCostHeatmap.Metric = (ChunkMetric)EditorGUILayout.EnumPopup(ChunkCostHeatmap.Metric, GUILayout.Height(20));
                ChunkCostHeatmap.Opacity = GUILayout.HorizontalSlider(ChunkCostHeatmap.Opacity, 0.05f, 1f, GUILayout.Width(70));
            }

            BakeReport report = world != null ? ChunkCostHeatmap.CurrentReportFor(world) : null;
            if (report == null)
            {
                EditorGUILayout.HelpBox("No report yet: bake the world to see chunk costs.", MessageType.None);
                return;
            }

            EditorGUILayout.LabelField("Chunks", $"{report.ChunkCount:N0} with data, {report.ChunkSize:0.##} m, {report.BlobCount:N0} blobs");
            EditorGUILayout.LabelField("Triangles", $"{report.Triangles:N0} (full detail)");
            EditorGUILayout.LabelField("Instances", $"{report.FoliageInstances:N0} foliage, {report.ObjectInstances:N0} objects");
            EditorGUILayout.LabelField("Draw calls (est.)", $"{report.DrawCalls:N0}");
            EditorGUILayout.LabelField("Memory (est.)", $"{report.MemoryBytes / 1048576.0:N1} MB baked data, archive {report.ArchiveBytes / 1048576.0:N1} MB");
            foreach (string warning in report.Warnings.GetRange(0, Mathf.Min(8, report.Warnings.Count)))
            {
                EditorGUILayout.HelpBox(warning, MessageType.Warning);
            }

            if (report.Warnings.Count > 8)
            {
                EditorGUILayout.LabelField($"… and {report.Warnings.Count - 8} more warnings (see BakeReport.json).", EditorStyles.miniLabel);
            }

            EditorGUILayout.LabelField("Most expensive chunks", EditorStyles.miniBoldLabel);
            for (int i = 0; i < report.TopChunks.Count; i++)
            {
                ChunkCost c = report.TopChunks[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField($"#{i + 1}  ({c.X}, {c.Z})", GUILayout.Width(110));
                    EditorGUILayout.LabelField($"{c.Triangles:N0} tris · {c.Instances:N0} inst · {c.DrawCalls:N0} dc · {c.MemoryBytes / 1048576.0:N1} MB", EditorStyles.miniLabel);
                    if (GUILayout.Button("Focus", EditorStyles.miniButton, GUILayout.Width(48)) && SceneView.lastActiveSceneView != null)
                    {
                        SceneView.lastActiveSceneView.Frame(new Bounds(report.ChunkCenter(c), Vector3.one * report.ChunkSize * 1.5f), false);
                    }
                }
            }
        }

        private void ChunkSizeField()
        {
            // Sizes that are whole bricks between 16 and 512 m (CH-02).
            float brick = _world.BrickWorldSize;
            int current = _world.ChunkSize;
            EditorGUI.BeginChangeCheck();
            int value = EditorGUILayout.IntSlider(new GUIContent("Chunk size (m)", "Runtime chunk edge length. Changing it only invalidates the bake cache."),
                current, (int)ChunkGrid.MinChunkSize, (int)ChunkGrid.MaxChunkSize);
            if (EditorGUI.EndChangeCheck())
            {
                int bricks = Mathf.Max(1, Mathf.RoundToInt(value / brick));
                Undo.RecordObject(_world, "Change Chunk Size");
                _world.ChunkSize = Mathf.RoundToInt(bricks * brick);
                EditorUtility.SetDirty(_world);
            }
        }

        private static WorldAsset FindSceneWorld()
        {
            WorldAuthoring world = FindAnyObjectByType<WorldAuthoring>();
            return world != null ? world.Asset : null;
        }
    }
}
