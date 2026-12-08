using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// Base of the brush paint tools (T-14, MP-10): every dab becomes a <see cref="PaintOp"/> applied by
    /// <see cref="PaintRunner"/>, filtered by the surface filter of <see cref="PaintSettings"/>. Strength is the opacity,
    /// the brush falloff the hardness. A stroke is one undo step. Shift held relaxes blends (Smooth); Ctrl held inverts
    /// (Paint erases, Replace swaps its materials, Tint clears).
    /// </summary>
    public abstract class PaintTool : SculptTool
    {
        /// <summary>What a dab does without modifiers.</summary>
        protected abstract PaintMode PaintMode { get; }

        /// <summary>The op a dab of this tool applies (exposed for tests and previews).</summary>
        public PaintOp CreateOp(AuthoringContext context, in BrushShape shape, float strength, float3 viewPosition, float3 viewDirection, bool orthographic,
            bool smoothHeld = false)
        {
            PaintSettings settings = BrushSession.instance.Paint;
            PaintMode mode = smoothHeld ? PaintMode.Smooth : PaintMode;
            bool invert = strength < 0f;
            byte material = (byte)settings.ActiveMaterial;
            byte from = (byte)settings.ReplaceFrom;
            if (mode == PaintMode.Paint && invert)
            {
                mode = PaintMode.Erase;
            }

            if (mode == PaintMode.Replace && invert)
            {
                (material, from) = (from, material);
            }

            if (mode == PaintMode.Erase)
            {
                material = (byte)context.Asset.BaseMaterial;
            }

            PaintOp op = PaintOp.Create(shape, mode, material, math.abs(strength), context.Field.VoxelSize);
            op.ReplaceFrom = from;
            op.Tint = invert ? (byte)0 : settings.TintCode;
            op.SetView(viewPosition, viewDirection, orthographic);
            op.Filter = settings.Filter;
            if (settings.Filter == SurfaceFilter.ByNormal)
            {
                op.SetNormalFilter(settings.NormalFilterVector(viewDirection), settings.NormalAngle);
            }

            return op;
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            SceneView view = SceneView.lastActiveSceneView;
            UnityEngine.Camera camera = view != null ? view.camera : null;
            float3 position = camera != null ? (float3)camera.transform.position : dab.Position + dab.Normal * 50f;
            float3 forward = camera != null ? (float3)camera.transform.forward : -dab.Normal;
            ApplyPaint(context, CreateOp(context, shape, strength, position, forward, camera != null && camera.orthographic, Brush.SmoothHeld));
        }
    }

    /// <summary>Paint (MP-10): blends the active material in; Ctrl held erases to the base material.</summary>
    [EditorTool("Paint Material")]
    public sealed class MaterialPaintTool : PaintTool
    {
        /// <inheritdoc/>
        protected override PaintMode PaintMode => PaintMode.Paint;

        /// <inheritdoc/>
        protected override string UndoName => "Paint Material";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Paint/Paint Material", false, 40)]
        public static void Select() => ToolManager.SetActiveTool<MaterialPaintTool>();
    }

    /// <summary>Erase (MP-10): paints the world's base material back and clears the tint.</summary>
    [EditorTool("Erase Material")]
    public sealed class EraseMaterialTool : PaintTool
    {
        /// <inheritdoc/>
        protected override PaintMode PaintMode => PaintMode.Erase;

        /// <inheritdoc/>
        protected override string UndoName => "Erase Material";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Paint/Erase Material", false, 41)]
        public static void Select() => ToolManager.SetActiveTool<EraseMaterialTool>();
    }

    /// <summary>Replace (MP-10): changes the "from" material into the active material, only where it exists.</summary>
    [EditorTool("Replace Material")]
    public sealed class ReplaceMaterialTool : PaintTool
    {
        /// <inheritdoc/>
        protected override PaintMode PaintMode => PaintMode.Replace;

        /// <inheritdoc/>
        protected override string UndoName => "Replace Material";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Paint/Replace Material", false, 42)]
        public static void Select() => ToolManager.SetActiveTool<ReplaceMaterialTool>();
    }

    /// <summary>Smooth (MP-10): relaxes material blends.</summary>
    [EditorTool("Smooth Materials")]
    public sealed class SmoothMaterialTool : PaintTool
    {
        /// <inheritdoc/>
        protected override PaintMode PaintMode => PaintMode.Smooth;

        /// <inheritdoc/>
        protected override string UndoName => "Smooth Materials";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Paint/Smooth Materials", false, 43)]
        public static void Select() => ToolManager.SetActiveTool<SmoothMaterialTool>();
    }

    /// <summary>Tint paint (MP-04): moves the tint towards the chosen hue and brightness; Ctrl held clears it.</summary>
    [EditorTool("Tint Paint")]
    public sealed class TintPaintTool : PaintTool
    {
        /// <inheritdoc/>
        protected override PaintMode PaintMode => PaintMode.Tint;

        /// <inheritdoc/>
        protected override string UndoName => "Tint Paint";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Paint/Tint Paint", false, 44)]
        public static void Select() => ToolManager.SetActiveTool<TintPaintTool>();
    }
}
