using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Undo and redo for terrain edits (ST-18). A stroke is recorded between <see cref="BeginRecording"/> and
    /// <see cref="EndRecording"/>: before a brick is written for the first time in the stroke its content is kept, and at
    /// the end the new content too, both Deflate-compressed. The stroke becomes one Unity undo step by recording a
    /// <see cref="WorldUndoProxy"/> revision; when Unity undoes or redoes, the stack restores the matching brick contents.
    /// Memory is bounded: at most <see cref="MaxSteps"/> strokes and <see cref="MaxBytes"/> of compressed data; the
    /// oldest strokes are dropped first.
    /// </summary>
    public sealed class FieldUndoStack : IFieldEditRecorder, IDisposable
    {
        /// <summary>
        /// The world's stack, created on first use and disposed with the context. It also starts terrain following for
        /// the world's foliage (<see cref="FoliageConformService"/>, T-26) and the grounding check of placed objects
        /// (<see cref="Objects.GroundingService"/>, T-31).
        /// </summary>
        public static FieldUndoStack Of(AuthoringContext context) => context.GetOrCreateService(c =>
        {
            var stack = new FieldUndoStack(c.Field);
            FoliageConformService.Of(c).Attach(stack);
            Objects.GroundingService.Of(c).Attach(stack); // T-31: grounded objects check their ground after each stroke
            return stack;
        });

        /// <summary>Default depth in strokes.</summary>
        public const int DefaultMaxSteps = 100;

        /// <summary>Default memory bound in bytes.</summary>
        public const long DefaultMaxBytes = 512L * 1024 * 1024;

        private const int VoxelBytes = 6;

        private sealed class BrickDelta
        {
            public int3 Brick;
            public byte[] Before;
            public byte[] After;
        }

        private sealed class Entry
        {
            public int Revision;
            public string Name;
            public List<BrickDelta> Bricks;
            public IBulkUndoDelta Bulk;
            public long Bytes;
        }

        private readonly TerrainField _field;
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly Dictionary<int3, byte[]> _recording = new Dictionary<int3, byte[]>();
        private readonly WorldUndoProxy _proxy;
        private readonly NativeScope _scope = new NativeScope("FieldUndoStack");
        private NativeArray<Voxel> _buffer;
        private byte[] _raw;
        private int _counter;
        private int _applied;
        private bool _recordingActive;
        private bool _disposed;

        /// <summary>Creates the stack for one field.</summary>
        public FieldUndoStack(TerrainField field)
        {
            _field = field ?? throw new ArgumentNullException(nameof(field));
            _proxy = ScriptableObject.CreateInstance<WorldUndoProxy>();
            _proxy.hideFlags = HideFlags.HideAndDontSave;
            _proxy.name = "LPW Terrain Undo";
            _buffer = _scope.AllocateArray<Voxel>(field.BrickVolume, Allocator.Persistent, "Undo.Brick");
            _raw = new byte[field.BrickVolume * VoxelBytes];
            Undo.undoRedoPerformed += Synchronize;
        }

        /// <summary>Largest number of strokes kept.</summary>
        public int MaxSteps { get; set; } = DefaultMaxSteps;

        /// <summary>Largest total size of the compressed deltas in bytes.</summary>
        public long MaxBytes { get; set; } = DefaultMaxBytes;

        /// <summary>Strokes kept (undoable and redoable).</summary>
        public int Count => _entries.Count;

        /// <summary>Compressed bytes of all kept strokes.</summary>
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

        /// <summary>Revision the field currently shows.</summary>
        public int AppliedRevision => _applied;

        /// <summary>The proxy Unity's undo system records.</summary>
        public WorldUndoProxy Proxy => _proxy;

        /// <summary>True between <see cref="BeginRecording"/> and <see cref="EndRecording"/>.</summary>
        public bool IsRecording => _recordingActive;

        /// <summary>Raised after undo or redo changed the field.</summary>
        public event Action Restored;

        /// <summary>
        /// Raised when <see cref="EndRecording"/> registers a stroke (T-26, an additive extension of the T-09 contract),
        /// with the world bounds of the changed bricks and the step's name. Unity's undo group of the stroke is still
        /// open: objects the handler records with <c>Undo.RecordObject</c> undo and redo together with the stroke.
        /// </summary>
        public event Action<Aabb, string> StrokeRecorded;

        /// <summary>Starts recording a stroke.</summary>
        public void BeginRecording()
        {
            _recording.Clear();
            _recordingActive = true;
        }

        /// <inheritdoc/>
        public void BeforeBrickWrite(TerrainField field, int3 brick)
        {
            if (!_recordingActive || field != _field || _recording.ContainsKey(brick))
            {
                return;
            }

            _recording.Add(brick, Capture(brick));
        }

        /// <summary>
        /// Restores every brick recorded since <see cref="BeginRecording"/> to its content before the stroke and keeps
        /// recording (T-10): drag tools such as Extrude revert and re-apply their op while the mouse moves, and the stroke
        /// still ends as one undo step.
        /// </summary>
        public void RevertRecording()
        {
            if (!_recordingActive || _recording.Count == 0)
            {
                return;
            }

            foreach (KeyValuePair<int3, byte[]> pair in _recording)
            {
                Decompress(pair.Value);
                _field.WriteBrick(pair.Key, _buffer);
            }

            _field.CommitEdits();
        }

        /// <summary>
        /// Ends the stroke and registers it as one Unity undo step named <paramref name="name"/>. Bricks that ended
        /// unchanged are dropped; a stroke that changed nothing registers nothing.
        /// </summary>
        /// <returns>True if an undo step was registered.</returns>
        public bool EndRecording(string name)
        {
            _recordingActive = false;
            if (_recording.Count == 0)
            {
                return false;
            }

            var entry = new Entry { Name = name, Bricks = new List<BrickDelta>(_recording.Count) };
            foreach (KeyValuePair<int3, byte[]> pair in _recording)
            {
                byte[] after = Capture(pair.Key);
                if (SameBytes(pair.Value, after))
                {
                    continue;
                }

                entry.Bricks.Add(new BrickDelta { Brick = pair.Key, Before = pair.Value, After = after });
                entry.Bytes += pair.Value.Length + after.Length + 32;
            }

            _recording.Clear();
            if (entry.Bricks.Count == 0)
            {
                return false;
            }

            // A new stroke after undo discards the redo branch, as Unity does.
            DropRedo();
            entry.Revision = ++_counter;
            _entries.Add(entry);
            Trim();

            Undo.IncrementCurrentGroup();
            Undo.RecordObject(_proxy, name);
            _proxy.Revision = entry.Revision;
            _applied = entry.Revision;
            if (StrokeRecorded != null)
            {
                Aabb bounds = Aabb.Empty;
                float brick = _field.BrickSize * _field.VoxelSize;
                foreach (BrickDelta delta in entry.Bricks)
                {
                    bounds = bounds.Encapsulate(new Aabb((float3)delta.Brick * brick, (float3)(delta.Brick + 1) * brick));
                }

                StrokeRecorded(bounds, name);
            }

            Undo.SetCurrentGroupName(name);
            Undo.IncrementCurrentGroup();
            return true;
        }

        /// <summary>
        /// Brings the field to the proxy's revision: undoes newer strokes or redoes older ones. Runs automatically after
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
                    Debug.LogWarning("[Geoshift] Terrain undo history is shorter than Unity's undo history (depth or memory limit); older strokes stay.");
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
                _field.CommitEdits();
                Restored?.Invoke();
            }
        }

        /// <summary>
        /// Registers a change that was already applied and that keeps its own compact undo data (T-40: rule paint over a
        /// whole world, far beyond what brick snapshots allow) as one Unity undo step named <paramref name="name"/>. The stack
        /// owns <paramref name="delta"/> from now on and disposes it when the step is dropped.
        /// </summary>
        public void RegisterBulk(string name, IBulkUndoDelta delta, Aabb bounds)
        {
            if (delta == null)
            {
                throw new ArgumentNullException(nameof(delta));
            }

            var entry = new Entry { Name = name, Bricks = new List<BrickDelta>(), Bulk = delta, Bytes = delta.Bytes };
            DropRedo();
            entry.Revision = ++_counter;
            _entries.Add(entry);
            Trim();
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(_proxy, name);
            _proxy.Revision = entry.Revision;
            _applied = entry.Revision;
            StrokeRecorded?.Invoke(bounds, name);
            Undo.SetCurrentGroupName(name);
            Undo.IncrementCurrentGroup();
        }

        private void DropRedo()
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].Revision > _applied)
                {
                    _entries[i].Bulk?.Dispose();
                    _entries.RemoveAt(i);
                }
            }
        }

        private void Restore(Entry entry, bool undo)
        {
            if (entry.Bulk != null)
            {
                if (undo)
                {
                    entry.Bulk.Undo(_field);
                }
                else
                {
                    entry.Bulk.Redo(_field);
                }

                return;
            }

            foreach (BrickDelta delta in entry.Bricks)
            {
                Decompress(undo ? delta.Before : delta.After);
                _field.WriteBrick(delta.Brick, _buffer);
            }
        }

        private void Trim()
        {
            long bytes = Bytes;
            while (_entries.Count > 1 && (_entries.Count > MaxSteps || bytes > MaxBytes))
            {
                bytes -= _entries[0].Bytes;
                _entries[0].Bulk?.Dispose();
                _entries.RemoveAt(0);
            }
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }

            return true;
        }

        private byte[] Capture(int3 brick)
        {
            _field.ReadBrick(brick, _buffer);
            _buffer.Reinterpret<byte>(VoxelBytes).CopyTo(_raw);
            using (var output = new MemoryStream(256))
            {
                using (var deflate = new DeflateStream(output, System.IO.Compression.CompressionLevel.Fastest, true))
                {
                    deflate.Write(_raw, 0, _raw.Length);
                }

                return output.ToArray();
            }
        }

        private void Decompress(byte[] data)
        {
            using (var input = new MemoryStream(data))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
            {
                int read = 0;
                while (read < _raw.Length)
                {
                    int n = deflate.Read(_raw, read, _raw.Length - read);
                    if (n <= 0)
                    {
                        throw new InvalidDataException("Truncated terrain undo data.");
                    }

                    read += n;
                }
            }

            _buffer.Reinterpret<byte>(VoxelBytes).CopyFrom(_raw);
        }

        /// <summary>Stops listening to undo, clears the history and frees memory.</summary>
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
                e.Bulk?.Dispose();
            }

            _entries.Clear();
            _scope.Free(ref _buffer);
            _scope.Dispose();

            if (_proxy != null)
            {
                Undo.ClearUndo(_proxy);
                UnityEngine.Object.DestroyImmediate(_proxy);
            }
        }
    }

    /// <summary>
    /// Undo data of a change that keeps its own compact form (<see cref="FieldUndoStack.RegisterBulk"/>), for example the
    /// previous materials of a whole-world rule paint.
    /// </summary>
    public interface IBulkUndoDelta : IDisposable
    {
        /// <summary>Memory held, counted against <see cref="FieldUndoStack.MaxBytes"/>.</summary>
        long Bytes { get; }

        /// <summary>Restores the field to its state before the change (without committing).</summary>
        void Undo(TerrainField field);

        /// <summary>Applies the change again (without committing).</summary>
        void Redo(TerrainField field);
    }
}