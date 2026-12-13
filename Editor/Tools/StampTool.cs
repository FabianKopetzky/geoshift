using System;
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
    /// Primitive stamps (T-38, ST-13): click the terrain to place a sphere, box, capsule or cone, then move (W), rotate (E)
    /// and scale (R) it with the usual handles. A preview shows the result; Enter or <i>Commit</i> adds or subtracts it
    /// (<see cref="StampOp"/>) as one undo step, Esc cancels. Clicking elsewhere moves the stamp there.
    /// </summary>
    [EditorTool("Stamp")]
    public sealed class StampTool : SculptTool
    {
        private static readonly Color s_PreviewColor = new Color(0.5f, 0.8f, 1f, 0.55f);
        private FieldPreviewLayer _preview;
        private int _previewVersion = -1;
        private float3 _position;
        private Quaternion _rotation = Quaternion.identity;

        /// <summary>What the handles change.</summary>
        public enum HandleMode
        {
            /// <summary>Move handle.</summary>
            Move,

            /// <summary>Rotation handle.</summary>
            Rotate,

            /// <summary>Scale handle.</summary>
            Scale,
        }

        /// <summary>True once a stamp is placed.</summary>
        public bool Placed { get; private set; }

        /// <summary>Which handle is shown.</summary>
        public HandleMode Handle { get; set; }

        /// <summary>Position of the stamp.</summary>
        public float3 Position => _position;

        /// <summary>Status line for the overlay.</summary>
        public string Status { get; private set; } = "Click the terrain to place a stamp.";

        private static TerraformSettings Settings => BrushSession.instance.Terraform;

        /// <inheritdoc/>
        protected override string UndoName => "Stamp Terrain";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Stamp", false, 35)]
        public static void Select() => ToolManager.SetActiveTool<StampTool>();

        /// <summary>Places the stamp.</summary>
        public void Place(float3 position, Quaternion rotation)
        {
            _position = position;
            _rotation = rotation;
            Placed = true;
            _previewVersion = -1;
            SceneView.RepaintAll();
        }

        /// <summary>The op of the placed stamp.</summary>
        public StampOp CreateOp(float voxelSize) =>
            StampOp.Create(Settings.StampShape, Settings.StampMode, _position, _rotation, Settings.StampSize, Settings.StampSmooth, voxelSize);

        /// <summary>Applies the stamp as one undo step and clears it.</summary>
        /// <returns>True if the terrain changed.</returns>
        public bool Commit(AuthoringContext context)
        {
            if (context == null || !Placed)
            {
                return false;
            }

            bool changed = ApplyAsUndoStep(context, CreateOp(context.Field.VoxelSize), _position);
            Cancel();
            return changed;
        }

        /// <summary>Discards the stamp and the preview.</summary>
        public void Cancel()
        {
            Placed = false;
            _preview?.Clear();
            _previewVersion = -1;
            Status = "Click the terrain to place a stamp.";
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

            if (e.type == EventType.KeyDown && !e.control && !e.alt)
            {
                switch (e.keyCode)
                {
                    case KeyCode.Return:
                    case KeyCode.KeypadEnter:
                        Commit(context);
                        e.Use();
                        return;
                    case KeyCode.Escape:
                        Cancel();
                        e.Use();
                        return;
                    case KeyCode.W:
                        Handle = HandleMode.Move;
                        e.Use();
                        break;
                    case KeyCode.E:
                        Handle = HandleMode.Rotate;
                        e.Use();
                        break;
                    case KeyCode.R:
                        Handle = HandleMode.Scale;
                        e.Use();
                        break;
                }
            }

            if (Placed)
            {
                DrawHandles();
            }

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
                    Place(fieldHit.Position, Placed ? _rotation : Quaternion.identity);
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

        private void DrawHandles()
        {
            Vector3 pos = _position;
            EditorGUI.BeginChangeCheck();
            switch (Handle)
            {
                case HandleMode.Rotate:
                    Quaternion rotation = Handles.RotationHandle(_rotation, pos);
                    if (EditorGUI.EndChangeCheck())
                    {
                        _rotation = rotation;
                        _previewVersion = -1;
                    }

                    break;
                case HandleMode.Scale:
                    Vector3 size = Handles.ScaleHandle(Settings.StampSize, pos, _rotation, HandleUtility.GetHandleSize(pos));
                    if (EditorGUI.EndChangeCheck())
                    {
                        Settings.StampSize = size;
                        BrushSession.instance.NotifyChanged();
                        _previewVersion = -1;
                    }

                    break;
                default:
                    Vector3 moved = Handles.PositionHandle(pos, _rotation);
                    if (EditorGUI.EndChangeCheck())
                    {
                        _position = moved;
                        _previewVersion = -1;
                    }

                    break;
            }
        }

        private void RefreshPreview(AuthoringContext context)
        {
            TerraformSettings s = Settings;
            int version = HashCode.Combine(_position, _rotation, s.StampSize, s.StampShape, s.StampMode, s.StampSmooth, Placed);
            if (version == _previewVersion)
            {
                return;
            }

            _previewVersion = version;
            _preview ??= new FieldPreviewLayer();
            if (!Placed)
            {
                _preview.Clear();
                return;
            }

            try
            {
                FieldOpSettings preview = FieldOpSettings.Default;
                preview.SkipRenormalize = true;
                _preview.Update(context.Field, CreateOp(context.Field.VoxelSize), preview);
                Status = $"{s.StampShape} {s.StampMode} · W move, E rotate, R scale · Enter commits, Esc cancels · preview {_preview.LastUpdateMs:F0} ms";
            }
            catch (ArgumentException ex)
            {
                _preview.Clear();
                Status = ex.Message;
            }
        }
    }
}
