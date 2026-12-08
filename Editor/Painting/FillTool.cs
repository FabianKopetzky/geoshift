using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// Fill (MP-12): click a surface to flood-fill the connected surface with the active material, limited by the normal
    /// angle, the clicked material and a distance (fill settings in the brush overlay). Runs asynchronously
    /// (<see cref="FillTask"/>); one undo step. Ctrl-click fills with the base material.
    /// </summary>
    [EditorTool("Fill Material")]
    public sealed class FillTool : WorldTool
    {
        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Paint/Fill Material", false, 45)]
        public static void Select() => ToolManager.SetActiveTool<FillTool>();

        /// <summary>The paint op a fill uses: Paint with the active material (or Erase), opacity from the brush strength.</summary>
        public static PaintOp CreateFillOp(AuthoringContext context, bool erase)
        {
            PaintSettings settings = BrushSession.instance.Paint;
            byte material = erase ? (byte)context.Asset.BaseMaterial : (byte)settings.ActiveMaterial;
            var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Extents = new float3(1f) };
            return PaintOp.Create(shape, erase ? PaintMode.Erase : PaintMode.Paint, material, Brush.Strength, context.Field.VoxelSize);
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            if (context == null || e.type != EventType.MouseDown || e.button != 0 || e.alt)
            {
                return;
            }

            e.Use();
            FillTask task = FillTask.Of(context);
            if (context.IsBusy || task.IsRunning)
            {
                view.ShowNotification(new GUIContent("A fill is running."), 1.5);
                return;
            }

            if (!Pick(context, HandleUtility.GUIPointToWorldRay(e.mousePosition), out FieldHit hit))
            {
                return;
            }

            if (!task.Start(hit.Position, BrushSession.instance.Paint.Fill, CreateFillOp(context, EditorGUI.actionKey)))
            {
                view.ShowNotification(new GUIContent(task.Status), 1.5);
            }
        }
    }

    /// <summary>
    /// Eyedropper (MP-10): click a surface to make its dominant material the active material, then returns to the
    /// previous tool.
    /// </summary>
    [EditorTool("Material Eyedropper")]
    public sealed class EyedropperTool : WorldTool
    {
        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Paint/Eyedropper", false, 46)]
        public static void Select() => ToolManager.SetActiveTool<EyedropperTool>();

        /// <summary>Material at a world position, or -1 if no surface is there.</summary>
        public static int MaterialAt(TerrainField field, float3 position)
        {
            return PaintRunner.FindSurfaceVoxel(field, position, out _, out _, out byte material) ? material : -1;
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            if (context == null || e.type != EventType.MouseDown || e.button != 0 || e.alt)
            {
                return;
            }

            e.Use();
            if (!Pick(context, HandleUtility.GUIPointToWorldRay(e.mousePosition), out FieldHit hit))
            {
                return;
            }

            int material = MaterialAt(context.Field, hit.Position);
            if (material < 0)
            {
                return;
            }

            BrushSession.instance.Paint.ActiveMaterial = material;
            BrushSession.instance.NotifyChanged();
            string name = context.Palette.Palette != null && material < context.Palette.Palette.Count ? context.Palette.Palette[material].Name : "#" + material;
            view.ShowNotification(new GUIContent("Active material: " + name), 1.0);
            ToolManager.RestorePreviousPersistentTool();
        }
    }
}
