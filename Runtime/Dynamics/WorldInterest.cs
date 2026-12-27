using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Dynamics
{
    /// <summary>
    /// An additional interest source (T-32, DY-06): a cutscene camera, a vehicle, a remote player. The world loads around
    /// it with its own radii; with <see cref="LookAheadSeconds"/> above 0 its velocity also loads ahead in the direction
    /// of travel (DY-07).
    /// </summary>
    [AddComponentMenu("Geoshift/World Interest")]
    public sealed class WorldInterest : MonoBehaviour, IInterestSource
    {
        [SerializeField, Tooltip("Radii of this source.")]
        private LayerRadii _radii = LayerRadii.Default;
        [SerializeField, Min(0f), Tooltip("Seconds of travel to load ahead (vehicles, flight); 0 for none.")]
        private float _lookAheadSeconds;

        private DynamicsSystem _system;
        private Vector3 _lastPosition;
        private float _lastTime = -1f;

        /// <summary>Radii of this source.</summary>
        public LayerRadii Radii { get => _radii; set => _radii = value; }

        /// <summary>Seconds of travel loaded ahead (DY-07).</summary>
        public float LookAheadSeconds { get => _lookAheadSeconds; set => _lookAheadSeconds = Mathf.Max(0f, value); }

        /// <summary>Velocity estimated from the last two updates (or the rigidbody's).</summary>
        public float3 Velocity { get; private set; }

        /// <summary>The look-ahead point source (active while moving with look-ahead on).</summary>
        public IInterestSource LookAhead { get; private set; }

        /// <inheritdoc/>
        public float3 Position => transform.position;

        /// <inheritdoc/>
        public float3 Forward => transform.forward;

        /// <inheritdoc/>
        public bool IsActive => isActiveAndEnabled;

        private float3 WorldPosition => _system != null && _system.Origin != null ? _system.Origin.ToWorld(transform.position) : (float3)transform.position;

        /// <summary>Updates the velocity and the look-ahead point (called by the world each frame).</summary>
        public void UpdateVelocity(float time)
        {
            var body = GetComponent<Rigidbody>();
            if (body != null && !body.isKinematic)
            {
                Velocity = body.linearVelocity;
            }
            else if (_lastTime >= 0f && time > _lastTime)
            {
                Velocity = (WorldPosition - (float3)_lastPosition) / (time - _lastTime);
            }

            // World coordinates, so an origin shift that moves this object is no motion (T-43).
            _lastPosition = WorldPosition;
            _lastTime = time;
            if (LookAhead is PointInterestSource ahead)
            {
                ahead.Radii = _radii;
                ahead.Position = Position + Velocity * _lookAheadSeconds;
                ahead.IsActive = IsActive && _lookAheadSeconds > 0f && math.lengthsq(Velocity) > 1f;
            }
        }

        internal void Attach(DynamicsSystem system)
        {
            _system = system;
            LookAhead ??= new PointInterestSource(Position, _radii) { IsActive = false };
        }

        private void OnEnable()
        {
            if (_system == null && Application.isPlaying)
            {
                DynamicsHub hub = FindAnyObjectByType<DynamicsHub>();
                hub?.System?.AddInterest(this);
            }
        }

        private void OnDisable()
        {
            _system?.RemoveInterest(this);
            _system = null;
        }
    }
}
