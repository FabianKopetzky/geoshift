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
    /// Base of the brush sculpt tools (T-09): every dab becomes a <see cref="BrushOp"/> applied through
    /// <see cref="FieldOpRunner"/>; a stroke is one undo step in the world's <see cref="FieldUndoStack"/>. Holding Shift
    /// smooths with any sculpt tool (BR-08). The tool remeshes right after its dabs and measures the time from a dab to
    /// its visible result for the overlay.
    /// </summary>
    public abstract class SculptTool : WorldTool
    {
        private FieldOpRunner _runner;
        private FieldUndoStack _undo;
        private long _waitingSince;
        private long _meshedAtDab;
        private bool _waiting;
        private AuthoringContext _waitingContext;

        /// <summary>What a dab does without modifiers.</summary>
        protected abstract BrushOpMode Mode { get; }

        /// <summary>Name of the undo step of a stroke.</summary>
        protected abstract string UndoName { get; }

        /// <summary>The undo stack of a world, created on first use.</summary>
        public static FieldUndoStack UndoStackOf(AuthoringContext context) => context.GetOrCreateService(c => new FieldUndoStack(c.Field));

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
            FieldOpResult result = _runner.Apply(context.Field, op, context.Extent, FieldOpSettings.Default, _undo);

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
        protected override void StrokeEnd(AuthoringContext context)
        {
            if (_undo != null && _undo.EndRecording(UndoName))
            {
                WorldAuthoring world = UnityEngine.Object.FindAnyObjectByType<WorldAuthoring>();
                if (world != null && !EditorApplication.isPlaying)
                {
                    EditorSceneManager.MarkSceneDirty(world.gameObject.scene);
                }
            }

            _undo = null;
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
