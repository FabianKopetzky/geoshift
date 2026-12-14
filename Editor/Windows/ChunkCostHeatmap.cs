using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>
    /// Chunk cost heatmap (T-41, BK-07): colours every baked chunk in the Scene view by a metric read from the bake report
    /// (<see cref="BakeReport"/>, built from the bake manifest), blue for cheap to red for the most expensive chunk, and
    /// labels the ten most expensive ones. Switched on and configured in the World window's Bake tab; the settings are
    /// kept for the editor session.
    /// </summary>
    [InitializeOnLoad]
    public static class ChunkCostHeatmap
    {
        private const string EnabledKey = "LPW.Heatmap.Enabled";
        private const string MetricKey = "LPW.Heatmap.Metric";
        private const string OpacityKey = "LPW.Heatmap.Opacity";

        static ChunkCostHeatmap()
        {
            SceneView.duringSceneGui += OnSceneGui;
        }

        /// <summary>True while the heatmap is drawn.</summary>
        public static bool Enabled
        {
            get => SessionState.GetBool(EnabledKey, false);
            set
            {
                SessionState.SetBool(EnabledKey, value);
                SceneView.RepaintAll();
            }
        }

        /// <summary>The metric the colours show.</summary>
        public static ChunkMetric Metric
        {
            get => (ChunkMetric)SessionState.GetInt(MetricKey, (int)ChunkMetric.Cost);
            set
            {
                SessionState.SetInt(MetricKey, (int)value);
                SceneView.RepaintAll();
            }
        }

        /// <summary>Fill opacity, 0.05 to 1.</summary>
        public static float Opacity
        {
            get => SessionState.GetFloat(OpacityKey, 0.45f);
            set
            {
                SessionState.SetFloat(OpacityKey, Mathf.Clamp(value, 0.05f, 1f));
                SceneView.RepaintAll();
            }
        }

        /// <summary>Colour of a normalised value: blue (0) over green and yellow to red (1).</summary>
        public static Color Ramp(float t)
        {
            t = Mathf.Clamp01(t);
            return t < 0.33f ? Color.Lerp(new Color(0.15f, 0.35f, 1f), new Color(0.2f, 0.85f, 0.35f), t / 0.33f)
                : t < 0.66f ? Color.Lerp(new Color(0.2f, 0.85f, 0.35f), new Color(1f, 0.85f, 0.2f), (t - 0.33f) / 0.33f)
                : Color.Lerp(new Color(1f, 0.85f, 0.2f), new Color(1f, 0.2f, 0.15f), (t - 0.66f) / 0.34f);
        }

        /// <summary>The chunk with the highest value of a metric in a report, or null.</summary>
        public static ChunkCost? Hottest(BakeReport report, ChunkMetric metric)
        {
            ChunkCost? best = null;
            if (report == null)
            {
                return null;
            }

            foreach (ChunkCost c in report.Chunks)
            {
                if (best == null || c.Value(metric) > best.Value.Value(metric))
                {
                    best = c;
                }
            }

            return best;
        }

        private static string s_LoadedPath;
        private static System.DateTime s_LoadedTime;
        private static BakeReport s_Report;
        private static readonly Dictionary<(int, int), float> s_Heights = new Dictionary<(int, int), float>();
        private static readonly Vector3[] s_Quad = new Vector3[4];

        /// <summary>The report of the scene's world, reloaded when its file changes (null when not baked).</summary>
        public static BakeReport CurrentReport()
        {
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            return world == null || world.Asset == null ? null : CurrentReportFor(world.Asset);
        }

        /// <summary>The report of a world, cached until its file changes (null when not baked).</summary>
        public static BakeReport CurrentReportFor(WorldAsset asset)
        {
            string path = BakeReport.PathOf(asset);
            System.DateTime time = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
            if (path != s_LoadedPath || time != s_LoadedTime)
            {
                s_LoadedPath = path;
                s_LoadedTime = time;
                s_Report = BakeReport.Load(path);
                s_Heights.Clear();
            }

            return s_Report;
        }

        private static void OnSceneGui(SceneView view)
        {
            if (!Enabled || Event.current.type != EventType.Repaint)
            {
                return;
            }

            BakeReport report = CurrentReport();
            if (report == null || report.Chunks.Count == 0)
            {
                return;
            }

            AuthoringContext context = WorldTool.FindContext();
            ChunkMetric metric = Metric;
            double max = report.MaxOf(metric);
            float size = report.ChunkSize;
            float alpha = Opacity;
            using (new Handles.DrawingScope())
            {
                Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
                foreach (ChunkCost c in report.Chunks)
                {
                    float y = HeightOf(context, c, size) + 0.5f;
                    float x0 = c.X * size, z0 = c.Z * size;
                    s_Quad[0] = new Vector3(x0, y, z0);
                    s_Quad[1] = new Vector3(x0 + size, y, z0);
                    s_Quad[2] = new Vector3(x0 + size, y, z0 + size);
                    s_Quad[3] = new Vector3(x0, y, z0 + size);
                    Color color = Ramp((float)(c.Value(metric) / max));
                    Handles.DrawSolidRectangleWithOutline(s_Quad, new Color(color.r, color.g, color.b, alpha), new Color(0f, 0f, 0f, alpha * 0.6f));
                }

                for (int i = 0; i < report.TopChunks.Count; i++)
                {
                    ChunkCost c = report.TopChunks[i];
                    Vector3 p = report.ChunkCenter(c);
                    p.y = HeightOf(context, c, size) + 2f;
                    Handles.Label(p, $"#{i + 1}  {BakeReport.Format(metric, c.Value(metric))}", EditorStyles.whiteMiniLabel);
                }
            }
        }

        private static float HeightOf(AuthoringContext context, in ChunkCost c, float size)
        {
            if (s_Heights.TryGetValue((c.X, c.Z), out float h))
            {
                return h;
            }

            h = 0f;
            if (context != null)
            {
                float voxel = context.Field.VoxelSize;
                var column = new int2((int)math.floor((c.X + 0.5f) * size / voxel), (int)math.floor((c.Z + 0.5f) * size / voxel));
                float top = context.Field.WorldBounds.IsValid ? context.Field.WorldBounds.Max.y : 512f;
                if (!TileOperations.TrySurfaceHeight(context.Field, column, top, (int)math.min(4096f, (top + 512f) / voxel), out h))
                {
                    h = 0f;
                }
            }

            s_Heights[(c.X, c.Z)] = h;
            return h;
        }
    }
}
