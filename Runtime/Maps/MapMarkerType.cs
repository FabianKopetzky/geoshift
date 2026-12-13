using UnityEngine;

namespace LowPolyWorldbuilder.Maps
{
    /// <summary>Where a marker's text is drawn relative to its icon.</summary>
    public enum MapLabelStyle
    {
        /// <summary>No text.</summary>
        None = 0,

        /// <summary>Below the icon.</summary>
        Below = 1,

        /// <summary>To the right of the icon.</summary>
        Right = 2,

        /// <summary>Text only, no icon (area and place names).</summary>
        TextOnly = 3,
    }

    /// <summary>
    /// A kind of map marker (MM-03, T-37): icon, colour, label style, category, zoom visibility, clamp-to-edge and
    /// rotate-with-owner. Create with <i>Assets > Create > Low Poly Worldbuilder > Map Marker Type</i> and list it on the
    /// <see cref="MapAsset"/>. Zoom is screen pixels per map pixel (1 = the capture's own resolution).
    /// </summary>
    [CreateAssetMenu(fileName = "MapMarkerType", menuName = "Low Poly Worldbuilder/Map Marker Type")]
    public sealed class MapMarkerType : ScriptableObject
    {
        /// <summary>Icon sprite (none for a text label).</summary>
        public Sprite Icon;

        /// <summary>Tint of the icon.</summary>
        public Color Color = Color.white;

        /// <summary>Icon edge on screen in pixels (before <see cref="ScaleWithZoom"/>).</summary>
        [Min(1f)] public float Size = 24f;

        /// <summary>Text placement.</summary>
        public MapLabelStyle LabelStyle = MapLabelStyle.Below;

        /// <summary>Colour of the text.</summary>
        public Color LabelColor = Color.white;

        /// <summary>Font size of the text in pixels.</summary>
        [Min(6f)] public float LabelSize = 14f;

        /// <summary>Free category name for filtering (for example "Quest" or "Shop").</summary>
        public string Category = "";

        /// <summary>Lowest zoom at which the marker shows.</summary>
        [Min(0f)] public float MinZoom;

        /// <summary>Highest zoom at which the marker shows; 0 means no upper limit.</summary>
        [Min(0f)] public float MaxZoom;

        /// <summary>The icon grows and shrinks with the zoom (between 0.25 and 4 times).</summary>
        public bool ScaleWithZoom;

        /// <summary>When off screen, the marker sticks to the edge of the view.</summary>
        public bool ClampToEdge;

        /// <summary>The icon turns with its owner's heading.</summary>
        public bool RotateWithOwner;

        /// <summary>True if the marker shows at this zoom.</summary>
        public bool VisibleAtZoom(float zoom) => zoom >= MinZoom && (MaxZoom <= 0f || zoom <= MaxZoom);
    }
}
