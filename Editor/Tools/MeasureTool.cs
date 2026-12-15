using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Measure tool (T-39, ST-14). Shows height and slope under the cursor; click to pin a point and read the straight and
    /// horizontal distance, rise and grade to the cursor. Optionally draws a height grid of labelled lines around the cursor.
    /// Shift+click clears the pin.
    /// </summary>
    public sealed class MeasureTool : WorldTool
    {
        private static readonly Rect s_Panel = new Rect(10, 10, 420, 100);

        /// <inheritdoc/>
        public override bool ShowsBrushSettings => false;

        /// <inheritdoc/>
        protected override Rect ScenePanelRect => s_Panel;

        private bool _pinned;
        private float3 _pin;
        private bool _grid;
        private float _gridStep = 8f;

        /// <inheritdoc/>
        protected override bool UsesDabs => false;

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Measure", false, 37)]
        public static void Select() => ToolManager.SetActiveTool<MeasureTool>();

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            if (context == null)
            {
                return;
            }

            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && GUIUtility.hotControl == 0 && HasCursorHit)
            {
                _pinned = !e.shift;
                _pin = CursorHit.Position;
                e.Use();
            }

            string text = "Move over the terrain";
            if (HasCursorHit)
            {
                float3 p = CursorHit.Position;
                float top = p.y + 8f;
                string h = TerrainMeasure.TryHeight(context.Field, p.xz, top, 64f, out float height) ? height.ToString("F2") + " m" : "-";
                string s = TerrainMeasure.TrySlope(context.Field, p.xz, top, 64f, out float slope) ? slope.ToString("F1") + " deg" : "-";
                text = "Height " + h + "   Slope " + s;
                if (_pinned)
                {
                    TerrainMeasure.Distance(_pin, p, out float straight, out float horizontal, out float rise, out float grade);
                    text += "\nDistance " + straight.ToString("F2") + " m (horizontal " + horizontal.ToString("F2") + ", rise " + rise.ToString("F2") + ", grade " + grade.ToString("F1") + " %)";
                    Handles.color = Color.yellow;
                    Handles.DrawLine(_pin, p);
                    Handles.DrawWireDisc(_pin, Vector3.up, 0.5f);
                }

                if (_grid)
                {
                    DrawGrid(context, p);
                }
            }

            Handles.BeginGUI();
            GUILayout.BeginArea(s_Panel, "Measure", GUI.skin.window);
            GUILayout.Label(text);
            _grid = GUILayout.Toggle(_grid, "Height grid");
            if (_grid)
            {
                _gridStep = EditorGUILayout.Slider("Step (m)", _gridStep, 1f, 32f);
            }

            GUILayout.EndArea();
            Handles.EndGUI();
        }

        private void DrawGrid(AuthoringContext context, float3 around)
        {
            float step = _gridStep;
            int n = 6;
            float2 origin = math.round(around.xz / step) * step;
            Handles.color = new Color(1f, 1f, 1f, 0.6f);
            for (int iz = -n; iz <= n; iz++)
            {
                for (int ix = -n; ix <= n; ix++)
                {
                    float2 xz = origin + new float2(ix, iz) * step;
                    if (TerrainMeasure.TryHeight(context.Field, xz, around.y + 64f, 256f, out float y))
                    {
                        var at = new Vector3(xz.x, y, xz.y);
                        Handles.DrawWireDisc(at, Vector3.up, 0.15f);
                        if (ix % 2 == 0 && iz % 2 == 0)
                        {
                            Handles.Label(at, y.ToString("F1"));
                        }
                    }
                }
            }
        }
    }
}
