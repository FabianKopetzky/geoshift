using LowPolyWorldbuilder.Terrain.Fields.Ops;
using UnityEditor;
using UnityEditor.EditorTools;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>Raise / Lower (ST-01): adds terrain, or removes it with Ctrl held or Invert on.</summary>
    [EditorTool("Raise / Lower")]
    public sealed class RaiseLowerTool : SculptTool
    {
        /// <inheritdoc/>
        protected override BrushOpMode Mode => BrushOpMode.Raise;

        /// <inheritdoc/>
        protected override string UndoName => "Raise / Lower Terrain";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Raise or Lower", false, 20)]
        public static void Select() => ToolManager.SetActiveTool<RaiseLowerTool>();
    }
}
