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
    /// Flatten (T-10, ST-03): the first click sets a plane through the hit point, along the surface normal or
    /// horizontal; dabs then move the terrain under the brush onto it (<see cref="PlaneOp"/>), cutting, filling or both.
    /// The plane persists across strokes and is shown with a height arrow and a rotation handle; PageUp and PageDown move
    /// it by one voxel, also during a stroke. Escape or <see cref="ClearPlane"/> releases it, so the next click sets a
    /// new one (DECISIONS T10-1).
    /// </summary>
    [EditorTool("Flatten")]
    public sealed class FlattenTool : SculptTool
    {
        private static readonly Color s_PlaneColor = new Color(0.4f, 0.9f, 1f, 1f);

        /// <summary>True once a plane is set.</summary>
        public bool HasPlane { get; private set; }

        /// <summary>A point on the plane (metres).</summary>
        public float3 PlanePoint { get; private set; }

        /// <summary>Unit plane normal.</summary>
        public float3 PlaneNormal { get; private set; } = new float3(0f, 1f, 0f);

        /// <inheritdoc/>
        protected override string UndoName => "Flatten Terrain";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Flatten", false, 22)]
        public static void Select() => ToolManager.SetActiveTool<FlattenTool>();

        /// <summary>Sets the plane (as a first click would).</summary>
        public void SetPlane(float3 point, float3 normal)
        {
            PlanePoint = point;
            PlaneNormal = math.normalizesafe(normal, new float3(0f, 1f, 0f));
            HasPlane = true;
            SceneView.RepaintAll();
        }

        /// <summary>Releases the plane; the next click sets a new one.</summary>
        public void ClearPlane()
        {
            HasPlane = false;
            SceneView.RepaintAll();
        }

        /// <summary>Moves the plane along its normal.</summary>
        public void NudgePlane(float metres)
        {
            if (HasPlane)
            {
                PlanePoint += PlaneNormal * metres;
                SceneView.RepaintAll();
            }
        }

        /// <inheritdoc/>
        public override void OnActivated()
        {
            base.OnActivated();
            HasPlane = false;
        }

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            base.StrokeBegin(context);
            if (!HasPlane)
            {
                bool horizontal = BrushSession.instance.Sculpt.FlattenHorizontal;
                SetPlane(CursorHit.Position, horizontal ? new float3(0f, 1f, 0f) : CursorHit.Normal);
            }
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            if (Brush.SmoothHeld || !HasPlane)
            {
                base.Dab(context, shape, dab, strength);
                return;
            }

            // Centre the brush on the plane, so a plane moved away from the surface still gets reached.
            BrushShape placed = shape;
            placed.Center -= PlaneNormal * math.dot(shape.Center - PlanePoint, PlaneNormal);
            PlaneOp op = PlaneOp.Create(placed, PlanePoint, PlaneNormal, BrushSession.instance.Sculpt.FlattenMode, math.abs(strength), context.Field.VoxelSize);
            ApplyOp(context, op, dab.Position);
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            if (!HasPlane || context == null)
            {
                return;
            }

            float step = context.Field.VoxelSize;
            if (e.type == EventType.KeyDown)
            {
                switch (e.keyCode)
                {
                    case KeyCode.Escape:
                        ClearPlane();
                        e.Use();
                        return;
                    case KeyCode.PageUp:
                        NudgePlane(step);
                        e.Use();
                        return;
                    case KeyCode.PageDown:
                        NudgePlane(-step);
                        e.Use();
                        return;
                }
            }

            Vector3 point = PlanePoint;
            Quaternion rotation = Quaternion.FromToRotation(Vector3.up, PlaneNormal);
            float size = HandleUtility.GetHandleSize(point);
            float radius = math.max(Brush.Size * 1.5f, size);

            if (e.type == EventType.Repaint)
            {
                using (new Handles.DrawingScope(new Color(s_PlaneColor.r, s_PlaneColor.g, s_PlaneColor.b, 0.08f)))
                {
                    Handles.DrawSolidDisc(point, PlaneNormal, radius);
                }

                using (new Handles.DrawingScope(s_PlaneColor))
                {
                    Handles.DrawWireDisc(point, PlaneNormal, radius, 2f);
                    Handles.DrawWireDisc(point, PlaneNormal, radius * 0.5f, 1f);
                }
            }

            if (InStroke)
            {
                return;
            }

            using (new Handles.DrawingScope(s_PlaneColor))
            {
                EditorGUI.BeginChangeCheck();
                Vector3 moved = Handles.Slider(point, rotation * Vector3.up, size * 0.9f, Handles.ArrowHandleCap, 0f);
                if (EditorGUI.EndChangeCheck())
                {
                    PlanePoint = moved;
                }

                EditorGUI.BeginChangeCheck();
                Quaternion turned = Handles.Disc(rotation, point, rotation * Vector3.right, size * 0.6f, false, 0f);
                turned = Handles.Disc(turned, point, turned * Vector3.forward, size * 0.6f, false, 0f);
                if (EditorGUI.EndChangeCheck())
                {
                    PlaneNormal = math.normalizesafe((float3)(turned * Vector3.up), new float3(0f, 1f, 0f));
                }
            }
        }
    }
}
