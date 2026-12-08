using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// T-08 test brush: a <see cref="WorldTool"/> that does not edit the terrain. It shows the brush cursor and marks
    /// every dab of the last stroke, so picking, spacing and the stroke lifecycle can be checked by hand. Select it in
    /// the scene view tool bar (or <i>Tools > Low Poly Worldbuilder > Test Brush</i>) in a scene with a World.
    /// </summary>
    [EditorTool("LPW Test Brush")]
    public sealed class TestBrushTool : WorldTool
    {
        private readonly List<float3> _dabs = new List<float3>();
        private readonly List<float3> _normals = new List<float3>();

        /// <summary>Selects the test brush.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Test Brush (T-08)")]
        public static void Select() => ToolManager.SetActiveTool<TestBrushTool>();

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            _dabs.Clear();
            _normals.Clear();
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            _dabs.Add(dab.Position);
            _normals.Add(dab.Normal);
        }

        /// <inheritdoc/>
        protected override void StrokeEnd(AuthoringContext context)
        {
            Debug.Log($"[LPW] Test brush stroke: {_dabs.Count} dabs, spacing {Brush.SpacingMetres:F2} m");
        }

        /// <inheritdoc/>
        public override void OnToolGUI(EditorWindow window)
        {
            base.OnToolGUI(window);
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            using (new Handles.DrawingScope(new Color(0.3f, 1f, 0.9f, 0.9f)))
            {
                float size = math.max(0.15f, Brush.Size * 0.06f);
                for (int i = 0; i < _dabs.Count; i++)
                {
                    Handles.DrawWireDisc(_dabs[i], _normals[i], size);
                }
            }
        }
    }
}
