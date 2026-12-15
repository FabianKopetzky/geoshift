using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Foliage;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>Told before a foliage tile changes, so its content can be kept for undo.</summary>
    public interface IFoliageEditRecorder
    {
        /// <summary>Called before <paramref name="tile"/> of <paramref name="grid"/> is changed, created or removed.</summary>
        void BeforeTileWrite(FoliageGrid grid, int2 tile);
    }

    /// <summary>
    /// Undo and redo for foliage edits (T-25) with the proxy pattern of Implementation Tickets 3.7, like
    /// <see cref="FieldUndoStack"/>. A stroke is recorded between <see cref="BeginRecording"/> and <see cref="EndRecording"/>:
    /// before a tile changes for the first time in the stroke its instances are kept, and at the end the new instances
    /// too. The stroke becomes one Unity undo step by recording a <see cref="WorldUndoProxy"/> revision; when Unity undoes
    /// or redoes, the stack restores the matching tile contents. At most <see cref="MaxSteps"/> strokes and
    /// <see cref="MaxBytes"/> are kept; the oldest go first.
    /// </summary>
    public sealed class FoliageUndoStack : IFoliageEditRecorder, IDisposable
    {
        /// <summary>Default depth in strokes.</summary>
        public const int DefaultMaxSteps = 100;

        /// <summary>Default memory bound in bytes.</summary>
        public const long DefaultMaxBytes = 256L * 1024 * 1024;

        // Tile contents live in native memory: no managed garbage per stroke (no GC pauses while painting).
        private sealed class TileState
        {
            public bool Exists;
            public float BaseHeight;
            public NativeArray<FoliageInstance> Instances;

            public long Bytes => (Instances.IsCreated ? (long)Instances.Length * FoliageInstance.Size : 0L) + 32;

            public void Dispose()
            {
                if (Instances.IsCreated)
                {
                    Instances.Dispose();
                }
            }
        }

        private sealed class Entry
        {
            public int Revision;
            public List<(int2 Tile, TileState Before, TileState After)> Tiles;
            public long Bytes;
        }

        private readonly FoliageGrid _grid;
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly Dictionary<int2, TileState> _recording = new Dictionary<int2, TileState>();
        private readonly WorldUndoProxy _proxy;
        private readonly NativeScope _scope = new NativeScope("FoliageUndoStack");
        private readonly IntPtr _token;
        private int _counter;
        private int _applied;
        private bool _recordingActive;
        private bool _disposed;

        /// <summary>Creates the stack for one foliage grid.</summary>
        public FoliageUndoStack(FoliageGrid grid)
        {
            _grid = grid ?? throw new ArgumentNullException(nameof(grid));
            _proxy = ScriptableObject.CreateInstance<WorldUndoProxy>();
            _proxy.hideFlags = HideFlags.HideAndDontSave;
            _proxy.name = "LPW Foliage Undo";
            _token = _scope.TrackContainer("FoliageUndo.Tiles", 0);
            Undo.undoRedoPerformed += Synchronize;
        }

        /// <summary>The world's stack (created on first use, disposed with the context).</summary>
        public static FoliageUndoStack Of(AuthoringContext context) => context.GetOrCreateService(c => new FoliageUndoStack(c.Foliage));

        /// <summary>Largest number of strokes kept.</summary>
        public int MaxSteps { get; set; } = DefaultMaxSteps;

        /// <summary>Largest total size of the kept tile contents in bytes.</summary>
        public long MaxBytes { get; set; } = DefaultMaxBytes;

        /// <summary>Strokes kept (undoable and redoable).</summary>
        public int Count => _entries.Count;

        /// <summary>Bytes of all kept strokes.</summary>
        public long Bytes
        {
            get
            {
                long sum = 0;
                foreach (Entry e in _entries)
                {
                    sum += e.Bytes;
                }

                return sum;
            }
        }

        /// <summary>Revision the grid currently shows.</summary>
        public int AppliedRevision => _applied;

        /// <summary>The proxy Unity's undo system records.</summary>
        public WorldUndoProxy Proxy => _proxy;

        /// <summary>True between <see cref="BeginRecording"/> and <see cref="EndRecording"/>.</summary>
        public bool IsRecording => _recordingActive;

        /// <summary>Raised after undo or redo changed the grid.</summary>
        public event Action Restored;

        /// <summary>Starts recording a stroke.</summary>
        public void BeginRecording()
        {
            ClearRecording();
            _recordingActive = true;
        }

        /// <inheritdoc/>
        public void BeforeTileWrite(FoliageGrid grid, int2 tile)
        {
            if (!_recordingActive || grid != _grid || _recording.ContainsKey(tile))
            {
                return;
            }

            _recording.Add(tile, Capture(tile));
        }

        /// <summary>
        /// Ends the stroke and registers it as one Unity undo step named <paramref name="name"/>. Tiles that ended
        /// unchanged are dropped; a stroke that changed nothing registers nothing.
        /// </summary>
        /// <returns>True if an undo step was registered.</returns>
        public bool EndRecording(string name) => EndRecording(name, false);

        /// <summary>
        /// Ends the stroke. With <paramref name="joinCurrentGroup"/> the step joins Unity's current undo group instead of
        /// opening its own, so it undoes together with whatever else the group records (T-26: a sculpt stroke and the
        /// terrain following it caused).
        /// </summary>
        /// <returns>True if an undo step was registered.</returns>
        public bool EndRecording(string name, bool joinCurrentGroup)
        {
            _recordingActive = false;
            if (_recording.Count == 0)
            {
                return false;
            }

            var entry = new Entry { Tiles = new List<(int2, TileState, TileState)>(_recording.Count) };
            foreach (KeyValuePair<int2, TileState> pair in _recording)
            {
                TileState after = Capture(pair.Key);
                if (Same(pair.Value, after))
                {
                    pair.Value.Dispose();
                    after.Dispose();
                    continue;
                }

                entry.Tiles.Add((pair.Key, pair.Value, after));
                entry.Bytes += pair.Value.Bytes + after.Bytes;
            }

            _recording.Clear();
            if (entry.Tiles.Count == 0)
            {
                return false;
            }

            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].Revision > _applied)
                {
                    Release(_entries[i]);
                    _entries.RemoveAt(i);
                }
            }

            entry.Revision = ++_counter;
            _entries.Add(entry);
            Trim();
            _scope.UpdateContainer(_token, Bytes);

            if (joinCurrentGroup)
            {
                Undo.RecordObject(_proxy, name);
                _proxy.Revision = entry.Revision;
            }
            else
            {
                Undo.IncrementCurrentGroup();
                Undo.RecordObject(_proxy, name);
                _proxy.Revision = entry.Revision;
                Undo.SetCurrentGroupName(name);
                Undo.IncrementCurrentGroup();
            }

            _applied = entry.Revision;
            return true;
        }

        /// <summary>
        /// Brings the grid to the proxy's revision: undoes newer strokes or redoes older ones. Runs automatically after
        /// Unity's undo or redo.
        /// </summary>
        public void Synchronize()
        {
            if (_disposed || _proxy == null)
            {
                return;
            }

            int target = _proxy.Revision;
            if (target == _applied)
            {
                return;
            }

            bool changed = false;
            if (target < _applied)
            {
                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    Entry e = _entries[i];
                    if (e.Revision > target && e.Revision <= _applied)
                    {
                        Restore(e, true);
                        changed = true;
                    }
                }

                if (_entries.Count > 0 && target < _entries[0].Revision - 1)
                {
                    Debug.LogWarning("[Geoshift] Foliage undo history is shorter than Unity's undo history (depth or memory limit); older strokes stay.");
                }
            }
            else
            {
                foreach (Entry e in _entries)
                {
                    if (e.Revision > _applied && e.Revision <= target)
                    {
                        Restore(e, false);
                        changed = true;
                    }
                }
            }

            _applied = target;
            if (changed)
            {
                Restored?.Invoke();
            }
        }

        private void Restore(Entry entry, bool undo)
        {
            foreach ((int2 tile, TileState before, TileState after) in entry.Tiles)
            {
                Apply(tile, undo ? before : after);
            }
        }

        private void Apply(int2 coord, TileState state)
        {
            if (!state.Exists)
            {
                _grid.RemoveTile(coord);
                return;
            }

            FoliageTile tile = _grid.GetOrCreateTile(coord);
            tile.Clear();
            tile.SetBaseHeight(state.BaseHeight);
            if (state.Instances.Length > 0)
            {
                tile.AddQuantized(state.Instances);
            }

            _grid.MarkDirty(coord);
        }

        private TileState Capture(int2 coord)
        {
            FoliageTile tile = _grid.GetTile(coord);
            if (tile == null)
            {
                return new TileState();
            }

            return new TileState { Exists = true, BaseHeight = tile.BaseHeight, Instances = new NativeArray<FoliageInstance>(tile.Instances, Allocator.Persistent) };
        }

        private static bool Same(TileState a, TileState b)
        {
            if (a.Exists != b.Exists)
            {
                return false;
            }

            if (!a.Exists)
            {
                return true;
            }

            if (a.BaseHeight != b.BaseHeight || a.Instances.Length != b.Instances.Length)
            {
                return false;
            }

            unsafe
            {
                return UnsafeUtility.MemCmp(a.Instances.GetUnsafeReadOnlyPtr(), b.Instances.GetUnsafeReadOnlyPtr(), (long)a.Instances.Length * FoliageInstance.Size) == 0;
            }
        }

        private static void Release(Entry entry)
        {
            foreach ((int2 _, TileState before, TileState after) in entry.Tiles)
            {
                before.Dispose();
                after.Dispose();
            }
        }

        private void ClearRecording()
        {
            foreach (TileState state in _recording.Values)
            {
                state.Dispose();
            }

            _recording.Clear();
        }

        private void Trim()
        {
            long bytes = Bytes;
            while (_entries.Count > 1 && (_entries.Count > MaxSteps || bytes > MaxBytes))
            {
                bytes -= _entries[0].Bytes;
                Release(_entries[0]);
                _entries.RemoveAt(0);
            }
        }

        /// <summary>Stops listening to undo, clears the history and frees its memory.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Undo.undoRedoPerformed -= Synchronize;
            foreach (Entry e in _entries)
            {
                Release(e);
            }

            _entries.Clear();
            ClearRecording();
            _scope.UntrackContainer(_token);
            _scope.Dispose();
            if (_proxy != null)
            {
                Undo.ClearUndo(_proxy);
                UnityEngine.Object.DestroyImmediate(_proxy);
            }
        }
    }
}
