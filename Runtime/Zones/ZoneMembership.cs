using System.Collections.Generic;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Zones
{
    /// <summary>
    /// The enter, exit and change logic of a <c>ZoneTracker</c> (T-35, ZN-07), separate from Unity so it can be tested and
    /// reused. Remembers which zones a point is inside. A zone is entered only when the point is at least
    /// <see cref="Hysteresis"/> metres inside its border and left only when it is more than <see cref="Hysteresis"/> metres
    /// outside, so a point jittering around a border raises no events. Allocation-free after the first updates.
    /// </summary>
    public sealed class ZoneMembership
    {
        private readonly List<ZoneDefinition> _inside = new List<ZoneDefinition>();
        private readonly List<ZoneHit> _near = new List<ZoneHit>();
        private readonly List<ZoneDefinition> _left = new List<ZoneDefinition>();
        private readonly List<ZoneDefinition> _entered = new List<ZoneDefinition>();

        /// <summary>Metres of dead band on each side of a border.</summary>
        public float Hysteresis { get; set; } = 1f;

        /// <summary>The highest-priority zone the point is inside, or null.</summary>
        public ZoneDefinition Current { get; private set; }

        /// <summary>Every zone the point is inside, highest priority first.</summary>
        public IReadOnlyList<ZoneDefinition> Inside => _inside;

        /// <summary>A zone was entered.</summary>
        public event System.Action<ZoneDefinition> Entered;

        /// <summary>A zone was left.</summary>
        public event System.Action<ZoneDefinition> Exited;

        /// <summary>The highest-priority zone changed (previous, current; either may be null).</summary>
        public event System.Action<ZoneDefinition, ZoneDefinition> Changed;

        /// <summary>Forgets everything without raising events (a new world, a teleport you do not want to report).</summary>
        public void Reset()
        {
            _inside.Clear();
            Current = null;
        }

        /// <summary>
        /// Moves the point to <paramref name="position"/> and raises the events: exits first, then entries (highest
        /// priority first), then a change of the primary zone.
        /// </summary>
        public void Update(ZoneIndex index, float3 position)
        {
            float margin = math.max(0f, Hysteresis);
            index.GetZonesNear(position, margin, _near);
            _left.Clear();
            _entered.Clear();
            for (int i = _inside.Count - 1; i >= 0; i--)
            {
                ZoneDefinition z = _inside[i];
                if (!IsInside(z, wasInside: true, margin))
                {
                    _inside.RemoveAt(i);
                    _left.Add(z);
                }
            }

            for (int i = 0; i < _near.Count; i++)
            {
                ZoneHit hit = _near[i];
                if (!_inside.Contains(hit.Zone) && hit.Distance <= -margin)
                {
                    _inside.Add(hit.Zone);
                    _entered.Add(hit.Zone);
                }
            }

            // Keep the inside list in priority order (the near list is sorted).
            if (_entered.Count > 0 || _left.Count > 0)
            {
                _inside.Sort(CompareInside);
            }

            ZoneDefinition previous = Current;
            Current = _inside.Count > 0 ? _inside[0] : null;
            foreach (ZoneDefinition z in _left)
            {
                Exited?.Invoke(z);
            }

            foreach (ZoneDefinition z in _entered)
            {
                Entered?.Invoke(z);
            }

            if (!ReferenceEquals(previous, Current))
            {
                Changed?.Invoke(previous, Current);
            }

            bool IsInside(ZoneDefinition zone, bool wasInside, float m)
            {
                for (int i = 0; i < _near.Count; i++)
                {
                    if (ReferenceEquals(_near[i].Zone, zone))
                    {
                        return wasInside ? _near[i].Distance <= m : _near[i].Distance <= -m;
                    }
                }

                return false;
            }
        }

        private static int CompareInside(ZoneDefinition a, ZoneDefinition b)
        {
            int c = b.Priority.CompareTo(a.Priority);
            return c != 0 ? c : a.Index.CompareTo(b.Index);
        }
    }

    /// <summary>
    /// The mixing logic of <c>ZoneAmbience</c> (T-35, ZN-08, WE-07): one fade per sound, the wanted one rising and every other
    /// falling at the same rate, so a crossfade always sums to 1 and no value jumps by more than <c>dt / fadeSeconds</c> per step
    /// (no clicks).
    /// </summary>
    public sealed class AmbienceMixer
    {
        private float[] _fades = System.Array.Empty<float>();

        /// <summary>Seconds a sound needs for a full fade in or out.</summary>
        public float FadeSeconds { get; set; } = 2f;

        /// <summary>The current fade (0 to 1) of every sound.</summary>
        public IReadOnlyList<float> Fades => _fades;

        /// <summary>Sets the number of sounds; existing fades are kept.</summary>
        public void Resize(int count)
        {
            if (count != _fades.Length)
            {
                System.Array.Resize(ref _fades, count);
            }
        }

        /// <summary>Moves the fades towards "only <paramref name="wanted"/> plays" (-1 fades everything out).</summary>
        public void Step(int wanted, float dt)
        {
            float step = FadeSeconds > 1e-4f ? dt / FadeSeconds : 1f;
            for (int i = 0; i < _fades.Length; i++)
            {
                _fades[i] = i == wanted ? math.min(1f, _fades[i] + step) : math.max(0f, _fades[i] - step);
            }
        }

        /// <summary>The fade of one sound.</summary>
        public float Fade(int index) => _fades[index];
    }
}
