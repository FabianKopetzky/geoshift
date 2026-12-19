using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Streaming
{
    /// <summary>
    /// Something content streams around (a player, a camera, a teleport target). Each source has its own radii per
    /// layer; the streamer loads the union of all sources (RT-11).
    /// </summary>
    public interface IInterestSource
    {
        /// <summary>Position in Unity space (what transforms report; see <see cref="InterestSet.WorldPosition"/>).</summary>
        float3 Position { get; }

        /// <summary>View direction, used to prioritise chunks ahead (RT-14). Zero means no preference.</summary>
        float3 Forward { get; }

        /// <summary>Radii of this source.</summary>
        LayerRadii Radii { get; }

        /// <summary>False ignores the source for now.</summary>
        bool IsActive { get; }
    }

    /// <summary>An interest source at a settable position.</summary>
    public sealed class PointInterestSource : IInterestSource
    {
        /// <summary>Creates a source.</summary>
        public PointInterestSource(float3 position, LayerRadii radii)
        {
            Position = position;
            Radii = radii;
        }

        /// <inheritdoc/>
        public float3 Position { get; set; }

        /// <inheritdoc/>
        public float3 Forward { get; set; }

        /// <inheritdoc/>
        public LayerRadii Radii { get; set; }

        /// <inheritdoc/>
        public bool IsActive { get; set; } = true;
    }

    /// <summary>An interest source that follows a transform (a camera or a player); inactive once the transform is destroyed.</summary>
    public sealed class TransformInterestSource : IInterestSource
    {
        private readonly Transform _transform;

        /// <summary>Creates a source following <paramref name="transform"/>.</summary>
        public TransformInterestSource(Transform transform, LayerRadii radii)
        {
            _transform = transform;
            Radii = radii;
        }

        /// <summary>The followed transform.</summary>
        public Transform Transform => _transform;

        /// <inheritdoc/>
        public float3 Position => _transform != null ? (float3)_transform.position : float3.zero;

        /// <inheritdoc/>
        public float3 Forward => _transform != null ? (float3)_transform.forward : float3.zero;

        /// <inheritdoc/>
        public LayerRadii Radii { get; set; }

        /// <inheritdoc/>
        public bool IsActive => _transform != null && _transform.gameObject.activeInHierarchy;
    }

    /// <summary>The interest sources of a world (union of their areas).</summary>
    public sealed class InterestSet
    {
        private readonly List<IInterestSource> _sources = new List<IInterestSource>(4);

        /// <summary>Number of sources (active or not).</summary>
        public int Count => _sources.Count;

        /// <summary>Source by index.</summary>
        public IInterestSource this[int index] => _sources[index];

        /// <summary>Incremented whenever a source is added or removed.</summary>
        public int Version { get; private set; }

        /// <summary>
        /// The world's floating origin (T-43): sources report Unity-space positions, streaming works in absolute world
        /// coordinates. Null means no origin (Unity space is world space).
        /// </summary>
        public OriginFrame Origin { get; set; }

        /// <summary>A source's position in absolute world coordinates (its Unity-space position plus the origin offset).</summary>
        public float3 WorldPosition(IInterestSource source) => Origin != null ? Origin.ToWorld(source.Position) : source.Position;

        /// <summary>The world position of the source at <paramref name="index"/>.</summary>
        public float3 WorldPosition(int index) => WorldPosition(_sources[index]);

        /// <summary>Adds a source. Ignored if already present.</summary>
        public void Add(IInterestSource source)
        {
            if (source != null && !_sources.Contains(source))
            {
                _sources.Add(source);
                Version++;
            }
        }

        /// <summary>Removes a source.</summary>
        public bool Remove(IInterestSource source)
        {
            bool removed = _sources.Remove(source);
            Version += removed ? 1 : 0;
            return removed;
        }

        /// <summary>Removes every source.</summary>
        public void Clear()
        {
            _sources.Clear();
            Version++;
        }
    }
}
