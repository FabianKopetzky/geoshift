using LowPolyWorldbuilder.Terrain.Fields.Ops;
using UnityEditor;
using UnityEditor.EditorTools;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>Smooth (ST-02): relaxes the surface in 3D, optionally keeping the volume.</summary>
    [EditorTool("Smooth")]
    public sealed class SmoothTool : SculptTool
    {
        /// <inheritdoc/>
        protected override BrushOpMode Mode => BrushOpMode.Smooth;

        /// <inheritdoc/>
        protected override string UndoName => "Smooth Terrain";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Smooth", false, 21)]
        public static void Select() => ToolManager.SetActiveTool<SmoothTool>();
    }
}
