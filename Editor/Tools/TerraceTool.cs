using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Terrace (T-38, ST-09): paint over a slope to turn it into stepped shelves at a fixed height interval
    /// (<see cref="TerraceOp"/>). Interval, shelf offset and riser share are in the overlay.
    /// </summary>
    [EditorTool("Terrace")]
    public sealed class TerraceTool : SculptTool
    {
        /// <inheritdoc/>
        protected override string UndoName => "Terrace Terrain";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Terrace", false, 30)]
        public static void Select() => ToolManager.SetActiveTool<TerraceTool>();

        /// <summary>Creates the op for a placed brush with the current settings.</summary>
        public static TerraceOp CreateOp(in BrushShape shape, float strength, float voxelSize)
        {
            TerraformSettings s = BrushSession.instance.Terraform;
            return TerraceOp.Create(shape, s.TerraceInterval, s.TerraceOffset, s.TerraceSlope, math.abs(strength), voxelSize);
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            if (Brush.SmoothHeld)
            {
                base.Dab(context, shape, dab, strength);
                return;
            }

            ApplyOp(context, CreateOp(shape, strength, context.Field.VoxelSize));
        }
    }
}
