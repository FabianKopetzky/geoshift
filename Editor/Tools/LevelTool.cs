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
    /// Level (T-10, ST-04): brings the terrain under the brush to an absolute height (<see cref="HeightOp"/>), typed in
    /// the overlay or picked with the eyedropper (overlay button, then click the terrain). Optionally limits how far the
    /// surface moves down or up per stroke position (DECISIONS T10-2).
    /// </summary>
    [EditorTool("Level")]
    public sealed class LevelTool : SculptTool
    {
        private static readonly Color s_TargetColor = new Color(1f, 0.75f, 0.3f, 1f);

        /// <inheritdoc/>
        protected override string UndoName => "Level Terrain";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Level", false, 23)]
        public static void Select() => ToolManager.SetActiveTool<LevelTool>();

        /// <summary>Creates the level op for a placed brush with the current settings.</summary>
        public static HeightOp CreateOp(in BrushShape shape, float strength, float voxelSize)
        {
            SculptSettings s = BrushSession.instance.Sculpt;
            return HeightOp.Create(shape, s.LevelHeight, s.LevelMode, math.abs(strength), voxelSize,
                s.LevelLimit ? s.LevelMaxCut : 0f, s.LevelLimit ? s.LevelMaxFill : 0f);
        }

        /// <inheritdoc/>
        public override void OnWillBeDeactivated()
        {
            BrushSession.instance.EyedropperArmed = false;
            base.OnWillBeDeactivated();
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            if (Brush.SmoothHeld)
            {
                base.Dab(context, shape, dab, strength);
                return;
            }

            ApplyOp(context, CreateOp(shape, strength, context.Field.VoxelSize), dab.Position);
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            BrushSession session = BrushSession.instance;
            if (session.EyedropperArmed && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                session.EyedropperArmed = false;
                e.Use();
                return;
            }

            if (session.EyedropperArmed && e.type == EventType.MouseDown && e.button == 0 && !e.alt && context != null)
            {
                if (Pick(context, HandleUtility.GUIPointToWorldRay(e.mousePosition), out FieldHit hit))
                {
                    session.Sculpt.LevelHeight = hit.Position.y;
                    session.EyedropperArmed = false;
                    session.NotifyChanged();
                }

                e.Use();
                return;
            }

            if (e.type != EventType.Repaint || !HasCursorHit)
            {
                return;
            }

            // Target height as a disc under the cursor.
            float3 p = CursorHit.Position;
            p.y = session.Sculpt.LevelHeight;
            float radius = Brush.Size;
            using (new Handles.DrawingScope(new Color(s_TargetColor.r, s_TargetColor.g, s_TargetColor.b, 0.12f)))
            {
                Handles.DrawSolidDisc(p, Vector3.up, radius);
            }

            using (new Handles.DrawingScope(session.EyedropperArmed ? Color.white : s_TargetColor))
            {
                Handles.DrawWireDisc(p, Vector3.up, radius, 2f);
                Handles.DrawDottedLine(CursorHit.Position, p, 3f);
                if (session.EyedropperArmed)
                {
                    Handles.Label(CursorHit.Position, $"  pick height {CursorHit.Position.y:F2} m");
                }
            }
        }
    }
}
