using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Assets;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>What kind of world object an entry of the object index is.</summary>
    public enum WorldObjectKind
    {
        /// <summary>A placed object (Merged, Instanced or GameObject mode, T-29, T-30).</summary>
        Placed,

        /// <summary>A Spawned dynamic object's spawn record (T-32); its position is its home.</summary>
        Spawned,
    }

    /// <summary>One object of the world's object index (T-33, RT-51), answered from data whether or not it is loaded.</summary>
    public struct WorldObjectInfo
    {
        /// <summary>The object's GUID.</summary>
        public string Guid;

        /// <summary>Display name: the prototype's or prefab's name.</summary>
        public string Name;

        /// <summary>Placed or Spawned.</summary>
        public WorldObjectKind Kind;

        /// <summary>Batch mode of a placed object (GameObject for Spawned records).</summary>
        public ObjectBatchMode Mode;

        /// <summary>Position (placed: root; Spawned: home).</summary>
        public Vector3 Position;

        /// <summary>Rotation.</summary>
        public Quaternion Rotation;

        /// <summary>World bounds (Spawned records: a 1 m box at home).</summary>
        public Bounds Bounds;

        /// <summary>The runtime enabled state (<see cref="WorldObjects.SetEnabled"/>).</summary>
        public bool IsEnabled;

        /// <summary>True if the object is streamed in right now (its chunk is loaded, or its spawned instance exists).</summary>
        public bool IsLoaded;
    }

    /// <summary>
    /// The placed and spawned objects of a loaded world (T-33, RT-51, RT-61): an always-resident index (GUID, position,
    /// bounds, name) built from the world's registries when it loads, so queries cover unloaded chunks, and runtime
    /// enabling and disabling (doors, gates, chopped trees) that survives chunk reloads and snapshots. Use
    /// <c>world.Objects</c>.
    /// </summary>
    public sealed class WorldObjects
    {
        private readonly WorldInstance _world;
        private readonly ObjectOverrides _overrides;
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly Dictionary<string, int> _byGuid = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<ChunkCoord, List<int>> _byChunk = new Dictionary<ChunkCoord, List<int>>();
        private int[] _stamps = Array.Empty<int>();
        private int _stamp;

        private struct Entry
        {
            public WorldObjectInfo Info;
            public ulong Key;
            public bool Baked;
            public int Record;
        }

        internal WorldObjects(WorldInstance world, WorldObjectRegistry registry, WorldPrefabRegistry prefabs, ObjectOverrides overrides)
        {
            _world = world;
            _overrides = overrides;
            if (registry != null)
            {
                foreach (ObjectRecord r in registry.Records)
                {
                    if (string.IsNullOrEmpty(r.Guid) || _byGuid.ContainsKey(r.Guid))
                    {
                        continue;
                    }

                    string name = r.Mode == ObjectBatchMode.GameObject && prefabs != null && (uint)r.PrefabIndex < (uint)prefabs.Prefabs.Count && prefabs.Prefabs[r.PrefabIndex] != null
                        ? prefabs.Prefabs[r.PrefabIndex].name
                        : r.Prototype >= 0 && r.Prototype < registry.Prototypes.Count ? registry.Prototypes[r.Prototype].Name : "";
                    Add(new Entry
                    {
                        Info = new WorldObjectInfo
                        {
                            Guid = r.Guid, Name = name, Kind = WorldObjectKind.Placed, Mode = r.Mode, Position = r.LocalToWorld.GetColumn(3),
                            Rotation = r.LocalToWorld.rotation, Bounds = r.Bounds,
                        },
                        Key = r.Key, Baked = r.Mode != ObjectBatchMode.GameObject || r.Active, Record = -1,
                    });
                }
            }

            if (prefabs != null)
            {
                for (int i = 0; i < prefabs.Spawns.Count; i++)
                {
                    SpawnRecord s = prefabs.Spawns[i];
                    if (string.IsNullOrEmpty(s.Guid) || _byGuid.ContainsKey(s.Guid))
                    {
                        continue;
                    }

                    Vector3 home = s.LocalToWorld.GetColumn(3);
                    Add(new Entry
                    {
                        Info = new WorldObjectInfo
                        {
                            Guid = s.Guid, Name = (uint)s.Prefab < (uint)prefabs.Prefabs.Count && prefabs.Prefabs[s.Prefab] != null ? prefabs.Prefabs[s.Prefab].name : "",
                            Kind = WorldObjectKind.Spawned, Mode = ObjectBatchMode.GameObject, Position = home, Rotation = s.LocalToWorld.rotation,
                            Bounds = new Bounds(home, Vector3.one),
                        },
                        Key = WorldObject.KeyOf(s.Guid), Baked = true, Record = i,
                    });
                }
            }

            _stamps = new int[_entries.Count];
        }

        /// <summary>Objects in the index.</summary>
        public int Count => _entries.Count;

        /// <summary>Raised after an object's enabled state changed (GUID, enabled).</summary>
        public event Action<string, bool> OnEnabledChanged;

        /// <summary>
        /// Adds every object whose bounds come within <paramref name="radius"/> of <paramref name="center"/> to
        /// <paramref name="results"/>, loaded or not, and returns how many were added. Disabled objects are included
        /// (see <see cref="WorldObjectInfo.IsEnabled"/>). Allocates nothing once <paramref name="results"/> has room.
        /// </summary>
        public int FindObjectsInRadius(Vector3 center, float radius, List<WorldObjectInfo> results)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            int added = 0;
            _stamp++;
            float r2 = radius * radius;
            _world.Grid.ChunksInRadius(((float3)center).xz, radius, out int2 min, out int2 max);
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    if (!_byChunk.TryGetValue(new ChunkCoord(x, z), out List<int> list))
                    {
                        continue;
                    }

                    for (int i = 0; i < list.Count; i++)
                    {
                        int index = list[i];
                        if (_stamps[index] == _stamp)
                        {
                            continue;
                        }

                        _stamps[index] = _stamp;
                        Entry e = _entries[index];
                        if (e.Info.Bounds.SqrDistance(center) <= r2)
                        {
                            results.Add(Complete(e));
                            added++;
                        }
                    }
                }
            }

            return added;
        }

        /// <summary>Looks up an object by GUID, loaded or not.</summary>
        public bool TryGetObject(string guid, out WorldObjectInfo info)
        {
            if (guid != null && _byGuid.TryGetValue(guid, out int index))
            {
                info = Complete(_entries[index]);
                return true;
            }

            info = default;
            return false;
        }

        /// <summary>The effective enabled state of an object (false for unknown GUIDs).</summary>
        public bool IsEnabled(string guid) => guid != null && _byGuid.TryGetValue(guid, out int index) && _overrides.IsEnabled(_entries[index].Key, _entries[index].Baked);

        /// <summary>
        /// Enables or disables a placed object or a spawn record (RT-61, RT-60): a disabled Merged or Instanced object is
        /// no longer drawn and loses its colliders, a GameObject-mode object is deactivated, and a spawn record despawns
        /// and does not respawn. The state is kept per GUID and re-applied whenever the chunk loads; it is part of
        /// <c>world.State.Capture()</c>. Returns false for unknown GUIDs.
        /// </summary>
        public bool SetEnabled(string guid, bool enabled)
        {
            if (guid == null || !_byGuid.TryGetValue(guid, out int index))
            {
                return false;
            }

            Entry e = _entries[index];
            if (_overrides.Set(e.Key, enabled, e.Baked))
            {
                Push(e, enabled);
                OnEnabledChanged?.Invoke(guid, enabled);
            }

            return true;
        }

        /// <summary>
        /// The live GameObject of a GameObject-mode object or a spawned object, if it is loaded (null otherwise; Merged
        /// and Instanced objects have none).
        /// </summary>
        public GameObject GetInstance(string guid)
        {
            if (guid == null || !_byGuid.TryGetValue(guid, out int index))
            {
                return null;
            }

            Entry e = _entries[index];
            if (e.Record >= 0)
            {
                return _world.Dynamics?.SpawnedInstance(e.Record);
            }

            return _world.GameObjectLayer != null && _world.GameObjectLayer.TryGetInstance(e.Key, out GameObject go) ? go : null;
        }

        /// <summary>Re-applies every override to the loaded layers (after a snapshot restore).</summary>
        internal void ApplyAll(HashSet<ulong> changedKeys)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                if (changedKeys.Contains(e.Key))
                {
                    bool enabled = _overrides.IsEnabled(e.Key, e.Baked);
                    Push(e, enabled);
                    OnEnabledChanged?.Invoke(e.Info.Guid, enabled);
                }
            }
        }

        /// <summary>The GUID of an object key (null if unknown).</summary>
        internal string GuidOf(ulong key)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Key == key)
                {
                    return _entries[i].Info.Guid;
                }
            }

            return null;
        }

        /// <summary>The baked enabled state of an object.</summary>
        internal bool BakedEnabled(string guid) => guid == null || !_byGuid.TryGetValue(guid, out int index) || _entries[index].Baked;

        private void Push(in Entry e, bool enabled)
        {
            if (e.Record >= 0)
            {
                _world.Dynamics?.SetRecordEnabled(e.Record, enabled);
                return;
            }

            _world.ObjectLayer?.SetHidden(e.Key, !enabled);
            _world.ObjectCollisionLayer?.SetHidden(e.Key, !enabled);
            _world.GameObjectLayer?.SetEnabled(e.Key, enabled);
        }

        private WorldObjectInfo Complete(in Entry e)
        {
            WorldObjectInfo info = e.Info;
            info.IsEnabled = _overrides.IsEnabled(e.Key, e.Baked);
            info.IsLoaded = IsLoaded(e);
            return info;
        }

        private bool IsLoaded(in Entry e)
        {
            if (e.Record >= 0)
            {
                return _world.Dynamics != null && _world.Dynamics.SpawnedInstance(e.Record) != null;
            }

            if (e.Info.Mode == ObjectBatchMode.GameObject)
            {
                return _world.GameObjectLayer != null && _world.GameObjectLayer.TryGetInstance(e.Key, out _);
            }

            ChunkStreamer streamer = _world.Streamer;
            return streamer != null && _world.ObjectLayerIndex >= 0 && streamer.GetState(_world.ObjectLayerIndex, _world.Grid.WorldToChunk(e.Info.Bounds.center)) == ChunkState.Active;
        }

        private void Add(Entry e)
        {
            int index = _entries.Count;
            _entries.Add(e);
            _byGuid.Add(e.Info.Guid, index);
            ObjectChunkBaker.ChunkRange(_world.Grid, e.Info.Bounds, out int2 min, out int2 max);
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    var chunk = new ChunkCoord(x, z);
                    if (!_byChunk.TryGetValue(chunk, out List<int> list))
                    {
                        _byChunk.Add(chunk, list = new List<int>(4));
                    }

                    list.Add(index);
                }
            }
        }
    }
}
