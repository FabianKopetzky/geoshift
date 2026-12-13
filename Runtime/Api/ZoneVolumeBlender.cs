using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// Blends URP Volumes by zone membership (T-35, ZN-09). Each entry names a zone and the Volume that should apply there;
    /// the blender sets the Volume's <c>weight</c> from the zone's share at the followed position. Shares follow the zone stack
    /// (the highest-priority zone first, then the next one with what is left), so a child zone replaces its parent's look and a
    /// feathered border fades one look into the other smoothly. An entry may also carry a <see cref="VolumeProfile"/>, which is
    /// assigned to its Volume at start (so the zone drives a profile without a profile-less Volume in the scene).
    /// </summary>
    [AddComponentMenu("Low Poly Worldbuilder/Zone Volume Blender")]
    public sealed class ZoneVolumeBlender : MonoBehaviour
    {
        /// <summary>One zone and the look that applies in it.</summary>
        [Serializable]
        public sealed class Entry
        {
            /// <summary>Name of the zone (the first zone with that name is used).</summary>
            public string ZoneName = "";

            /// <summary>The Volume whose weight follows the zone.</summary>
            public Volume Volume;

            /// <summary>Optional profile assigned to <see cref="Volume"/> at start.</summary>
            public VolumeProfile Profile;

            /// <summary>The weight the Volume has at full membership.</summary>
            [Range(0f, 1f)] public float MaxWeight = 1f;
        }

        [SerializeField, Tooltip("The transform whose position decides; empty uses the main camera.")] private Transform _target;
        [SerializeField] private List<Entry> _entries = new List<Entry>();
        [SerializeField, Min(0f), Tooltip("Seconds a weight needs to go from 0 to 1 (0 follows the zones exactly). Smooths teleports and hard borders.")]
        private float _fadeSeconds = 0.3f;

        private readonly List<ZoneDefinition> _zones = new List<ZoneDefinition>();
        private float[] _targets = Array.Empty<float>();
        private float[] _current = Array.Empty<float>();
        private ZoneIndex _fixedIndex;
        private ZoneIndex _boundIndex;

        /// <summary>The followed transform (the main camera if unset).</summary>
        public Transform Target { get => _target; set => _target = value; }

        /// <summary>The entries.</summary>
        public List<Entry> Entries => _entries;

        /// <summary>Seconds for a full fade.</summary>
        public float FadeSeconds { get => _fadeSeconds; set => _fadeSeconds = Mathf.Max(0f, value); }

        /// <summary>Answers from this index instead of the first loaded world.</summary>
        public void UseIndex(ZoneIndex index) => _fixedIndex = index;

        /// <summary>Forgets the cached zone lookups (call after changing the entries in code).</summary>
        public void Invalidate() => _boundIndex = null;

        private void Start()
        {
            foreach (Entry e in _entries)
            {
                if (e.Volume != null && e.Profile != null)
                {
                    e.Volume.sharedProfile = e.Profile;
                }
            }
        }

        private void Update()
        {
            Transform t = _target != null ? _target : (Camera.main != null ? Camera.main.transform : null);
            if (t != null)
            {
                Evaluate(t.position, Time.deltaTime);
            }
        }

        /// <summary>Sets every Volume's weight for <paramref name="position"/>; <paramref name="deltaTime"/> drives the fade (0 or less jumps).</summary>
        public void Evaluate(float3 position, float deltaTime)
        {
            ZoneIndex index = _fixedIndex;
            if (index == null && WorldManager.Instances.Count > 0)
            {
                index = WorldManager.Instances[0].Zones;
            }

            if (index == null)
            {
                return;
            }

            if (!ReferenceEquals(index, _boundIndex) || _zones.Count != _entries.Count)
            {
                Bind(index);
            }

            index.GetStackWeights(position, _zones, _targets);
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                float target = _zones[i] != null ? _targets[i] * e.MaxWeight : 0f;
                _current[i] = _fadeSeconds > 1e-4f && deltaTime > 0f ? Mathf.MoveTowards(_current[i], target, deltaTime / _fadeSeconds) : target;
                if (e.Volume != null)
                {
                    e.Volume.weight = _current[i];
                }
            }
        }

        private void Bind(ZoneIndex index)
        {
            _boundIndex = index;
            _zones.Clear();
            foreach (Entry e in _entries)
            {
                _zones.Add(index.GetZoneByName(e.ZoneName));
            }

            if (_targets.Length < _entries.Count)
            {
                _targets = new float[_entries.Count];
            }

            if (_current.Length != _entries.Count)
            {
                Array.Resize(ref _current, _entries.Count);
            }
        }
    }
}
