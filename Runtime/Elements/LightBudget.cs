using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Elements
{
    /// <summary>
    /// Caps the realtime and shadow-casting lights of streamed elements (T-30, WE-05), designed for URP Forward+: each
    /// <see cref="Apply"/> ranks the tracked lights by <see cref="WorldElement.Priority"/> (higher first), then by distance
    /// to the viewer, enables the first <c>maxRealtime</c> and lets the first <c>maxShadows</c> of those keep the shadows
    /// they were authored with. Lights are restored when their instance leaves. Allocation free after warm-up.
    /// </summary>
    public sealed class LightBudget
    {
        private readonly List<Entry> _entries = new List<Entry>(64);
        private readonly List<Light> _scratch = new List<Light>(8);
        private float[] _keys = new float[64];
        private int[] _order = new int[64];

        private struct Entry
        {
            public Light Light;
            public GameObject Owner;
            public LightShadows Shadows;
            public int Priority;
        }

        /// <summary>Tracked lights.</summary>
        public int TrackedCount => _entries.Count;

        /// <summary>Lights enabled by the last <see cref="Apply"/>.</summary>
        public int EnabledCount { get; private set; }

        /// <summary>Lights casting shadows after the last <see cref="Apply"/>.</summary>
        public int ShadowCount { get; private set; }

        /// <summary>Starts tracking the lights of an instance (directional lights are left alone).</summary>
        public void Add(GameObject instance)
        {
            if (instance == null)
            {
                return;
            }

            var element = instance.GetComponent<WorldElement>();
            int priority = element != null ? element.Priority : 0;
            _scratch.Clear();
            instance.GetComponentsInChildren(true, _scratch);
            foreach (Light light in _scratch)
            {
                if (light.type != LightType.Directional)
                {
                    _entries.Add(new Entry { Light = light, Owner = instance, Shadows = light.shadows, Priority = priority });
                }
            }
        }

        /// <summary>Stops tracking an instance's lights and restores them as authored.</summary>
        public void Remove(GameObject instance)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                if (e.Owner != instance)
                {
                    continue;
                }

                if (e.Light != null)
                {
                    e.Light.enabled = true;
                    e.Light.shadows = e.Shadows;
                }

                _entries[i] = _entries[_entries.Count - 1];
                _entries.RemoveAt(_entries.Count - 1);
            }
        }

        /// <summary>Enables the best <paramref name="maxRealtime"/> lights and keeps shadows on the best <paramref name="maxShadows"/>.</summary>
        public void Apply(float3 viewer, int maxRealtime, int maxShadows)
        {
            int n = _entries.Count;
            if (_keys.Length < n)
            {
                _keys = new float[math.ceilpow2(n)];
                _order = new int[_keys.Length];
            }

            for (int i = 0; i < n; i++)
            {
                Entry e = _entries[i];
                float d = e.Light != null && e.Light.gameObject.activeInHierarchy ? math.distance(viewer, e.Light.transform.position) : float.MaxValue;
                _keys[i] = d >= float.MaxValue ? float.MaxValue : d - e.Priority * 1e6f;
                _order[i] = i;
            }

            // Insertion sort: the order changes little from frame to frame.
            for (int i = 1; i < n; i++)
            {
                int o = _order[i];
                float k = _keys[o];
                int j = i - 1;
                while (j >= 0 && _keys[_order[j]] > k)
                {
                    _order[j + 1] = _order[j];
                    j--;
                }

                _order[j + 1] = o;
            }

            int enabled = 0, shadows = 0;
            for (int r = 0; r < n; r++)
            {
                Entry e = _entries[_order[r]];
                if (e.Light == null)
                {
                    continue;
                }

                bool on = _keys[_order[r]] < float.MaxValue && enabled < maxRealtime;
                if (e.Light.enabled != on)
                {
                    e.Light.enabled = on;
                }

                if (!on)
                {
                    continue;
                }

                enabled++;
                bool shadow = e.Shadows != LightShadows.None && shadows < maxShadows;
                LightShadows mode = shadow ? e.Shadows : LightShadows.None;
                if (e.Light.shadows != mode)
                {
                    e.Light.shadows = mode;
                }

                shadows += shadow ? 1 : 0;
            }

            EnabledCount = enabled;
            ShadowCount = shadows;
        }
    }
}
