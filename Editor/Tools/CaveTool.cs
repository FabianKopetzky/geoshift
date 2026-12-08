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
    /// Cave tool (T-11, ST-08) with four modes. <b>Tunnel:</b> clicks add path nodes (pushed into the terrain by the depth
    /// setting, or placed in the air), handles edit them, and a preview shows the rock that will be removed
    /// (<see cref="CapsuleSweepOp"/>); Enter or <i>Commit</i> carves it as one undo step, Esc cancels. <b>Chamber:</b> a click
    /// places a noisy ellipsoid (<see cref="EllipsoidOp"/>) with position and size handles, previewed and committed the
    /// same way. <b>Entrance:</b> drag from the surface to carve inward along the view direction. <b>Freehand:</b> a brush
    /// that carves noisy spheres (Ctrl adds). See DECISIONS T11-1 and T11-2.
    /// </summary>
    [EditorTool("Cave")]
    public sealed class CaveTool : SweepTool
    {
        private static readonly Color s_PreviewColor = new Color(0.35f, 0.85f, 1f, 0.55f);
        private readonly PathEditor _path = new PathEditor(CapsuleSweepOp.MaxNodes);
        private readonly List<float3> _positions = new List<float3>();
        private readonly List<float> _radii = new List<float>();
        private FieldPreviewLayer _preview;
        private int _previewVersion = -1;
        private bool _hasChamber;
        private float3 _chamberCenter;
        private float3 _chamberRadii;
        private int _chamberVersion;
        private bool _carveFreehand;

        /// <summary>The tunnel path being edited.</summary>
        public PathEditor Path => _path;

        /// <summary>True while a chamber is placed and not yet committed.</summary>
        public bool HasChamber => _hasChamber;

        /// <summary>Time of the last preview update in milliseconds.</summary>
        public double PreviewMs => _preview != null ? _preview.LastUpdateMs : 0.0;

        /// <summary>Status line for the overlay (sizes, slope warnings, errors).</summary>
        public string Status { get; private set; } = "";

        private static SculptSettings Settings => BrushSession.instance.Sculpt;

        /// <inheritdoc/>
        protected override bool UsesDabs => Settings.CaveMode == CaveMode.Freehand;

        /// <inheritdoc/>
        protected override string UndoName
        {
            get
            {
                switch (Settings.CaveMode)
                {
                    case CaveMode.Chamber:
                        return "Carve Chamber";
                    case CaveMode.Entrance:
                        return "Carve Cave Entrance";
                    case CaveMode.Freehand:
                        return "Carve Cave";
                    default:
                        return "Carve Tunnel";
                }
            }
        }

        /// <inheritdoc/>
        protected override float TipFraction => 0.8f;

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Cave", false, 26)]
        public static void Select() => ToolManager.SetActiveTool<CaveTool>();

        /// <summary>Builds the tunnel op of the current path, or false with fewer than two nodes.</summary>
        public bool TryCreateTunnelOp(float voxelSize, CaveOpMode mode, out CapsuleSweepOp op)
        {
            op = default;
            if (_path.Count < 2)
            {
                return false;
            }

            _positions.Clear();
            _radii.Clear();
            foreach (PathEditor.Node n in _path.Nodes)
            {
                _positions.Add(n.Position);
                _radii.Add(n.Radius);
            }

            op = CapsuleSweepOp.Create(_positions, _radii, Settings.CaveShape, mode, voxelSize);
            return true;
        }

        /// <summary>Places a chamber (as a click in Chamber mode would).</summary>
        public void PlaceChamber(float3 center, float3 radii)
        {
            _chamberCenter = center;
            _chamberRadii = math.max(radii, 0.5f);
            _hasChamber = true;
            _chamberVersion++;
        }

        /// <summary>Carves the previewed tunnel or chamber as one undo step and clears it.</summary>
        /// <returns>True if the terrain changed.</returns>
        public bool Commit(AuthoringContext context)
        {
            if (context == null)
            {
                return false;
            }

            bool changed = false;
            try
            {
                if (Settings.CaveMode == CaveMode.Chamber && _hasChamber)
                {
                    changed = ApplyAsUndoStep(context, CreateChamberOp(context.Field.VoxelSize, CaveOpMode.Subtract));
                }
                else if (Settings.CaveMode == CaveMode.Tunnel && TryCreateTunnelOp(context.Field.VoxelSize, CaveOpMode.Subtract, out CapsuleSweepOp op))
                {
                    changed = ApplyAsUndoStep(context, op);
                }
            }
            catch (ArgumentException ex)
            {
                Status = ex.Message;
                return false;
            }

            Cancel();
            return changed;
        }

        /// <summary>Discards the path or chamber and the preview.</summary>
        public void Cancel()
        {
            _path.Clear();
            _hasChamber = false;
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
        protected override void StrokeBegin(AuthoringContext context)
        {
            _carveFreehand = !Brush.EffectiveInvert;
            base.StrokeBegin(context);
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            // Freehand: one noisy sphere per dab, sized by the brush and its strength.
            float radius = math.cmax(shape.Extents) * math.lerp(0.4f, 1f, math.abs(strength));
            _positions.Clear();
            _radii.Clear();
            _positions.Add(dab.Position);
            _radii.Add(radius);
            CapsuleSweepOp op = CapsuleSweepOp.Create(_positions, _radii, Settings.CaveShape, _carveFreehand ? CaveOpMode.Subtract : CaveOpMode.Add,
                context.Field.VoxelSize);
            ApplyOp(context, op, dab.Position);
        }

        /// <inheritdoc/>
        protected override float3 SweepDirection(float3 normal, float3 viewDirection) => math.normalizesafe(viewDirection, -normal);

        /// <inheritdoc/>
        protected override SweptOp CreateOp(AuthoringContext context, in BrushShape profile, float length)
        {
            // Entrance: from just outside the surface inward along the view direction.
            float radius = Brush.Size;
            float3 start = Anchor - Direction * (0.5f * radius);
            return SweptOp.Create(start, Anchor + Direction * length, radius, profile, TipFraction, SweptOpMode.Subtract, Settings.Blend,
                context.Field.VoxelSize);
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            CaveMode mode = Settings.CaveMode;
            if (mode == CaveMode.Entrance || mode == CaveMode.Freehand)
            {
                if (mode == CaveMode.Entrance)
                {
                    base.ToolGUI(context, view, e);
                }

                return;
            }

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

            if (mode == CaveMode.Tunnel)
            {
                _path.OnSceneGUI(Settings.CaveSlopeLimit);
            }
            else
            {
                ChamberHandles();
            }

            // A click that no handle took adds a node or places the chamber.
            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && GUIUtility.hotControl == 0)
            {
                Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
                bool hit = Pick(context, ray, out FieldHit fieldHit);
                if (!hit && Brush.AirPlacement)
                {
                    fieldHit = AirHit(ray, Brush.AirDistance);
                    hit = true;
                }

                if (hit)
                {
                    float3 into = math.normalizesafe((float3)ray.direction);
                    if (mode == CaveMode.Tunnel)
                    {
                        float radius = Brush.Size;
                        if (!_path.Add(fieldHit.Position + into * (Settings.CaveDepth * radius), radius))
                        {
                            Status = $"A tunnel has at most {_path.MaxNodes} nodes.";
                        }
                    }
                    else
                    {
                        float3 radii = Settings.ChamberRadii;
                        PlaceChamber(fieldHit.Position + into * (Settings.CaveDepth * radii.y), radii);
                    }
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

        private void ChamberHandles()
        {
            if (!_hasChamber)
            {
                return;
            }

            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.PositionHandle(_chamberCenter, Quaternion.identity);
            Vector3 scaled = Handles.ScaleHandle(_chamberRadii, _chamberCenter, Quaternion.identity, HandleUtility.GetHandleSize(_chamberCenter) * 1.4f);
            if (EditorGUI.EndChangeCheck())
            {
                PlaceChamber(moved, scaled);
                Settings.ChamberRadii = _chamberRadii;
            }

            using (new Handles.DrawingScope(new Color(1f, 0.85f, 0.3f, 0.8f)))
            {
                Handles.DrawWireDisc(_chamberCenter, Vector3.up, math.max(_chamberRadii.x, _chamberRadii.z), 1.5f);
            }
        }

        private EllipsoidOp CreateChamberOp(float voxelSize, CaveOpMode mode)
        {
            return EllipsoidOp.Create(_chamberCenter, _chamberRadii, quaternion.identity, Settings.CaveShape, mode, voxelSize);
        }

        private void RefreshPreview(AuthoringContext context)
        {
            // The version covers path or chamber edits and the shape settings.
            int version = HashCode.Combine(_path.Version, _chamberVersion, Settings.CaveMode, Settings.CaveShape.GetHashCode());
            if (version == _previewVersion)
            {
                return;
            }

            _previewVersion = version;
            _preview ??= new FieldPreviewLayer();
            try
            {
                if (Settings.CaveMode == CaveMode.Chamber && _hasChamber)
                {
                    _preview.Update(context.Field, CreateChamberOp(context.Field.VoxelSize, CaveOpMode.Intersect));
                    Status = $"Chamber {_chamberRadii.x * 2f:F0} × {_chamberRadii.y * 2f:F0} × {_chamberRadii.z * 2f:F0} m · preview {PreviewMs:F0} ms · Enter commits, Esc cancels";
                }
                else if (Settings.CaveMode == CaveMode.Tunnel && TryCreateTunnelOp(context.Field.VoxelSize, CaveOpMode.Intersect, out CapsuleSweepOp op))
                {
                    _preview.Update(context.Field, op);
                    float slope = _path.MaxSlopeDegrees;
                    string warning = slope > Settings.CaveSlopeLimit ? $" · steepest {slope:F0}° exceeds {Settings.CaveSlopeLimit:F0}° (red)" : $" · steepest {slope:F0}°";
                    Status = $"Tunnel {_path.Length:F0} m, {_path.Count} nodes{warning} · preview {PreviewMs:F0} ms · Enter commits, Esc cancels";
                }
                else
                {
                    _preview.Clear();
                    Status = Settings.CaveMode == CaveMode.Tunnel
                        ? (_path.Count == 0 ? "Click the terrain to add tunnel nodes." : "Add a second node.")
                        : "Click the terrain to place a chamber.";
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
