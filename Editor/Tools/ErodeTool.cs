using System.Diagnostics;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Erode (T-38, ST-10): thermal and hydraulic erosion (<see cref="ErodeOp"/>). Painting applies one iteration per dab.
    /// With <i>Region</i> on, a click erodes a whole disc for the configured number of iterations: the run proceeds in the
    /// background of the editor (a few iterations per editor update, each a parallel Burst job), shows its progress, is
    /// cancelled with Esc (which restores the terrain) and is one undo step when it finishes.
    /// </summary>
    [EditorTool("Erode")]
    public sealed class ErodeTool : SculptTool
    {
        private const double TickBudgetMs = 25.0;

        private FieldUndoStack _runUndo;
        private AuthoringContext _runContext;
        private BrushShape _runShape;
        private float _runStrength;
        private int _runDone;
        private int _runTotal;
        private readonly Stopwatch _runWatch = new Stopwatch();

        /// <summary>True while a region run is in progress.</summary>
        public bool Running => _runUndo != null;

        /// <summary>Progress of the region run, 0 to 1.</summary>
        public float Progress => _runTotal > 0 ? _runDone / (float)_runTotal : 0f;

        /// <summary>Status line for the overlay.</summary>
        public string Status { get; private set; } = "";

        /// <inheritdoc/>
        protected override string UndoName => "Erode Terrain";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Erode", false, 31)]
        public static void Select() => ToolManager.SetActiveTool<ErodeTool>();

        /// <summary>Creates one iteration for a placed brush with the current settings.</summary>
        public static ErodeOp CreateOp(in BrushShape shape, float strength, float voxelSize)
        {
            TerraformSettings s = BrushSession.instance.Terraform;
            return ErodeOp.Create(shape, s.ErodeMode, s.ErodeTalus, math.abs(strength), voxelSize);
        }

        /// <summary>Starts a region run: <paramref name="iterations"/> iterations of the current settings over a placed brush.</summary>
        /// <returns>False if a run is already in progress.</returns>
        public bool StartRun(AuthoringContext context, in BrushShape shape, float strength, int iterations)
        {
            if (Running || context == null)
            {
                return false;
            }

            _runContext = context;
            _runShape = shape;
            _runStrength = math.abs(strength);
            _runDone = 0;
            _runTotal = math.max(1, iterations);
            _runUndo = UndoStackOf(context);
            _runUndo.BeginRecording();
            EditorApplication.update += Tick;
            Status = $"Eroding 0 / {_runTotal} · Esc cancels";
            return true;
        }

        /// <summary>Stops a run and restores the terrain to its state before the run.</summary>
        public void CancelRun()
        {
            if (!Running)
            {
                return;
            }

            EditorApplication.update -= Tick;
            _runUndo.RevertRecording();
            EndRecording(_runUndo, UndoName);
            _runUndo = null;
            Status = "Erosion cancelled.";
            SceneView.RepaintAll();
        }

        private void Tick()
        {
            if (!Running || _runContext == null)
            {
                CancelRun();
                return;
            }

            _runWatch.Restart();
            float voxelSize = _runContext.Field.VoxelSize;
            do
            {
                ApplyOp(_runContext, CreateOp(_runShape, _runStrength, voxelSize), null, _runUndo);
                _runDone++;
            }
            while (_runDone < _runTotal && _runWatch.Elapsed.TotalMilliseconds < TickBudgetMs);

            AfterDabs(_runContext);
            if (_runDone >= _runTotal)
            {
                EditorApplication.update -= Tick;
                EndRecording(_runUndo, UndoName);
                _runUndo = null;
                Status = $"Eroded {_runTotal} iterations.";
            }
            else
            {
                Status = $"Eroding {_runDone} / {_runTotal} · Esc cancels";
            }

            SceneView.RepaintAll();
        }

        /// <inheritdoc/>
        public override void OnWillBeDeactivated()
        {
            CancelRun();
            base.OnWillBeDeactivated();
        }

        /// <inheritdoc/>
        protected override void OnDisable()
        {
            CancelRun();
            base.OnDisable();
        }

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            // A running region erosion owns the undo recording of the world.
            if (!Running)
            {
                base.StrokeBegin(context);
            }
        }

        /// <inheritdoc/>
        protected override void StrokeEnd(AuthoringContext context)
        {
            if (!Running)
            {
                base.StrokeEnd(context);
            }
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            if (Brush.SmoothHeld)
            {
                base.Dab(context, shape, dab, strength);
                return;
            }

            TerraformSettings s = BrushSession.instance.Terraform;
            if (!s.ErodeRegion)
            {
                if (!Running)
                {
                    ApplyOp(context, CreateOp(shape, strength, context.Field.VoxelSize));
                }

                return;
            }

            if (Running)
            {
                return;
            }

            // The region is the brush placed at the click, scaled to the region radius.
            BrushShape region = shape;
            region.Extents *= s.ErodeRegionRadius / math.max(Brush.Size, 0.01f);
            StartRun(context, region, 1f, s.ErodeIterations);
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape && Running)
            {
                CancelRun();
                e.Use();
                return;
            }

            TerraformSettings s = BrushSession.instance.Terraform;
            if (e.type == EventType.Repaint && s.ErodeRegion && HasCursorHit && !Running)
            {
                using (new Handles.DrawingScope(new Color(0.9f, 0.7f, 0.3f, 1f)))
                {
                    Handles.DrawWireDisc(CursorHit.Position, Vector3.up, s.ErodeRegionRadius, 2f);
                }
            }
        }
    }
}
