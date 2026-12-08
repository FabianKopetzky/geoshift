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
    /// Cliff tool (T-12, ST-07). Clicks on the terrain add nodes along the foot of the cliff (each with the cliff height,
    /// adjustable with a slider handle on the node's post); the high side is on the left of the drawing direction, shown
    /// by arrows, and <i>Flip side</i> (F) swaps it. A preview shows the rock the cliff adds (<see cref="CliffOp"/> in
    /// <see cref="CliffOpMode.AddedVolume"/>); Enter or <i>Commit</i> builds it as one undo step, Esc cancels. See
    /// DECISIONS T12-1 and T12-2.
    /// </summary>
    [EditorTool("Cliff")]
    public sealed class CliffTool : SculptTool
    {
        private static readonly Color s_PreviewColor = new Color(1f, 0.6f, 0.25f, 0.55f);
        private static readonly Color s_SideColor = new Color(1f, 0.85f, 0.3f, 0.9f);
        private readonly PathEditor _path = new PathEditor(CliffOp.MaxNodes) { RadiusIsHeight = true };
        private readonly List<float3> _positions = new List<float3>();
        private readonly List<float> _heights = new List<float>();
        private readonly Vector3[] _curve = new Vector3[CliffOp.MaxPoints];
        private FieldPreviewLayer _preview;
        private int _previewVersion = -1;
        private int _curveCount;

        /// <summary>The cliff foot line being edited.</summary>
        public PathEditor Path => _path;

        /// <summary>Time of the last preview update in milliseconds.</summary>
        public double PreviewMs => _preview != null ? _preview.LastUpdateMs : 0.0;

        /// <summary>Status line for the overlay.</summary>
        public string Status { get; private set; } = "";

        private static SculptSettings Settings => BrushSession.instance.Sculpt;

        /// <summary>The preview skips re-normalisation: it covers thousands of bricks and only nudges vertices.</summary>
        public static FieldOpSettings PreviewSettings
        {
            get
            {
                FieldOpSettings settings = FieldOpSettings.Default;
                settings.SkipRenormalize = true;
                return settings;
            }
        }

        /// <inheritdoc/>
        protected override string UndoName => "Build Cliff";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Cliff", false, 27)]
        public static void Select() => ToolManager.SetActiveTool<CliffTool>();

        /// <summary>Builds the cliff op of the current line, fitted to the terrain of <paramref name="field"/>, or false with fewer than two nodes.</summary>
        public bool TryCreateOp(TerrainField field, CliffOpMode mode, out CliffOp op)
        {
            op = default;
            if (_path.Count < 2)
            {
                return false;
            }

            _positions.Clear();
            _heights.Clear();
            foreach (PathEditor.Node n in _path.Nodes)
            {
                _positions.Add(n.Position);
                _heights.Add(n.Radius);
            }

            op = CliffOp.Create(_positions, _heights, Settings.CliffShape, mode, field.VoxelSize);
            op.FitToTerrain(field);
            return true;
        }

        /// <summary>Swaps the high side.</summary>
        public void FlipSide()
        {
            Settings.CliffFlip = !Settings.CliffFlip;
            BrushSession.instance.NotifyChanged();
            SceneView.RepaintAll();
        }

        /// <summary>Builds the previewed cliff as one undo step and clears the line.</summary>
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
                if (!TryCreateOp(context.Field, CliffOpMode.Lift, out CliffOp op))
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
            _curveCount = 0;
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

                if (e.keyCode == KeyCode.F && _path.Count > 0 && !e.control && !e.alt && !e.shift)
                {
                    FlipSide();
                    e.Use();
                    return;
                }
            }

            _path.OnSceneGUI(90f);

            // A click that no handle took adds a node on the terrain (or in the air with air placement).
            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && GUIUtility.hotControl == 0)
            {
                Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
                bool hit = Pick(context, ray, out FieldHit fieldHit);
                if (!hit && Brush.AirPlacement)
                {
                    fieldHit = AirHit(ray, Brush.AirDistance);
                    hit = true;
                }

                if (hit && !_path.Add(fieldHit.Position, Settings.CliffHeight))
                {
                    Status = $"A cliff has at most {_path.MaxNodes} nodes.";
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
                DrawCurveAndSide();
            }
        }

        private void DrawCurveAndSide()
        {
            if (_curveCount < 2)
            {
                return;
            }

            Handles.color = new Color(s_SideColor.r, s_SideColor.g, s_SideColor.b, 0.5f);
            Handles.DrawAAPolyLine(2f, _curveCount, _curve);

            // Arrows towards the high side, one per node segment.
            Handles.color = s_SideColor;
            float sign = Settings.CliffFlip ? -1f : 1f;
            for (int i = 1; i < _path.Count; i++)
            {
                float3 a = _path.Nodes[i - 1].Position;
                float3 b = _path.Nodes[i].Position;
                float2 dir = math.normalizesafe((b - a).xz);
                if (math.all(dir == 0f))
                {
                    continue;
                }

                var side = new float3(-dir.y, 0f, dir.x) * sign;
                float3 mid = math.lerp(a, b, 0.5f) + new float3(0f, 0.5f, 0f);
                float size = HandleUtility.GetHandleSize(mid) * 0.6f;
                Handles.ArrowHandleCap(0, mid, Quaternion.LookRotation(side, Vector3.up), size, EventType.Repaint);
            }
        }

        private void RefreshPreview(AuthoringContext context)
        {
            int version = HashCode.Combine(_path.Version, Settings.CliffShape.GetHashCode());
            if (version == _previewVersion)
            {
                return;
            }

            _previewVersion = version;
            _preview ??= new FieldPreviewLayer();
            _curveCount = 0;
            try
            {
                if (TryCreateOp(context.Field, CliffOpMode.AddedVolume, out CliffOp op))
                {
                    _curveCount = op.PointCount;
                    for (int i = 0; i < op.PointCount; i++)
                    {
                        _curve[i] = op.Position(i);
                    }

                    _preview.Update(context.Field, op, PreviewSettings);
                    Status = $"Cliff {_path.Length:F0} m, {_path.Count} nodes, {_path.Nodes[_path.Count - 1].Radius:F0} m high at the last node · preview {PreviewMs:F0} ms · F flips the side, Enter commits, Esc cancels";
                }
                else
                {
                    _preview.Clear();
                    Status = _path.Count == 0 ? "Click the terrain along the foot of the cliff." : "Add a second node.";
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
