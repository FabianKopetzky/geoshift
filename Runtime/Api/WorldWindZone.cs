using LowPolyWorldbuilder.Wind;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// A local wind zone (T-27, WI-01): a box, a sphere or a global override that changes the wind of every loaded world.
    /// The wind blows along the component's forward axis (rotate the GameObject to aim it); a box takes the transform's
    /// rotation too. Zones fade out over <see cref="Falloff"/> metres, so crossing the border changes the animation smoothly.
    /// </summary>
    /// <remarks>
    /// While enabled, the zone is registered with each loaded world's <see cref="WindSystem"/>; worlds loaded later find it
    /// when they start. The editor's wind preview finds zones itself. Scale is ignored: set <see cref="Size"/> and
    /// <see cref="Radius"/>.
    /// </remarks>
    [ExecuteAlways]
    [AddComponentMenu("Low Poly Worldbuilder/World Wind Zone")]
    public sealed class WorldWindZone : MonoBehaviour, IWindZoneSource
    {
        [SerializeField, Tooltip("Box, sphere, or global (everywhere).")] private WindZoneShape _shape = WindZoneShape.Box;
        [SerializeField, Tooltip("Size of a box zone in metres.")] private Vector3 _size = new Vector3(20f, 20f, 20f);
        [SerializeField, Min(0f), Tooltip("Radius of a sphere zone in metres.")] private float _radius = 10f;
        [SerializeField, Min(0f), Tooltip("Distance outside the volume over which the zone fades out (metres).")] private float _falloff = 5f;
        [SerializeField, Range(0f, 8f), Tooltip("Strength of the zone's wind along the forward axis.")] private float _strength = 1f;
        [SerializeField, Range(0f, 40f), Tooltip("Speed at which gusts travel (m/s).")] private float _speed = 4f;
        [SerializeField, Range(0f, 2f), Tooltip("Sideways variation (share of the strength).")] private float _turbulence = 0.3f;
        [SerializeField, Range(0f, 2f), Tooltip("How strongly gusts vary the strength.")] private float _gust = 0.5f;
        [SerializeField, Tooltip("Zones apply from low to high priority; above the zone limit the lowest are dropped.")] private int _priority;
        [SerializeField, Tooltip("Additive adds to the wind beneath; Override replaces it.")] private WindBlendMode _blend = WindBlendMode.Override;

        /// <summary>Volume of the zone.</summary>
        public WindZoneShape Shape { get => _shape; set => _shape = value; }

        /// <summary>Size of a box zone in metres.</summary>
        public Vector3 Size { get => _size; set => _size = Vector3.Max(value, Vector3.zero); }

        /// <summary>Radius of a sphere zone in metres.</summary>
        public float Radius { get => _radius; set => _radius = math.max(0f, value); }

        /// <summary>Fade distance outside the volume in metres.</summary>
        public float Falloff { get => _falloff; set => _falloff = math.max(0f, value); }

        /// <summary>Strength of the zone's wind.</summary>
        public float Strength { get => _strength; set => _strength = math.max(0f, value); }

        /// <summary>Gust travel speed in metres per second.</summary>
        public float Speed { get => _speed; set => _speed = math.max(0f, value); }

        /// <summary>Sideways variation, as a share of the strength.</summary>
        public float Turbulence { get => _turbulence; set => _turbulence = math.max(0f, value); }

        /// <summary>Gust pulse amount.</summary>
        public float Gust { get => _gust; set => _gust = math.max(0f, value); }

        /// <summary>Order of application and of dropping above the zone limit.</summary>
        public int Priority { get => _priority; set => _priority = value; }

        /// <summary>Additive or override.</summary>
        public WindBlendMode Blend { get => _blend; set => _blend = value; }

        /// <inheritdoc/>
        public bool IsZoneActive => isActiveAndEnabled;

        /// <inheritdoc/>
        public WindZoneData Zone
        {
            get
            {
                Transform t = transform;
                return new WindZoneData
                {
                    Shape = _shape, Center = t.position, Rotation = t.rotation,
                    HalfExtents = _shape == WindZoneShape.Sphere ? new float3(_radius, _radius, _radius) : (float3)_size * 0.5f,
                    Falloff = _falloff, Direction = t.forward, Strength = _strength, Speed = _speed, Turbulence = _turbulence, Gust = _gust,
                    Priority = _priority, Blend = _blend,
                };
            }
        }

        private void OnEnable()
        {
            foreach (WorldInstance world in WorldManager.Instances)
            {
                world.Wind.AddZone(this);
            }
        }

        private void OnDisable()
        {
            foreach (WorldInstance world in WorldManager.Instances)
            {
                world.Wind.RemoveZone(this);
            }
        }

        private void OnValidate()
        {
            _size = Vector3.Max(_size, Vector3.zero);
        }

        private void OnDrawGizmos() => DrawGizmo(0.35f);

        private void OnDrawGizmosSelected() => DrawGizmo(1f);

        private void DrawGizmo(float alpha)
        {
            var color = new Color(0.45f, 0.85f, 1f, alpha);
            Gizmos.color = color;
            Transform t = transform;
            switch (_shape)
            {
                case WindZoneShape.Box:
                    Gizmos.matrix = Matrix4x4.TRS(t.position, t.rotation, Vector3.one);
                    Gizmos.DrawWireCube(Vector3.zero, _size);
                    if (_falloff > 0f && alpha >= 1f)
                    {
                        Gizmos.color = new Color(color.r, color.g, color.b, 0.25f);
                        Gizmos.DrawWireCube(Vector3.zero, _size + Vector3.one * (2f * _falloff));
                    }

                    Gizmos.matrix = Matrix4x4.identity;
                    break;
                case WindZoneShape.Sphere:
                    Gizmos.DrawWireSphere(t.position, _radius);
                    if (_falloff > 0f && alpha >= 1f)
                    {
                        Gizmos.color = new Color(color.r, color.g, color.b, 0.25f);
                        Gizmos.DrawWireSphere(t.position, _radius + _falloff);
                    }

                    break;
            }

            // Direction arrow, its length growing with the strength.
            Gizmos.color = color;
            Vector3 from = t.position;
            Vector3 to = from + t.forward * (2f + 3f * _strength);
            Gizmos.DrawLine(from, to);
            Vector3 side = t.right * 0.6f, back = -t.forward * 1f;
            Gizmos.DrawLine(to, to + back + side);
            Gizmos.DrawLine(to, to + back - side);
        }
    }
}
