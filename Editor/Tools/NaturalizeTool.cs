using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Naturalize (T-38, ST-10): adds small fractal detail so a sculpt looks less like a computer-generated blob. The
    /// amplitude is at most half a voxel (<see cref="RoughenOp.Naturalize"/>).
    /// </summary>
    [EditorTool("Naturalize")]
    public sealed class NaturalizeTool : SculptTool
    {
        /// <inheritdoc/>
        protected override string UndoName => "Naturalize Terrain";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Naturalize", false, 32)]
        public static void Select() => ToolManager.SetActiveTool<NaturalizeTool>();

        /// <summary>Creates the op for a placed brush with the current settings.</summary>
        public static RoughenOp CreateOp(in BrushShape shape, float strength, float voxelSize)
        {
            TerraformSettings s = BrushSession.instance.Terraform;
            return RoughenOp.Naturalize(shape, s.NaturalizeScale, s.NaturalizeAmplitude, math.abs(strength), (uint)s.NaturalizeSeed, voxelSize);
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
