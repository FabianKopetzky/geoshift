using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Undercut (T-10, ST-06): click a wall and drag to carve horizontally into it, along the reversed wall normal, for
    /// overhangs and ledges. The drag distance sets the depth, the brush size the opening radius; the brush falloff
    /// narrows the carve towards the back, and an optional lip keeps a rim of rock at the top of the opening.
    /// </summary>
    [EditorTool("Undercut")]
    public sealed class UndercutTool : SweepTool
    {
        /// <inheritdoc/>
        protected override string UndoName => "Undercut Terrain";

        /// <inheritdoc/>
        protected override float TipFraction => BrushSession.instance.Sculpt.UndercutTip;

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Undercut", false, 25)]
        public static void Select() => ToolManager.SetActiveTool<UndercutTool>();

        /// <inheritdoc/>
        protected override float3 SweepDirection(float3 normal, float3 viewDirection) => SweptOp.UndercutDirection(normal, viewDirection);

        /// <inheritdoc/>
        protected override SweptOp CreateOp(AuthoringContext context, in BrushShape profile, float length)
        {
            SculptSettings s = BrushSession.instance.Sculpt;
            return SweptOp.Undercut(Anchor, AnchorNormal, length, Brush.Size, profile, s.UndercutTip, s.UndercutLip, s.Blend,
                context.Field.VoxelSize, Direction);
        }
    }
}
