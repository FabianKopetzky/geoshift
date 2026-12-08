using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Extrude (T-10, ST-05): drag from the surface to pull terrain along the surface normal, towards the camera or along
    /// a world axis, for ridges, ledges and overhangs. The drag distance sets the length; the brush size is the radius and
    /// the brush falloff shapes the profile towards the tip. Ctrl (invert) pushes the shape into the terrain instead.
    /// </summary>
    [EditorTool("Extrude")]
    public sealed class ExtrudeTool : SweepTool
    {
        private bool _carve;

        /// <inheritdoc/>
        protected override string UndoName => "Extrude Terrain";

        /// <inheritdoc/>
        protected override float TipFraction => BrushSession.instance.Sculpt.ExtrudeTip;

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Extrude", false, 24)]
        public static void Select() => ToolManager.SetActiveTool<ExtrudeTool>();

        /// <summary>Unit extrude direction for a surface normal, a view direction and a direction setting.</summary>
        public static float3 DirectionFor(ExtrudeDirection mode, float3 normal, float3 viewDirection)
        {
            switch (mode)
            {
                case ExtrudeDirection.View:
                    return math.normalizesafe(-viewDirection, normal);
                case ExtrudeDirection.AxisX:
                    return new float3(normal.x < 0f ? -1f : 1f, 0f, 0f);
                case ExtrudeDirection.AxisY:
                    return new float3(0f, normal.y < 0f ? -1f : 1f, 0f);
                case ExtrudeDirection.AxisZ:
                    return new float3(0f, 0f, normal.z < 0f ? -1f : 1f);
                default:
                    return math.normalizesafe(normal, new float3(0f, 1f, 0f));
            }
        }

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            _carve = Brush.EffectiveInvert;
            base.StrokeBegin(context);
        }

        /// <inheritdoc/>
        protected override float3 SweepDirection(float3 normal, float3 viewDirection)
        {
            float3 d = DirectionFor(BrushSession.instance.Sculpt.ExtrudeDirection, normal, viewDirection);
            return InStroke && _carve ? -d : d;
        }

        /// <inheritdoc/>
        protected override SweptOp CreateOp(AuthoringContext context, in BrushShape profile, float length)
        {
            SculptSettings s = BrushSession.instance.Sculpt;
            if (_carve)
            {
                // Push in: the path runs into the terrain from the surface point.
                return SweptOp.Create(Anchor, Anchor + Direction * length, Brush.Size, profile, s.ExtrudeTip, SweptOpMode.Subtract, s.Blend,
                    context.Field.VoxelSize);
            }

            return SweptOp.Extrude(Anchor, Direction, length, Brush.Size, profile, s.ExtrudeTip, s.Blend, context.Field.VoxelSize);
        }
    }
}
