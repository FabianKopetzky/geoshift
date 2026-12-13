using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Roughen (T-38, ST-11): adds or subtracts procedural noise (Perlin, ridged or Voronoi) with a scale and an amplitude
    /// (<see cref="RoughenOp"/>). Ctrl swaps raise and lower when the direction is not "Both".
    /// </summary>
    [EditorTool("Roughen")]
    public sealed class RoughenTool : SculptTool
    {
        /// <inheritdoc/>
        protected override string UndoName => "Roughen Terrain";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Roughen", false, 33)]
        public static void Select() => ToolManager.SetActiveTool<RoughenTool>();

        /// <summary>Creates the op for a placed brush with the current settings; a negative strength swaps raise and lower.</summary>
        public static RoughenOp CreateOp(in BrushShape shape, float strength, float voxelSize)
        {
            TerraformSettings s = BrushSession.instance.Terraform;
            RoughenDirection direction = s.RoughenDirection;
            if (strength < 0f && direction != RoughenDirection.Both)
            {
                direction = direction == RoughenDirection.Raise ? RoughenDirection.Lower : RoughenDirection.Raise;
            }

            return RoughenOp.Create(shape, s.RoughenKind, direction, s.RoughenScale, s.RoughenAmplitude, math.abs(strength), (uint)s.RoughenSeed, voxelSize);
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
