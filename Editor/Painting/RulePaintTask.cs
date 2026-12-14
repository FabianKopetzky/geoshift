using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Materials;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// Applies a <see cref="MaterialRuleSet"/> to a world (T-40, MP-13) as one undoable operation, attached to its
    /// <see cref="AuthoringContext"/> as a service. Batches run on worker threads while the editor stays responsive (a
    /// background progress item shows them and can cancel); the world is marked busy meanwhile. Undo keeps only the
    /// previous materials of changed voxels (<see cref="MaterialDeltaLog"/>), so even a whole 4 × 4 km world can be
    /// undone; redo applies the rules again.
    /// </summary>
    public sealed class RulePaintTask : IDisposable
    {
        private readonly AuthoringContext _context;
        private readonly NativeScope _scope = new NativeScope("RulePaintTask");
        private readonly RulePaintRunner _runner;
        private RulePaintOperation _operation;
        private MaterialDeltaLog _log;
        private MaterialRuleData[] _rules;
        private RuleArea _area;
        private RulePaintSettings _settings;
        private string _name;
        private int _progressId;
        private bool _subscribed;

        /// <summary>Creates the task for a world (use <see cref="Of"/>).</summary>
        public RulePaintTask(AuthoringContext context)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _runner = new RulePaintRunner(_scope);
        }

        /// <summary>The rule-paint task of a world, created on first use.</summary>
        public static RulePaintTask Of(AuthoringContext context) => context.GetOrCreateService(c => new RulePaintTask(c));

        /// <summary>True while an application is running.</summary>
        public bool IsRunning => _operation != null;

        /// <summary>Progress of the running application, 0 to 1.</summary>
        public float Progress01 => _operation?.Progress ?? 0f;

        /// <summary>Result of the last finished application.</summary>
        public FieldOpResult LastResult { get; private set; }

        /// <summary>Seconds of the last finished application.</summary>
        public double LastSeconds { get; private set; }

        /// <summary>Status line for the UI.</summary>
        public string Status { get; private set; } = "";

        /// <summary>Raised on the main thread after an application finished or was cancelled.</summary>
        public event Action Finished;

        /// <summary>Starts applying a rule set. Returns false if one is running, the world is busy or the set has no enabled rule.</summary>
        public bool Start(MaterialRuleSet set, in RuleArea area, string undoName = "Apply Material Rules")
        {
            if (set == null)
            {
                throw new ArgumentNullException(nameof(set));
            }

            return Start(set.ToData(), area, set.Settings, undoName);
        }

        /// <summary>Starts applying rules (see <see cref="Start(MaterialRuleSet, in RuleArea, string)"/>).</summary>
        public bool Start(MaterialRuleData[] rules, in RuleArea area, in RulePaintSettings settings, string undoName = "Apply Material Rules")
        {
            if (IsRunning || _context.IsBusy || rules == null || rules.Length == 0)
            {
                Status = rules == null || rules.Length == 0 ? "The rule set has no enabled rules." : "The world is busy.";
                return false;
            }

            _rules = (MaterialRuleData[])rules.Clone();
            _area = area;
            _settings = settings;
            _name = undoName;
            _log = new MaterialDeltaLog();
            _operation = _runner.Begin(_context.Field, _rules, area, settings, _context.Extent, _log);
            _context.BeginBusy();
            Status = "Applying rules…";
            _progressId = Progress.Start(undoName, $"{_operation.TotalBricks:N0} surface bricks");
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

        /// <summary>Runs a running application to the end now (tests, batch use).</summary>
        public void CompleteNow()
        {
            if (_operation != null)
            {
                _operation.Complete();
                Finish();
            }
        }

        /// <summary>Cancels a running application after its current batch; the written batches are undone.</summary>
        public void Cancel() => _operation?.Cancel();

        private void Poll()
        {
            if (_operation == null)
            {
                return;
            }

            // Write finished batches for up to ~30 ms per editor frame, so the editor stays responsive.
            double until = EditorApplication.timeSinceStartup + 0.03;
            while (_operation != null && !_operation.Step() && EditorApplication.timeSinceStartup < until)
            {
            }

            if (_operation == null)
            {
                return;
            }

            if (_operation.IsDone)
            {
                Finish();
            }
            else if (Progress.Exists(_progressId))
            {
                Progress.Report(_progressId, _operation.Progress);
            }
        }

        private void Finish()
        {
            RulePaintOperation operation = _operation;
            _operation = null;
            MaterialDeltaLog log = _log;
            _log = null;
            try
            {
                LastResult = operation.Result;
                LastSeconds = operation.ElapsedSeconds;
                if (operation.Cancelled)
                {
                    log.Restore(_context.Field);
                    log.Dispose();
                    Status = "Rule paint cancelled.";
                    return;
                }

                if (log.BrickCount == 0)
                {
                    log.Dispose();
                    Status = "The rules changed nothing.";
                    return;
                }

                var delta = new RulePaintDelta(log, _rules, _area, _settings, _context);
                FieldUndoStack.Of(_context).RegisterBulk(_name, delta, log.Bounds(_context.Field));
                Status = $"Painted {LastResult.VoxelsChanged:N0} voxels in {LastResult.BricksWritten:N0} bricks, {LastSeconds:F2} s.";
                if (!EditorApplication.isPlaying)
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

        /// <summary>Cancels a running application and frees everything.</summary>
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
                _log?.Restore(_context.Field);
                _log?.Dispose();
                _log = null;
                _context.EndBusy();
                if (Progress.Exists(_progressId))
                {
                    Progress.Remove(_progressId);
                }
            }

            _runner.Dispose();
            _scope.Dispose();
        }

        /// <summary>Undo data of one rule application: previous materials for undo, the rules for redo.</summary>
        private sealed class RulePaintDelta : IBulkUndoDelta
        {
            private readonly MaterialDeltaLog _log;
            private readonly MaterialRuleData[] _rules;
            private readonly RuleArea _area;
            private readonly RulePaintSettings _settings;
            private readonly AuthoringContext _owner;

            public RulePaintDelta(MaterialDeltaLog log, MaterialRuleData[] rules, RuleArea area, RulePaintSettings settings, AuthoringContext owner)
            {
                _log = log;
                _rules = rules;
                _area = area;
                _settings = settings;
                _owner = owner;
            }

            public long Bytes => _log.Bytes;

            public void Undo(TerrainField field) => _log.Restore(field);

            public void Redo(TerrainField field)
            {
                using (var scope = new NativeScope("RulePaint.Redo"))
                using (var runner = new RulePaintRunner(scope))
                {
                    runner.Apply(field, _rules, _area, _settings, _owner.Extent);
                }
            }

            public void Dispose() => _log.Dispose();
        }
    }
}
