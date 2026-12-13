using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Events;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// Raises events when a transform (typically the player or camera) enters or leaves zones (T-35, ZN-07). Add it to any
    /// GameObject: it follows <see cref="Target"/> (this transform by default) in the first loaded world and checks
    /// <see cref="Interval"/> seconds apart. A <see cref="Hysteresis"/> band of a few metres around each border keeps a
    /// target that jitters on a border from raising events: a zone is entered when the target is that far inside and left
    /// when it is that far outside, so every crossing gives exactly one entered and one exited event.
    /// </summary>
    /// <remarks>
    /// The component lives in the root API because it finds the world through <see cref="WorldManager"/> (the Zones module
    /// may not depend on it; DECISIONS T35-1). C# events carry the zone; the UnityEvents carry zone names so they can be
    /// wired in the inspector. Reacts to a world that loads later and resets when its world unloads.
    /// </remarks>
    [AddComponentMenu("Low Poly Worldbuilder/Zone Tracker")]
    public sealed class ZoneTracker : MonoBehaviour
    {
        [SerializeField, Tooltip("The transform to follow; empty uses this GameObject.")] private Transform _target;
        [SerializeField, Min(0f), Tooltip("Seconds between checks (0 checks every frame).")] private float _interval = 0.1f;
        [SerializeField, Min(0f), Tooltip("Metres a target must be inside a border to enter and outside it to leave.")] private float _hysteresis = 1f;
        [SerializeField] private UnityEvent<string> _onZoneEntered = new UnityEvent<string>();
        [SerializeField] private UnityEvent<string> _onZoneExited = new UnityEvent<string>();
        [SerializeField, Tooltip("Previous and current zone name (empty when none).")] private UnityEvent<string, string> _onZoneChanged = new UnityEvent<string, string>();

        private readonly ZoneMembership _membership = new ZoneMembership();
        private ZoneIndex _fixedIndex;
        private ZoneIndex _lastIndex;
        private float _nextCheck;
        private bool _wired;

        /// <summary>The followed transform (this one if unset).</summary>
        public Transform Target { get => _target != null ? _target : transform; set => _target = value; }

        /// <summary>Seconds between checks.</summary>
        public float Interval { get => _interval; set => _interval = Mathf.Max(0f, value); }

        /// <summary>Dead band around borders in metres.</summary>
        public float Hysteresis { get => _hysteresis; set => _hysteresis = Mathf.Max(0f, value); }

        /// <summary>The highest-priority zone the target is inside, or null.</summary>
        public ZoneDefinition Current => _membership.Current;

        /// <summary>Every zone the target is inside, highest priority first.</summary>
        public System.Collections.Generic.IReadOnlyList<ZoneDefinition> Inside => _membership.Inside;

        /// <summary>The inspector-wired event raised with the zone's name when a zone is entered.</summary>
        public UnityEvent<string> EnteredEvent => _onZoneEntered;

        /// <summary>The inspector-wired event raised with the zone's name when a zone is left.</summary>
        public UnityEvent<string> ExitedEvent => _onZoneExited;

        /// <summary>The inspector-wired event raised with the previous and current zone names (empty for none).</summary>
        public UnityEvent<string, string> ChangedEvent => _onZoneChanged;

        /// <summary>A zone was entered.</summary>
        public event System.Action<ZoneDefinition> OnZoneEntered;

        /// <summary>A zone was left.</summary>
        public event System.Action<ZoneDefinition> OnZoneExited;

        /// <summary>The highest-priority zone changed (previous, current; either may be null).</summary>
        public event System.Action<ZoneDefinition, ZoneDefinition> OnZoneChanged;

        /// <summary>Answers from this index instead of the first loaded world (tests, custom setups). Null goes back to the world.</summary>
        public void UseIndex(ZoneIndex index) => _fixedIndex = index;

        private void Awake() => Wire();

        private void Wire()
        {
            if (_wired)
            {
                return;
            }

            _wired = true;
            _membership.Entered += z =>
            {
                OnZoneEntered?.Invoke(z);
                _onZoneEntered.Invoke(z.Name);
            };
            _membership.Exited += z =>
            {
                OnZoneExited?.Invoke(z);
                _onZoneExited.Invoke(z.Name);
            };
            _membership.Changed += (a, b) =>
            {
                OnZoneChanged?.Invoke(a, b);
                _onZoneChanged.Invoke(a != null ? a.Name : "", b != null ? b.Name : "");
            };
        }

        private void Update()
        {
            if (Time.time >= _nextCheck)
            {
                _nextCheck = Time.time + _interval;
                Poll();
            }
        }

        /// <summary>Checks the target's position now (called by <c>Update</c>; tests call it directly).</summary>
        public void Poll()
        {
            Wire(); // Awake does not run for a component added in Edit Mode
            ZoneIndex index = _fixedIndex;
            if (index == null && WorldManager.Instances.Count > 0)
            {
                index = WorldManager.Instances[0].Zones;
            }

            if (index == null)
            {
                return;
            }

            if (!ReferenceEquals(index, _lastIndex))
            {
                _membership.Reset(); // another world: the old zones mean nothing
                _lastIndex = index;
            }

            _membership.Hysteresis = _hysteresis;
            _membership.Update(index, Target.position);
        }
    }
}
