using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Dynamics
{
    /// <summary>
    /// Registers a GameObject with the loaded world as a dynamic object (T-32, DY-01): it keeps its own life in its own
    /// scene, but the world tracks the chunk it stands in, applies its unload policy and holds it until the terrain
    /// collision under it is ready. Spawned objects are authored in the World Scene and baked as spawn records instead.
    /// The equivalent code path is <c>WorldInstance.Dynamics.Register</c>.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Geoshift/World Dynamic")]
    public sealed class WorldDynamic : MonoBehaviour
    {
        [SerializeField, HideInInspector] private string _guid = "";
        [SerializeField, Tooltip("Spawned: authored here and spawned with its home chunk. Tracked: registered at runtime. Independent: never affected by streaming.")]
        private DynamicMode _mode = DynamicMode.Tracked;
        [SerializeField, Tooltip("Use the Dynamic Profile's policy for this mode (Freeze for Tracked, Despawn for Spawned).")]
        private bool _useProfilePolicy = true;
        [SerializeField, Tooltip("What happens when the object's chunk would unload.")]
        private UnloadPolicy _policy = UnloadPolicy.Freeze;
        [SerializeField, Tooltip("Keep Chunk Loaded: keep only collision, or everything.")]
        private PinDetail _pinDetail = PinDetail.Collision;
        [SerializeField, Tooltip("Hold the object (kinematic) until the terrain collision under it is loaded, after spawn, reload and teleport (DY-05).")]
        private bool _needsTerrainCollision = true;
        [SerializeField, Tooltip("Despawn: come back at the home position when the home chunk loads again.")]
        private bool _respawnAtHome = true;
        [SerializeField, TextArea, Tooltip("Spawned: parameters handed to IWorldPersistent.RestoreState on the first spawn.")]
        private string _parameters = "";

        /// <summary>Stable identifier of a Spawned object (32 hex digits).</summary>
        public string Guid => _guid;

        /// <summary>Binding mode.</summary>
        public DynamicMode Mode { get => _mode; set => _mode = value; }

        /// <summary>True to use the profile's policy for the mode instead of <see cref="Policy"/>.</summary>
        public bool UseProfilePolicy { get => _useProfilePolicy; set => _useProfilePolicy = value; }

        /// <summary>The object's own unload policy (when <see cref="UseProfilePolicy"/> is off).</summary>
        public UnloadPolicy Policy { get => _policy; set => _policy = value; }

        /// <summary>Detail kept by Keep Chunk Loaded.</summary>
        public PinDetail PinDetail { get => _pinDetail; set => _pinDetail = value; }

        /// <summary>Held until the terrain collision under it is ready (DY-05).</summary>
        public bool NeedsTerrainCollision { get => _needsTerrainCollision; set => _needsTerrainCollision = value; }

        /// <summary>Respawn at home after a despawn.</summary>
        public bool RespawnAtHome { get => _respawnAtHome; set => _respawnAtHome = value; }

        /// <summary>Authored parameters of a Spawned object.</summary>
        public string Parameters { get => _parameters; set => _parameters = value ?? ""; }

        /// <summary>The world system this object is registered with, or null.</summary>
        public DynamicsSystem System { get; internal set; }

        /// <summary>Gives the object a GUID if it has none. Returns true if it changed.</summary>
        public bool EnsureGuid()
        {
            if (!string.IsNullOrEmpty(_guid))
            {
                return false;
            }

            _guid = System_NewGuid();
            return true;
        }

        /// <summary>Replaces the GUID (duplicated objects in the editor).</summary>
        public void RegenerateGuid() => _guid = System_NewGuid();

        private static string System_NewGuid() => global::System.Guid.NewGuid().ToString("N");

        private void Reset() => EnsureGuid();

        private void OnEnable()
        {
            if (System == null && Application.isPlaying)
            {
                DynamicsHub hub = FindAnyObjectByType<DynamicsHub>();
                hub?.System?.Register(this);
            }
        }

        private void OnDisable()
        {
            if (System != null && !System.IsHolding(this))
            {
                System.Unregister(this);
            }
        }
    }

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

    /// <summary>
    /// Hidden component on a loaded world's runtime root: lets <see cref="WorldDynamic"/> and <see cref="WorldInterest"/>
    /// components find the world's <see cref="DynamicsSystem"/> without static state.
    /// </summary>
    [AddComponentMenu("")]
    public sealed class DynamicsHub : MonoBehaviour
    {
        /// <summary>The world's dynamics.</summary>
        public DynamicsSystem System { get; internal set; }
    }
}
