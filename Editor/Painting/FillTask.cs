using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// An asynchronous material fill on one world (T-14, MP-12, MP-30), attached to its <see cref="AuthoringContext"/>
    /// as a service. The flood walk runs on a worker thread while the editor stays responsive (a background progress
    /// item shows it and can cancel it); the world is marked busy so no tool edits it meanwhile. When the walk ends the
    /// reached voxels are painted and written as one undo step. Fills larger than <see cref="UndoBrickLimit"/> bricks
    /// ask first, because their undo data would not fit the undo memory budget (DECISIONS.md T14-4).
    /// </summary>
    public sealed class FillTask : IDisposable
    {
        /// <summary>Fills touching more bricks than this are written without undo (after confirmation).</summary>
        public const int UndoBrickLimit = 60000;

        private readonly AuthoringContext _context;
        private readonly NativeScope _scope = new NativeScope("FillTask");
        private readonly PaintRunner _runner;
        private FillOperation _operation;
        private int _progressId;
        private bool _subscribed;

        /// <summary>Creates the task for a world (use <see cref="Of"/>).</summary>
        public FillTask(AuthoringContext context)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _runner = new PaintRunner(_scope);
        }

        /// <summary>The fill task of a world, created on first use.</summary>
        public static FillTask Of(AuthoringContext context) => context.GetOrCreateService(c => new FillTask(c));

        /// <summary>True while a fill walk is running.</summary>
        public bool IsRunning => _operation != null;

        /// <summary>
        /// Ask before writing fills above <see cref="UndoBrickLimit"/> (default true; tests turn it off and get no undo for
        /// such fills).
        /// </summary>
        public bool ConfirmLargeFills { get; set; } = true;

        /// <summary>Result of the last written fill.</summary>
        public FieldOpResult LastResult { get; private set; }

        /// <summary>Voxels reached by the last fill.</summary>
        public int LastAcceptedVoxels { get; private set; }

        /// <summary>Total seconds of the last fill (walk and write).</summary>
        public double LastSeconds { get; private set; }

        /// <summary>Status line for the overlay.</summary>
        public string Status { get; private set; } = "";

        /// <summary>Raised on the main thread after a fill was written or cancelled.</summary>
        public event Action Finished;

        /// <summary>Starts a fill at a surface point. Returns false if one is running or there is no surface there.</summary>
        public bool Start(float3 position, in FillSettings settings, in PaintOp paint)
        {
            if (IsRunning)
            {
                return false;
            }

            var operation = _runner.BeginFill(_context.Field, position, settings, paint, _context.Extent);
            if (!operation.Seed.HasValue)
            {
                operation.Dispose();
                Status = "No surface under the cursor.";
                return false;
            }

            _operation = operation;
            _context.BeginBusy();
            Status = "Filling…";
            _progressId = Progress.Start("Fill Material", "Walking the connected surface", Progress.Options.Indefinite);
            Progress.RegisterCancelCallback(_progressId, () =>
            {
                _operation?.Cancel();
                return true;
            });
            if (!_subscribed)
            {
                EditorApplication.update += Poll;
                _subscribed = true;
            }

            return true;
        }

        /// <summary>Waits for a running fill and writes it now (tests, batch use).</summary>
        public void CompleteNow()
        {
            if (_operation != null)
            {
                _operation.Complete();
                Finish();
            }
        }

        private void Poll()
        {
            if (_operation != null && _operation.IsCompleted)
            {
                Finish();
            }
        }

        private void Finish()
        {
            FillOperation operation = _operation;
            _operation = null;
            try
            {
                operation.Complete();
                if (operation.Cancelled)
                {
                    Status = "Fill cancelled.";
                    return;
                }

                FieldUndoStack undo = SculptTool.UndoStackOf(_context);
                bool recordUndo = operation.BrickCount <= UndoBrickLimit;
                if (!recordUndo && ConfirmLargeFills && !Application.isBatchMode &&
                    !EditorUtility.DisplayDialog("Large fill",
                        $"This fill changes about {operation.BrickCount:N0} bricks ({operation.AcceptedVoxels:N0} voxels). It is too large to undo. Apply it anyway?",
                        "Apply", "Cancel"))
                {
                    Status = "Fill cancelled.";
                    return;
                }

                if (recordUndo)
                {
                    undo.BeginRecording();
                }

                FieldOpResult result = operation.Write(recordUndo ? undo : null);
                if (recordUndo)
                {
                    undo.EndRecording("Fill Material");
                }

                LastResult = result;
                LastAcceptedVoxels = operation.AcceptedVoxels;
                LastSeconds = operation.ElapsedSeconds;
                Status = $"Filled {operation.AcceptedVoxels:N0} voxels in {LastSeconds:F2} s (walk {operation.WalkMilliseconds / 1000.0:F2} s, {result.BricksWritten:N0} bricks)" +
                         (recordUndo ? "." : ", not undoable.");
                if (result.BricksWritten > 0 && !EditorApplication.isPlaying)
                {
                    WorldAuthoring world = UnityEngine.Object.FindAnyObjectByType<WorldAuthoring>();
                    if (world != null)
                    {
                        EditorSceneManager.MarkSceneDirty(world.gameObject.scene);
                    }
                }
            }
            finally
            {
                operation.Dispose();
                _context.EndBusy();
                if (Progress.Exists(_progressId))
                {
                    Progress.Remove(_progressId);
                }

                SceneView.RepaintAll();
                Finished?.Invoke();
            }
        }

        /// <summary>Cancels a running fill and frees everything.</summary>
        public void Dispose()
        {
            if (_subscribed)
            {
                EditorApplication.update -= Poll;
                _subscribed = false;
            }

            if (_operation != null)
            {
                _operation.Dispose();
                _operation = null;
                _context.EndBusy();
                if (Progress.Exists(_progressId))
                {
                    Progress.Remove(_progressId);
                }
            }

            _runner.Dispose();
            _scope.Dispose();
        }
    }
}
