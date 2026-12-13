using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Maps
{
    /// <summary>
    /// Authors a map marker or text label in the World Scene (MM-04, T-37). Place it where the marker belongs; its position and
    /// heading are baked with the world. Give it a type without an icon (label style <see cref="MapLabelStyle.TextOnly"/>) for
    /// a text label.
    /// </summary>
    [AddComponentMenu("Low Poly Worldbuilder/Map Marker")]
    public sealed class MapMarker : MonoBehaviour
    {
        [SerializeField] private MapMarkerType _type;
        [SerializeField] private string _text = "";
        [SerializeField] private bool _discovered = true;
        [SerializeField] private string _id = "";

        /// <summary>The marker's type.</summary>
        public MapMarkerType Type { get => _type; set => _type = value; }

        /// <summary>Label text.</summary>
        public string Text { get => _text; set => _text = value ?? ""; }

        /// <summary>False if the player must discover the marker first (<see cref="WorldMap.SetDiscovered"/>).</summary>
        public bool Discovered { get => _discovered; set => _discovered = value; }

        /// <summary>The marker as stored in the world data.</summary>
        public AuthoredMarker ToAuthored()
        {
            if (string.IsNullOrEmpty(_id))
            {
                _id = System.Guid.NewGuid().ToString("N");
            }

            Vector3 p = transform.position;
            return new AuthoredMarker { Id = _id, TypeName = _type != null ? _type.name : "", Position = new float3(p.x, p.y, p.z), Yaw = transform.eulerAngles.y, Text = _text, Discovered = _discovered };
        }

        /// <summary>Collects the markers of the open scenes into a set.</summary>
        public static MapMarkerSet CollectScene()
        {
            var set = new MapMarkerSet();
            var found = new List<MapMarker>(FindObjectsByType<MapMarker>(FindObjectsInactive.Exclude));
            found.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            foreach (MapMarker m in found)
            {
                set.Markers.Add(m.ToAuthored());
            }

            return set;
        }

        private void OnDrawGizmos()
        {
            Gizmos.color = _type != null ? _type.Color : Color.yellow;
            Gizmos.DrawWireSphere(transform.position, 1f);
        }
    }
}
