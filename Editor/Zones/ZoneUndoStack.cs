using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Zones;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Zones
{
    /// <summary>
    /// Undo and redo for zone edits (T-34) with the proxy pattern of Implementation Tickets 3.7, like
    /// <see cref="FieldUndoStack"/>. Zones are small, so each step keeps the serialised <see cref="ZoneSet"/> before and
    /// after the edit; Unity's undo records only a <see cref="WorldUndoProxy"/> revision. At most <see cref="MaxSteps"/>
    /// steps are kept.
    /// </summary>
    public sealed class ZoneUndoStack : IDisposable
    {
        /// <summary>Default depth in steps.</summary>
        public const int DefaultMaxSteps = 100;

        private sealed class Entry
        {
            public int Revision;
            public byte[] Before;
            public byte[] After;
        }

        private readonly ZoneSet _set;
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly WorldUndoProxy _proxy;
        private string _mergeKey;
        private double _mergeTime;
        private int _counter;
        private int _applied;
        private bool _disposed;

        /// <summary>Creates the stack for a zone set.</summary>
        public ZoneUndoStack(ZoneSet set)
        {
            _set = set ?? throw new ArgumentNullException(nameof(set));
            _proxy = ScriptableObject.CreateInstance<WorldUndoProxy>();
            _proxy.hideFlags = HideFlags.HideAndDontSave;
            _proxy.name = "LPW Zone Undo";
            Undo.undoRedoPerformed += Synchronize;
        }

        /// <summary>The stack of a world's context (created on first use).</summary>
        public static ZoneUndoStack Of(AuthoringContext context) => context.GetOrCreateService(c => new ZoneUndoStack(c.Zones));

        /// <summary>Depth limit.</summary>
        public int MaxSteps { get; set; } = DefaultMaxSteps;

        /// <summary>Number of steps kept.</summary>
        public int Count => _entries.Count;

        /// <summary>The revision the set is at.</summary>
        public int AppliedRevision => _applied;

        /// <summary>Raised after the set changed through an edit, undo or redo.</summary>
        public event Action Changed;

        /// <summary>
        /// Runs <paramref name="edit"/> on the set as one undo step named <paramref name="name"/>. Nothing is recorded when
        /// the edit leaves the data unchanged.
        /// </summary>
        /// <returns>True if the zones changed.</returns>
        public bool Edit(string name, Action<ZoneSet> edit) => Edit(name, null, edit);

        /// <summary>
        /// Like <see cref="Edit(string, Action{ZoneSet})"/>, but successive edits with the same non-null
        /// <paramref name="mergeKey"/> within a second, with nothing undone in between, become one undo step (dragging a
        /// handle).
        /// </summary>
        public bool Edit(string name, string mergeKey, Action<ZoneSet> edit)
        {
            byte[] before = _set.ToBytes();
            edit(_set);
            byte[] after = _set.ToBytes();
            if (before.AsSpan().SequenceEqual(after))
            {
                return false;
            }

            double now = EditorApplication.timeSinceStartup;
            if (mergeKey != null && mergeKey == _mergeKey && now - _mergeTime < 1.0 && _entries.Count > 0 && _entries[_entries.Count - 1].Revision == _applied)
            {
                _entries[_entries.Count - 1].After = after;
                _mergeTime = now;
                _set.MarkChanged();
                Changed?.Invoke();
                return true;
            }

            _mergeKey = mergeKey;
            _mergeTime = now;

            _set.MarkChanged();
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].Revision > _applied)
                {
                    _entries.RemoveAt(i);
                }
            }

            var entry = new Entry { Revision = ++_counter, Before = before, After = after };
            _entries.Add(entry);
            while (_entries.Count > MaxSteps)
            {
                _entries.RemoveAt(0);
            }

            Undo.IncrementCurrentGroup();
            Undo.RecordObject(_proxy, name);
            _proxy.Revision = entry.Revision;
            Undo.SetCurrentGroupName(name);
            Undo.IncrementCurrentGroup();
            _applied = entry.Revision;
            Changed?.Invoke();
            return true;
        }

        /// <summary>Brings the set to the proxy's revision after Unity undid or redid something.</summary>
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
                        Restore(e.Before);
                        changed = true;
                    }
                }
            }
            else
            {
                foreach (Entry e in _entries)
                {
                    if (e.Revision > _applied && e.Revision <= target)
                    {
                        Restore(e.After);
                        changed = true;
                    }
                }
            }

            _applied = target;
            if (changed)
            {
                Changed?.Invoke();
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Undo.undoRedoPerformed -= Synchronize;
            if (_proxy != null)
            {
                UnityEngine.Object.DestroyImmediate(_proxy);
            }

            _entries.Clear();
        }

        private void Restore(byte[] bytes) => _set.CopyFrom(ZoneSet.FromBytes(bytes));
    }
}
