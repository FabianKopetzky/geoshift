using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Path / Ramp (T-38, ST-12). Clicks on the terrain add nodes of a road; every node's height is the road height there
    /// and its radius handle sets the half width of the bed. A preview shows the terrain as it will look; Enter or
    /// <i>Commit</i> builds the road bed and its embankments (<see cref="RampOp"/>) as one undo step, Esc cancels. Move a
    /// node up or down to change the grade between two nodes.
    /// </summary>
    [EditorTool("Path Ramp")]
    public sealed class RampTool : SculptTool
    {
        private static readonly Color s_PreviewColor = new Color(0.9f, 0.8f, 0.4f, 0.55f);
        private readonly PathEditor _path = new PathEditor(RampOp.MaxNodes);
        private readonly List<float3> _positions = new List<float3>();
        private readonly List<float> _widths = new List<float>();
        private FieldPreviewLayer _preview;
        private int _previewVersion = -1;

        /// <summary>The road line being edited.</summary>
        public PathEditor Path => _path;

        /// <summary>Time of the last preview update in milliseconds.</summary>
        public double PreviewMs => _preview != null ? _preview.LastUpdateMs : 0.0;

        /// <summary>Status line for the overlay.</summary>
        public string Status { get; private set; } = "";

        private static TerraformSettings Settings => BrushSession.instance.Terraform;

        /// <inheritdoc/>
        protected override string UndoName => "Build Path";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Path Ramp", false, 34)]
        public static void Select() => ToolManager.SetActiveTool<RampTool>();

        /// <summary>Builds the op of the current line, or false with fewer than two nodes.</summary>
        public bool TryCreateOp(TerrainField field, out RampOp op)
        {
            op = default;
            if (_path.Count < 2)
            {
                return false;
            }

            _positions.Clear();
            _widths.Clear();
            foreach (PathEditor.Node n in _path.Nodes)
            {
                _positions.Add(n.Position);
                _widths.Add(n.Radius);
            }

            op = RampOp.Create(_positions, _widths, Settings.RampSlope, Settings.RampReach, field.VoxelSize);
            return true;
        }

        /// <summary>Builds the previewed path as one undo step and clears the line.</summary>
        /// <returns>True if the terrain changed.</returns>
        public bool Commit(AuthoringContext context)
        {
            if (context == null)
            {
                return false;
            }

            bool changed;
            try
            {
                if (!TryCreateOp(context.Field, out RampOp op))
                {
                    return false;
                }

                changed = ApplyAsUndoStep(context, op, _path.Nodes[0].Position);
            }
            catch (ArgumentException ex)
            {
                Status = ex.Message;
                return false;
            }

            Cancel();
            return changed;
        }

        /// <summary>Discards the line and the preview.</summary>
        public void Cancel()
        {
            _path.Clear();
            _preview?.Clear();
            _previewVersion = -1;
            Status = "";
            SceneView.RepaintAll();
        }

        /// <inheritdoc/>
        public override void OnWillBeDeactivated()
        {
            Cancel();
            base.OnWillBeDeactivated();
        }

        /// <inheritdoc/>
        protected override void OnDisable()
        {
            _preview?.Dispose();
            _preview = null;
            base.OnDisable();
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            if (context == null)
            {
                return;
            }

            if (e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    Commit(context);
                    e.Use();
                    return;
                }

                if (e.keyCode == KeyCode.Escape)
                {
                    Cancel();
                    e.Use();
                    return;
                }
            }

            _path.OnSceneGUI(30f);
            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && GUIUtility.hotControl == 0)
            {
                Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
                bool hit = Pick(context, ray, out FieldHit fieldHit);
                if (!hit && Brush.AirPlacement)
                {
                    fieldHit = AirHit(ray, Brush.AirDistance);
                    hit = true;
                }

                if (hit && !_path.Add(fieldHit.Position, Settings.RampWidth))
                {
                    Status = $"A path has at most {_path.MaxNodes} nodes.";
                }

                e.Use();
            }

            if (e.type == EventType.Layout || e.type == EventType.Repaint)
            {
                RefreshPreview(context);
            }

            if (e.type == EventType.Repaint)
            {
                _preview?.Draw(s_PreviewColor);
            }
        }

        private void RefreshPreview(AuthoringContext context)
        {
            int version = HashCode.Combine(_path.Version, Settings.RampSlope, Settings.RampReach);
            if (version == _previewVersion)
            {
                return;
            }

            _previewVersion = version;
            _preview ??= new FieldPreviewLayer();
            try
            {
                if (TryCreateOp(context.Field, out RampOp op))
                {
                    FieldOpSettings preview = FieldOpSettings.Default;
                    preview.SkipRenormalize = true;
                    _preview.Update(context.Field, op, preview);
                    Status = $"Path {_path.Length:F0} m, {_path.Count} nodes, steepest grade {_path.MaxSlopeDegrees:F0}° · preview {PreviewMs:F0} ms · Enter commits, Esc cancels";
                }
                else
                {
                    _preview.Clear();
                    Status = _path.Count == 0 ? "Click the terrain along the path." : "Add a second node.";
                }
            }
            catch (ArgumentException ex)
            {
                _preview.Clear();
                Status = ex.Message;
            }
        }
    }
}
