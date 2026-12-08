using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Base of the drag tools that sweep a sphere along a path (T-10: Extrude, Undercut). The mouse-down point on the
    /// surface anchors the path; dragging sets its length. While dragging, the tool reverts its stroke and applies a new
    /// <see cref="SweptOp"/> for the current length, so the result follows the mouse and the stroke is still one undo
    /// step (DECISIONS T10-3).
    /// </summary>
    public abstract class SweepTool : SculptTool
    {
        private static readonly Color s_PathColor = new Color(1f, 0.95f, 0.6f, 1f);

        private BrushShape _profile;
        private float _applied;

        /// <summary>Surface point where the current or last stroke started.</summary>
        public float3 Anchor { get; private set; }

        /// <summary>Surface normal at <see cref="Anchor"/>.</summary>
        public float3 AnchorNormal { get; private set; }

        /// <summary>Unit sweep direction of the current stroke.</summary>
        public float3 Direction { get; private set; }

        /// <summary>Current path length in metres.</summary>
        public float Length { get; private set; }

        /// <inheritdoc/>
        protected override bool UsesDabs => false;

        /// <summary>Unit sweep direction for a stroke starting on a surface with this normal.</summary>
        protected abstract float3 SweepDirection(float3 normal, float3 viewDirection);

        /// <summary>The op for the current stroke at a given length.</summary>
        /// <param name="context">The world being edited.</param>
        /// <param name="profile">The placed brush; its falloff shapes the radius profile, its size is the radius.</param>
        /// <param name="length">Path length in metres.</param>
        protected abstract SweptOp CreateOp(AuthoringContext context, in BrushShape profile, float length);

        /// <summary>
        /// Distance from <paramref name="anchor"/> along <paramref name="direction"/> to the point of that line closest
        /// to a ray (0 when behind the anchor); NaN when ray and line are nearly parallel.
        /// </summary>
        public static float LineDragLength(float3 anchor, float3 direction, float3 rayOrigin, float3 rayDirection)
        {
            float3 u = math.normalizesafe(direction);
            float3 v = math.normalizesafe(rayDirection);
            float b = math.dot(u, v);
            float denom = 1f - b * b;
            if (denom < 0.003f)
            {
                return float.NaN;
            }

            float3 w0 = anchor - rayOrigin;
            float s = (b * math.dot(v, w0) - math.dot(u, w0)) / denom;
            return math.max(0f, s);
        }

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            base.StrokeBegin(context);
            Anchor = CursorHit.Position;
            AnchorNormal = CursorHit.Normal;
            Direction = math.normalizesafe(SweepDirection(AnchorNormal, ViewDirection), new float3(0f, 1f, 0f));
            var dab = new BrushDab { Position = Anchor, Normal = AnchorNormal };
            _profile = Brush.CreateShape(dab, ViewDirection, 0u, out _, false);
            Length = 0f;
            _applied = 0f;
        }

        /// <inheritdoc/>
        protected override void StrokeDrag(AuthoringContext context, Ray ray, Vector2 mousePosition)
        {
            float length = LineDragLength(Anchor, Direction, ray.origin, ray.direction);
            if (float.IsNaN(length))
            {
                // Dragging along the view: use the vertical mouse distance instead.
                float metresPerPoint = HandleUtility.GetHandleSize(Anchor) / 80f;
                length = math.max(0f, (StrokeStartMouse.y - mousePosition.y) * metresPerPoint);
            }

            if (math.abs(length - _applied) < 0.25f * context.Field.VoxelSize)
            {
                return;
            }

            Length = length;
            _applied = length;
            StrokeUndo?.RevertRecording();
            if (length >= 0.5f * context.Field.VoxelSize)
            {
                ApplyOp(context, CreateOp(context, _profile, length), Anchor);
            }
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            if (e.type != EventType.Repaint)
            {
                return;
            }

            float radius = Brush.Size;
            if (!InStroke)
            {
                if (HasCursorHit)
                {
                    float3 preview = SweepDirection(CursorHit.Normal, ViewDirection);
                    using (new Handles.DrawingScope(s_PathColor))
                    {
                        Handles.DrawDottedLine(CursorHit.Position, CursorHit.Position + preview * (radius * 2f), 4f);
                    }
                }

                return;
            }

            float3 end = Anchor + Direction * Length;
            using (new Handles.DrawingScope(s_PathColor))
            {
                Handles.DrawLine(Anchor, end, 2f);
                Handles.DrawWireDisc(Anchor, Direction, radius, 2f);
                Handles.DrawWireDisc(end, Direction, radius * math.lerp(TipFraction, 1f, math.saturate(BrushMath.EvaluateFalloff(_profile, 1f))), 1.5f);
                Handles.Label(end, $"  {Length:F1} m");
            }
        }

        /// <summary>Tip radius fraction used for the preview.</summary>
        protected abstract float TipFraction { get; }
    }
}
