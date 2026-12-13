using System.Diagnostics;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.SceneManagement;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Base of the sculpt tools (T-09, T-10): by default every dab becomes a <see cref="BrushOp"/>; derived tools
    /// override <see cref="Dab"/> or the drag hooks and run their own <see cref="IFieldOp"/> through <see cref="ApplyOp{TOp}"/>.
    /// A stroke is one undo step in the world's <see cref="FieldUndoStack"/>. Holding Shift smooths with any brush sculpt
    /// tool (BR-08). The tool remeshes right after its dabs and measures the time from a dab to its visible result for the
    /// overlay.
    /// </summary>
    public abstract class SculptTool : WorldTool
    {
        private FieldOpRunner _runner;
        private PaintRunner _paintRunner;
        private FieldUndoStack _undo;
        private long _waitingSince;
        private long _meshedAtDab;
        private bool _waiting;
        private AuthoringContext _waitingContext;

        /// <summary>What a default dab does without modifiers.</summary>
        protected virtual BrushOpMode Mode => BrushOpMode.Raise;

        /// <summary>Name of the undo step of a stroke.</summary>
        protected abstract string UndoName { get; }

        /// <summary>The undo stack recording the current stroke, or null outside a stroke.</summary>
        protected FieldUndoStack StrokeUndo => _undo;

        /// <summary>The undo stack of a world, created on first use.</summary>
        public static FieldUndoStack UndoStackOf(AuthoringContext context) => FieldUndoStack.Of(context);

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            _runner ??= new FieldOpRunner(Scope);
            _undo = UndoStackOf(context);
            _undo.BeginRecording();
            BrushSession.instance.Timings.StrokeMaxVisibleMs = 0.0;
            BrushSession.instance.Timings.StrokeDabs = 0;
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            SculptSettings settings = BrushSession.instance.Sculpt;
            BrushOpMode mode = Brush.SmoothHeld ? BrushOpMode.Smooth : Mode;
            if (mode == BrushOpMode.Raise && strength < 0f)
            {
                mode = BrushOpMode.Lower;
            }
            else if (mode == BrushOpMode.Lower && strength < 0f)
            {
                mode = BrushOpMode.Raise;
            }

            BrushOp op = BrushOp.Create(shape, mode, math.abs(strength), context.Field.VoxelSize, settings.Blend, settings.Direction, settings.PreserveVolume);
            ApplyOp(context, op);
        }

        /// <summary>
        /// Applies an op to the world inside its extent, records it in the stroke's undo step and updates the overlay
        /// timings.
        /// </summary>
        /// <param name="context">The world being edited.</param>
        /// <param name="op">The op.</param>
        /// <param name="materialSource">
        /// Surface point whose material new terrain far from other solid voxels takes (<see cref="FieldOpSettings.AtSurface"/>),
        /// or null for the default material.
        /// </param>
        protected FieldOpResult ApplyOp<TOp>(AuthoringContext context, TOp op, float3? materialSource = null) where TOp : unmanaged, IFieldOp =>
            ApplyOp(context, op, materialSource, _undo);

        /// <summary>
        /// Like <see cref="ApplyOp{TOp}(AuthoringContext, TOp, float3?)"/> but records into <paramref name="recorder"/>: for work
        /// that spans several frames outside a stroke (T-38: erosion runs).
        /// </summary>
        protected FieldOpResult ApplyOp<TOp>(AuthoringContext context, TOp op, float3? materialSource, FieldUndoStack recorder) where TOp : unmanaged, IFieldOp
        {
            _runner ??= new FieldOpRunner(Scope);
            FieldOpSettings settings = materialSource.HasValue ? FieldOpSettings.AtSurface(context.Field, materialSource.Value) : FieldOpSettings.Default;
            PaintSettings paint = BrushSession.instance.Paint;
            if (paint.SculptWithActiveMaterial)
            {
                settings.MaterialOverride = paint.ActiveMaterial; // ST-17: the active material override (T-14)
            }

            FieldOpResult result = _runner.Apply(context.Field, op, context.Extent, settings, recorder);
            RecordTiming(context, result);
            return result;
        }

        /// <summary>Applies a material paint dab (T-14) inside the extent and records it in the stroke's undo step.</summary>
        protected FieldOpResult ApplyPaint(AuthoringContext context, in PaintOp op)
        {
            _paintRunner ??= new PaintRunner(Scope);
            FieldOpResult result = _paintRunner.Apply(context.Field, op, context.Extent, _undo);
            RecordTiming(context, result);
            return result;
        }

        private void RecordTiming(AuthoringContext context, in FieldOpResult result)
        {
            ref SculptTimings timings = ref BrushSession.instance.Timings;
            timings.LastOpMs = result.Milliseconds;
            timings.LastBricksWritten = result.BricksWritten;
            if (result.BricksWritten > 0 && !_waiting)
            {
                _waiting = true;
                _waitingContext = context;
                _waitingSince = Stopwatch.GetTimestamp() - (long)(result.Milliseconds * Stopwatch.Frequency / 1000.0);
                _meshedAtDab = context.MeshView.TotalSectionsMeshed;
            }
        }

        /// <summary>
        /// Applies one op outside a stroke as its own undo step (T-11: committing a previewed cave), remeshes and marks
        /// the scene dirty.
        /// </summary>
        /// <returns>True if the op changed the terrain.</returns>
        protected bool ApplyAsUndoStep<TOp>(AuthoringContext context, TOp op, float3? materialSource = null) where TOp : unmanaged, IFieldOp
        {
            _undo = UndoStackOf(context);
            _undo.BeginRecording();
            FieldOpResult result = ApplyOp(context, op, materialSource);
            FinishUndo();
            AfterDabs(context);
            return result.BricksWritten > 0;
        }

        /// <inheritdoc/>
        protected override void AfterDabs(AuthoringContext context)
        {
            // Remesh now instead of waiting for the next editor update: the result shows in this frame.
            SceneView view = SceneView.lastActiveSceneView;
            context.Update(view != null && view.camera != null ? (float3)view.camera.transform.position : CursorHit.Position);
            CheckVisible();
            SceneView.RepaintAll();
        }

        /// <inheritdoc/>
        protected override void StrokeEnd(AuthoringContext context) => FinishUndo();

        private void FinishUndo()
        {
            EndRecording(_undo, UndoName);
            _undo = null;
        }

        /// <summary>Ends a recording started with <see cref="FieldUndoStack.BeginRecording"/> as one undo step and marks the scene dirty.</summary>
        /// <returns>True if the step changed anything.</returns>
        protected static bool EndRecording(FieldUndoStack stack, string name)
        {
            if (stack == null || !stack.EndRecording(name))
            {
                return false;
            }

            WorldAuthoring world = UnityEngine.Object.FindAnyObjectByType<WorldAuthoring>();
            if (world != null && !EditorApplication.isPlaying)
            {
                EditorSceneManager.MarkSceneDirty(world.gameObject.scene);
            }

            return true;
        }

        /// <inheritdoc/>
        public override void OnActivated()
        {
            base.OnActivated();
            EditorApplication.update += CheckVisible;
        }

        /// <inheritdoc/>
        public override void OnWillBeDeactivated()
        {
            base.OnWillBeDeactivated();
            EditorApplication.update -= CheckVisible;
        }

        /// <inheritdoc/>
        protected override void OnDisable()
        {
            EditorApplication.update -= CheckVisible;
            base.OnDisable();
            _runner?.Dispose();
            _runner = null;
            _paintRunner?.Dispose();
            _paintRunner = null;
        }

        private void CheckVisible()
        {
            if (!_waiting || _waitingContext == null)
            {
                return;
            }

            FieldMeshViewState(out long meshed, out int pending);
            if (meshed <= _meshedAtDab || pending > 0)
            {
                return;
            }

            double ms = (Stopwatch.GetTimestamp() - _waitingSince) * 1000.0 / Stopwatch.Frequency;
            ref SculptTimings timings = ref BrushSession.instance.Timings;
            timings.LastVisibleMs = ms;
            timings.StrokeMaxVisibleMs = math.max(timings.StrokeMaxVisibleMs, ms);
            timings.StrokeDabs++;
            _waiting = false;
        }

        private void FieldMeshViewState(out long meshed, out int pending)
        {
            try
            {
                meshed = _waitingContext.MeshView.TotalSectionsMeshed;
                pending = _waitingContext.MeshView.PendingCount;
            }
            catch (System.ObjectDisposedException)
            {
                _waiting = false;
                meshed = long.MaxValue;
                pending = 0;
            }
        }
    }
}
