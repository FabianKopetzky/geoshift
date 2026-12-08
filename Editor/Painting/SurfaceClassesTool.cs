using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// Surface Classes (T-15, MP-23): place a box around a cave or region (click a surface to centre it, drag the
    /// handles to size it; it starts from the cutaway box when that is on), then press Enter or <b>Apply</b> in the brush
    /// overlay: floors, walls and ceilings in the box get their materials by normal angle, as one undo step.
    /// </summary>
    [EditorTool("Surface Classes")]
    public sealed class SurfaceClassesTool : WorldTool
    {
        private readonly YawBoxHandle _box = new YawBoxHandle();

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Paint/Surface Classes", false, 47)]
        public static void Select() => ToolManager.SetActiveTool<SurfaceClassesTool>();

        /// <inheritdoc/>
        public override void OnActivated()
        {
            base.OnActivated();
            PlaceBoxIfNeeded();
        }

        /// <summary>Starts the box from the cutaway box when that is on, else around the scene view pivot if not yet placed.</summary>
        public static void PlaceBoxIfNeeded()
        {
            PaintSettings paint = BrushSession.instance.Paint;
            if (SectionViewController.instance.Mode == SectionMode.Box)
            {
                UseCutawayBox();
            }
            else if (paint.ClassBoxSize == Vector3.zero)
            {
                SceneView view = SceneView.lastActiveSceneView;
                paint.ClassBoxCenter = view != null ? view.pivot : Vector3.zero;
                paint.ClassBoxSize = SectionViewController.DefaultBoxSize;
                BrushSession.instance.NotifyChanged();
            }
        }

        /// <summary>Copies the cutaway box into the Surface Classes box.</summary>
        public static void UseCutawayBox()
        {
            PaintSettings paint = BrushSession.instance.Paint;
            SectionViewController section = SectionViewController.instance;
            paint.ClassBoxCenter = section.BoxCenter;
            paint.ClassBoxSize = section.BoxSize;
            paint.ClassBoxYaw = section.BoxYaw;
            BrushSession.instance.NotifyChanged();
            SceneView.RepaintAll();
        }

        /// <summary>Applies Surface Classes with the current settings to a world as one undo step.</summary>
        public static FieldOpResult Apply(AuthoringContext context)
        {
            PaintSettings paint = BrushSession.instance.Paint;
            if (context == null || context.IsBusy)
            {
                paint.SurfaceClassesStatus = context == null ? "Open a world scene first." : "The world is busy (a fill is running).";
                return default;
            }

            PaintOp op = paint.SurfaceClassesOp(context.Field.VoxelSize);
            FieldUndoStack undo = SculptTool.UndoStackOf(context);
            FieldOpResult result;
            using (var scope = new NativeScope("SurfaceClasses"))
            using (var runner = new PaintRunner(scope))
            {
                undo.BeginRecording();
                result = runner.Apply(context.Field, op, context.Extent, undo);
                undo.EndRecording("Surface Classes");
            }

            paint.SurfaceClassesStatus = result.BricksWritten > 0
                ? $"Applied: {result.BricksWritten:N0} bricks in {result.Milliseconds:F0} ms."
                : "No surface in the box.";
            if (result.BricksWritten > 0 && !EditorApplication.isPlaying)
            {
                WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
                if (world != null)
                {
                    EditorSceneManager.MarkSceneDirty(world.gameObject.scene);
                }
            }

            SceneView.RepaintAll();
            return result;
        }

        /// <summary>Applies Surface Classes to the open world (overlay button).</summary>
        public static void ApplyToOpenWorld() => Apply(FindContext());

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            PaintSettings paint = BrushSession.instance.Paint;
            Vector3 center = paint.ClassBoxCenter;
            Vector3 size = paint.ClassBoxSize;
            float yaw = paint.ClassBoxYaw;
            if (_box.Draw(ref center, ref size, ref yaw, new Color(0.3f, 0.9f, 1f)))
            {
                paint.ClassBoxCenter = center;
                paint.ClassBoxSize = size;
                paint.ClassBoxYaw = yaw;
                BrushSession.instance.NotifyChanged();
            }

            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
            {
                Apply(context);
                e.Use();
                return;
            }

            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && context != null)
            {
                if (Pick(context, HandleUtility.GUIPointToWorldRay(e.mousePosition), out FieldHit hit))
                {
                    paint.ClassBoxCenter = hit.Position;
                    BrushSession.instance.NotifyChanged();
                }

                e.Use();
            }
        }
    }
}
