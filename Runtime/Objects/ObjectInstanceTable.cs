using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Streaming.Instancing;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>
    /// Instanced objects that span several chunks (T-29, CH-05), keyed by GUID with a reference count: each overlapped
    /// chunk acquires the object when it activates and releases it when it unloads, so the object is drawn exactly once
    /// and stays while any of its chunks is active. All of them share one renderer allocation, rewritten by
    /// <see cref="Flush"/> when the set changed (only changed pages upload).
    /// </summary>
    public sealed class ObjectInstanceTable : IDisposable
    {
        private readonly InstanceBatchRenderer _renderer;
        private readonly NativeScope _scope;
        private readonly Dictionary<ulong, int> _index = new Dictionary<ulong, int>(256);
        private readonly List<ulong> _keys = new List<ulong>(256);
        private readonly List<int> _refs = new List<int>(256);
        private readonly IntPtr _token;
        private NativeList<InstanceCullData> _cull;
        private NativeList<PackedMatrix> _matrices;
        private NativeList<float4> _tints;
        private int _allocation = -1;
        private bool _dirty;

        /// <summary>Creates an empty table drawing through <paramref name="renderer"/>.</summary>
        public ObjectInstanceTable(InstanceBatchRenderer renderer, NativeScope scope = null)
        {
            _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
            _scope = scope;
            _cull = new NativeList<InstanceCullData>(256, Allocator.Persistent);
            _matrices = new NativeList<PackedMatrix>(256, Allocator.Persistent);
            _tints = new NativeList<float4>(256, Allocator.Persistent);
            if (_scope != null)
            {
                _token = _scope.TrackContainer("Objects.Shared", Bytes);
            }
        }

        /// <summary>Objects in the table.</summary>
        public int Count => _keys.Count;

        /// <summary>The reference count of an object (0 if absent).</summary>
        public int RefCount(ulong key) => _index.TryGetValue(key, out int i) ? _refs[i] : 0;

        /// <summary>True if the object is in the table.</summary>
        public bool Contains(ulong key) => _index.ContainsKey(key);

        /// <summary>Adds a reference; the first one adds the object.</summary>
        public void Acquire(ulong key, in InstanceCullData cull, in PackedMatrix matrix, float4 tint)
        {
            if (_index.TryGetValue(key, out int i))
            {
                _refs[i]++;
                return;
            }

            _index.Add(key, _keys.Count);
            _keys.Add(key);
            _refs.Add(1);
            _cull.Add(cull);
            _matrices.Add(matrix);
            _tints.Add(tint);
            _dirty = true;
        }

        /// <summary>
        /// Hides (draw group -1) or shows an object in place (T-33); its group is kept in <see cref="InstanceCullData.Id"/>.
        /// </summary>
        public void SetHidden(ulong key, bool hidden)
        {
            if (!_index.TryGetValue(key, out int i))
            {
                return;
            }

            InstanceCullData c = _cull[i];
            int group = hidden ? -1 : c.Id;
            if (c.Group != group)
            {
                c.Group = group;
                _cull[i] = c;
                _dirty = true;
            }
        }

        /// <summary>True if an object in the table is hidden.</summary>
        public bool IsHidden(ulong key) => _index.TryGetValue(key, out int i) && _cull[i].Group < 0;

        /// <summary>Drops a reference; the last one removes the object.</summary>
        public void Release(ulong key)
        {
            if (!_index.TryGetValue(key, out int i))
            {
                return;
            }

            if (--_refs[i] > 0)
            {
                return;
            }

            int last = _keys.Count - 1;
            if (i != last)
            {
                ulong moved = _keys[last];
                _keys[i] = moved;
                _refs[i] = _refs[last];
                _cull[i] = _cull[last];
                _matrices[i] = _matrices[last];
                _tints[i] = _tints[last];
                _index[moved] = i;
            }

            _keys.RemoveAt(last);
            _refs.RemoveAt(last);
            _cull.RemoveAt(last);
            _matrices.RemoveAt(last);
            _tints.RemoveAt(last);
            _index.Remove(key);
            _dirty = true;
        }

        /// <summary>Uploads the objects to the renderer if the set changed.</summary>
        public void Flush()
        {
            if (!_dirty)
            {
                return;
            }

            _dirty = false;
            int count = _keys.Count;
            if (count == 0)
            {
                if (_allocation >= 0)
                {
                    _renderer.Free(_allocation);
                    _allocation = -1;
                }

                return;
            }

            if (_allocation < 0)
            {
                _allocation = _renderer.Allocate(count);
            }
            else
            {
                _renderer.Resize(_allocation, count);
            }

            _renderer.Write(_allocation, _cull.AsArray(), _matrices.AsArray(), _tints.AsArray());
            if (_scope != null)
            {
                _scope.UpdateContainer(_token, Bytes);
            }
        }

        /// <summary>Frees the allocation and the buffers.</summary>
        public void Dispose()
        {
            if (!_cull.IsCreated)
            {
                return;
            }

            if (_allocation >= 0)
            {
                _renderer.Free(_allocation);
                _allocation = -1;
            }

            _cull.Dispose();
            _matrices.Dispose();
            _tints.Dispose();
            _index.Clear();
            _keys.Clear();
            _refs.Clear();
            if (_scope != null)
            {
                _scope.UntrackContainer(_token);
            }
        }

        private long Bytes => (long)_cull.Capacity * (32 + PackedMatrix.Size + 16);
    }
}
