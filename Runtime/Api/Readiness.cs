using System;
using Unity.Mathematics;

namespace LowPolyWorldbuilder
{
    /// <summary>What must be loaded for an area to count as ready (RT-12).</summary>
    [Flags]
    public enum ReadyFlags
    {
        /// <summary>Nothing (always ready).</summary>
        None = 0,

        /// <summary>Terrain meshes are visible.</summary>
        Visual = 1,

        /// <summary>Terrain colliders exist (safe to place physics objects or the player).</summary>
        Collision = 2,

        /// <summary>Terrain visuals and collision.</summary>
        All = Visual | Collision,
    }

    /// <summary>
    /// Watches an area of a world and raises <see cref="OnAreaReady"/> when everything named by <see cref="Flags"/> is
    /// loaded there (RT-12). Create it with <see cref="WorldInstance.WatchArea"/>; dispose it to stop watching. Move it
    /// with <see cref="Position"/> (for example to follow a teleport target).
    /// </summary>
    /// <remarks>
    /// The event is raised on the main thread from the world's streaming tick each time the area changes from not ready
    /// to ready, and once right away if it is ready when created. Collision is only loaded within the collision radius
    /// of an interest source, so keep <see cref="Radius"/> inside it when watching collision.
    /// </remarks>
    public sealed class AreaWatch : IDisposable
    {
        private float3 _position;
        private float _radius;
        private ReadyFlags _flags;

        internal AreaWatch(WorldInstance world, float3 position, float radius, ReadyFlags flags)
        {
            World = world;
            _position = position;
            _radius = radius;
            _flags = flags;
            Dirty = true;
        }

        /// <summary>Raised when the area becomes ready.</summary>
        public event Action<AreaWatch> OnAreaReady;

        /// <summary>The world watched (null after <see cref="Dispose"/>).</summary>
        public WorldInstance World { get; private set; }

        /// <summary>Centre of the area.</summary>
        public float3 Position
        {
            get => _position;
            set
            {
                _position = value;
                Dirty = true;
            }
        }

        /// <summary>Radius of the area in metres (horizontal).</summary>
        public float Radius
        {
            get => _radius;
            set
            {
                _radius = value;
                Dirty = true;
            }
        }

        /// <summary>What must be loaded.</summary>
        public ReadyFlags Flags
        {
            get => _flags;
            set
            {
                _flags = value;
                Dirty = true;
            }
        }

        /// <summary>True while the area is ready (as of the last streaming tick).</summary>
        public bool IsReady { get; private set; }

        internal bool Dirty { get; set; }

        /// <summary>Stops watching.</summary>
        public void Dispose()
        {
            World?.RemoveWatch(this);
            World = null;
            OnAreaReady = null;
        }

        internal void Evaluate()
        {
            Dirty = false;
            bool ready = World != null && World.IsAreaReady(_position, _radius, _flags);
            bool became = ready && !IsReady;
            IsReady = ready;
            if (became)
            {
                OnAreaReady?.Invoke(this);
                World?.Events.RaiseAreaReady(this);
            }
        }
    }
}
