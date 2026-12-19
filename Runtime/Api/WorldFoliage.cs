using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Foliage;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// Foliage queries and runtime removal of a loaded world (T-33, RT-51, RT-60, FO-36). Use <c>world.Foliage</c>.
    /// </summary>
    /// <remarks>
    /// <see cref="QueryFoliage"/> answers from loaded foliage only: chunks beyond the foliage radius, and types beyond
    /// their draw distance, are not resident. Removals are kept per chunk and re-applied whenever a chunk loads; they are
    /// part of <c>world.State.Capture()</c>.
    /// </remarks>
    public sealed class WorldFoliage
    {
        private readonly WorldInstance _world;
        private readonly FoliageRemovals _removals;
        private readonly IReadOnlyList<FoliageType> _types;

        internal WorldFoliage(WorldInstance world, FoliageRemovals removals, IReadOnlyList<FoliageType> types)
        {
            _world = world;
            _removals = removals;
            _types = types ?? Array.Empty<FoliageType>();
        }

        /// <summary>Removed instances.</summary>
        public int RemovedCount => _removals.Count;

        /// <summary>The world's foliage types (index = <see cref="FoliageHit.Type"/>).</summary>
        public IReadOnlyList<FoliageType> Types => _types;

        /// <summary>Raised after an instance was removed (true) or restored (false).</summary>
        public event Action<FoliageInstanceId, bool> OnChanged;

        /// <summary>
        /// Adds the loaded instances within <paramref name="radius"/> (XZ) of a position to <paramref name="results"/>,
        /// of one type or of any (null), and returns how many were added. Loaded foliage only (see remarks).
        /// </summary>
        public int QueryFoliage(Vector3 position, float radius, FoliageType type, List<FoliageHit> results)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            int before = results.Count;
            int typeIndex = type != null ? IndexOf(type) : -1;
            if (type != null && typeIndex < 0)
            {
                return 0;
            }

            // Instances are in world coordinates; positions in and out are Unity space (T-43).
            _world.FoliageLayer?.Query(_world.Origin.Frame.ToWorld(position), radius, typeIndex, results);
            for (int i = before; i < results.Count && !_world.Origin.Frame.IsIdentity; i++)
            {
                FoliageHit hit = results[i];
                hit.Position = _world.Origin.Frame.ToUnity(hit.Position);
                results[i] = hit;
            }

            return results.Count - before;
        }

        /// <summary>The instance a foliage collider belongs to (for example a raycast hit on a tree).</summary>
        public bool TryGetInstance(Collider collider, out FoliageInstanceId id)
        {
            if (_world.FoliageCollisionLayer != null && _world.FoliageCollisionLayer.TryGetInstance(collider, out var chunk, out int index, out _, out _))
            {
                id = new FoliageInstanceId(chunk, index);
                return true;
            }

            id = default;
            return false;
        }

        /// <summary>True if an instance is removed.</summary>
        public bool IsRemoved(FoliageInstanceId id) => _removals.Contains(id.Chunk, id.Index);

        /// <summary>
        /// Removes an instance (a chopped tree): it disappears at once and stays removed across chunk reloads and
        /// snapshots; its colliders go with it. False if it was already removed.
        /// </summary>
        public bool Remove(FoliageInstanceId id)
        {
            int type = -1;
            float3 position = default;
            bool known = (_world.FoliageLayer != null && _world.FoliageLayer.TryGetInstance(id.Chunk, id.Index, out type, out position)) ||
                         (_world.FoliageCollisionLayer != null && _world.FoliageCollisionLayer.TryGetInstance(id.Chunk, id.Index, out type, out position));
            var removal = new FoliageRemoval { Index = id.Index, Type = known ? type : -1, Position = position, Verified = known ? 1 : 0 };
            if (!_removals.Add(id.Chunk, removal))
            {
                return false;
            }

            _world.FoliageLayer?.HideInstance(id.Chunk, id.Index);
            _world.FoliageCollisionLayer?.SetHidden(id.Chunk, id.Index, true);
            OnChanged?.Invoke(id, true);
            return true;
        }

        /// <summary>
        /// Restores a removed instance: its chunk's foliage is rebuilt in the background (only that chunk) and its
        /// colliders come back. False if it was not removed.
        /// </summary>
        public bool Restore(FoliageInstanceId id)
        {
            if (!_removals.Remove(id.Chunk, id.Index))
            {
                return false;
            }

            _world.FoliageLayer?.Refresh(id.Chunk);
            _world.FoliageCollisionLayer?.SetHidden(id.Chunk, id.Index, false);
            OnChanged?.Invoke(id, false);
            return true;
        }

        /// <summary>The type index of a foliage type (-1 if the world does not use it).</summary>
        public int IndexOf(FoliageType type)
        {
            for (int i = 0; i < _types.Count; i++)
            {
                if (_types[i] == type)
                {
                    return i;
                }
            }

            return -1;
        }

        internal int IndexOfName(string name)
        {
            for (int i = 0; i < _types.Count; i++)
            {
                if (_types[i] != null && _types[i].name == name)
                {
                    return i;
                }
            }

            return -1;
        }

        internal string NameOf(int type) => (uint)type < (uint)_types.Count && _types[type] != null ? _types[type].name : null;
    }
}
