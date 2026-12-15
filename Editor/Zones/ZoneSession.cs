using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Zones;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Zones
{
    /// <summary>
    /// Editor session state of the zone tools (T-34): which zones are selected, the list filter, isolate mode, overlay
    /// visibility and the defaults of newly drawn shapes. Survives domain reloads, never saved to disk.
    /// </summary>
    public sealed class ZoneSession : ScriptableSingleton<ZoneSession>
    {
        [SerializeField] private List<string> _selected = new List<string>();
        [SerializeField] private List<string> _hidden = new List<string>();
        [SerializeField] private string _filter = "";
        [SerializeField] private bool _isolate;
        [SerializeField] private bool _showOverlay = true;
        [SerializeField] private bool _showLabels = true;
        [SerializeField] private ZoneShapeKind _drawKind = ZoneShapeKind.Polygon;
        [SerializeField] private float _heightBelow = 50f;
        [SerializeField] private float _heightAbove = 200f;
        [SerializeField] private float3Serializable _boxSize = new float3Serializable { X = 20f, Y = 8f, Z = 20f };
        [SerializeField] private float _sphereRadius = 10f;

        [Serializable]
        private struct float3Serializable
        {
            public float X, Y, Z;
        }

        /// <summary>Raised when the selection or a view setting changes.</summary>
        public event Action Changed;

        /// <summary>Ids of the selected zones.</summary>
        public IReadOnlyList<string> Selected => _selected;

        /// <summary>List filter (matches name, tag and property values, case-insensitive).</summary>
        public string Filter { get => _filter; set { _filter = value ?? ""; Changed?.Invoke(); } }

        /// <summary>When on, only the selected zones are drawn in the scene (ZN-05 isolate).</summary>
        public bool Isolate { get => _isolate; set { _isolate = value; Changed?.Invoke(); SceneView.RepaintAll(); } }

        /// <summary>The tinted overlay and its labels in the Scene view.</summary>
        public bool ShowOverlay { get => _showOverlay; set { _showOverlay = value; Changed?.Invoke(); SceneView.RepaintAll(); } }

        /// <summary>Labels in the overlay.</summary>
        public bool ShowLabels { get => _showLabels; set { _showLabels = value; SceneView.RepaintAll(); } }

        /// <summary>The kind of shape the Zone tool draws next.</summary>
        public ZoneShapeKind DrawKind { get => _drawKind; set { _drawKind = value; Changed?.Invoke(); } }

        /// <summary>A new polygon reaches this far below its lowest point (metres).</summary>
        public float HeightBelow { get => _heightBelow; set => _heightBelow = Mathf.Max(0f, value); }

        /// <summary>A new polygon reaches this far above its highest point (metres).</summary>
        public float HeightAbove { get => _heightAbove; set => _heightAbove = Mathf.Max(0f, value); }

        /// <summary>Size of a newly placed box.</summary>
        public Vector3 BoxSize { get => new Vector3(_boxSize.X, _boxSize.Y, _boxSize.Z); set => _boxSize = new float3Serializable { X = value.x, Y = value.y, Z = value.z }; }

        /// <summary>Radius of a newly placed sphere.</summary>
        public float SphereRadius { get => _sphereRadius; set => _sphereRadius = Mathf.Max(0.5f, value); }

        /// <summary>True if the zone is hidden in the Scene view (per zone eye toggle, T-42).</summary>
        public bool IsHidden(string id) => _hidden.Contains(id);

        /// <summary>Shows or hides one zone in the Scene view.</summary>
        public void SetHidden(string id, bool hidden)
        {
            if (hidden == IsHidden(id))
            {
                return;
            }

            if (hidden)
            {
                _hidden.Add(id);
            }
            else
            {
                _hidden.Remove(id);
            }

            Changed?.Invoke();
            SceneView.RepaintAll();
        }

        /// <summary>True if the zone is selected.</summary>
        public bool IsSelected(string id) => _selected.Contains(id);

        /// <summary>Replaces the selection.</summary>
        public void Select(IEnumerable<string> ids)
        {
            _selected.Clear();
            if (ids != null)
            {
                _selected.AddRange(ids);
            }

            Changed?.Invoke();
            SceneView.RepaintAll();
        }

        /// <summary>Selects one zone (or none for null).</summary>
        public void Select(ZoneDefinition zone) => Select(zone != null ? new[] { zone.Id } : null);

        /// <summary>The first selected zone of the set, or null.</summary>
        public ZoneDefinition Primary(ZoneSet set)
        {
            foreach (string id in _selected)
            {
                ZoneDefinition z = set.Find(id);
                if (z != null)
                {
                    return z;
                }
            }

            return null;
        }

        /// <summary>Drops ids of zones that no longer exist.</summary>
        public void Prune(ZoneSet set)
        {
            int removed = _selected.RemoveAll(id => set.Find(id) == null);
            if (removed > 0)
            {
                Changed?.Invoke();
            }
        }

        /// <summary>True if a zone passes the filter text (name, tags, any string value).</summary>
        public static bool Matches(ZoneDefinition zone, string filter)
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                return true;
            }

            string f = filter.Trim();
            if (Contains(zone.Name, f))
            {
                return true;
            }

            foreach (string tag in zone.Tags)
            {
                if (Contains(tag, f))
                {
                    return true;
                }
            }

            foreach (ZoneValue v in zone.Values.Values)
            {
                if (!string.IsNullOrEmpty(v.Text) && Contains(v.Text, f))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool Contains(string text, string part) => text != null && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
