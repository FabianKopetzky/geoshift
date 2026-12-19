using System;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Maps
{
    /// <summary>
    /// The view maths shared by the UI Toolkit <see cref="MapView"/>, the minimap and the uGUI <see cref="MapViewUGUI"/>
    /// (MM-07, T-37), so all of them place markers, tiles and clicks identically. Screen positions are in pixels from the
    /// top-left of the view, y down. The map is shown north-up unless <see cref="RotationDegrees"/> turns it (clockwise).
    /// </summary>
    public sealed class MapViewModel
    {
        private float2 _centre;
        private float _zoom = 1f;
        private float _rotation;
        private Vector2 _size = new Vector2(256f, 256f);

        /// <summary>The captured map (null shows nothing).</summary>
        public MapAsset Asset { get; set; }

        /// <summary>View size in pixels.</summary>
        public Vector2 ViewportSize { get => _size; set => _size = new Vector2(Mathf.Max(1f, value.x), Mathf.Max(1f, value.y)); }

        /// <summary>Smallest zoom (screen pixels per map pixel).</summary>
        public float MinZoom { get; set; } = 0.05f;

        /// <summary>Largest zoom.</summary>
        public float MaxZoom { get; set; } = 8f;

        /// <summary>World (x, z) at the middle of the view.</summary>
        public float2 CentreWorld { get => _centre; set => _centre = value; }

        /// <summary>Screen pixels per map pixel; 1 shows the capture at its own resolution.</summary>
        public float Zoom { get => _zoom; set => _zoom = Mathf.Clamp(value, MinZoom, MaxZoom); }

        /// <summary>Rotation of the map on screen in degrees, clockwise.</summary>
        public float RotationDegrees { get => _rotation; set => _rotation = value; }

        /// <summary>Clamp edge markers to a circle (a round minimap) instead of the view rectangle.</summary>
        public bool CircularClamp { get; set; }

        /// <summary>Zoom that shows the whole map in the view.</summary>
        public float FitZoom => Asset == null ? 1f : Mathf.Min(_size.x / Mathf.Max(1f, Asset.PixelWidth), _size.y / Mathf.Max(1f, Asset.PixelHeight));

        /// <summary>The map's pixel size including tile padding; the content element is this large.</summary>
        public Vector2 ContentSize => Asset == null ? Vector2.zero : new Vector2(Asset.TilesX * Asset.TilePixels, Asset.TilesY * Asset.TilePixels);

        /// <summary>Zooms about a screen point so the world point under it stays put.</summary>
        public void ZoomAt(Vector2 screen, float factor)
        {
            float2 before = ScreenToWorld(screen);
            Zoom *= factor;
            float2 after = ScreenToWorld(screen);
            _centre += before - after;
        }

        /// <summary>Pans by a screen distance.</summary>
        public void PanByScreen(Vector2 delta)
        {
            if (Asset == null)
            {
                return;
            }

            float2 w0 = ScreenToWorld(_size * 0.5f);
            float2 w1 = ScreenToWorld(_size * 0.5f - delta);
            _centre += w1 - w0;
        }

        /// <summary>Centres on the whole map and zooms to fit.</summary>
        public void Fit()
        {
            if (Asset == null)
            {
                return;
            }

            _centre = (float2)Asset.WorldMin + (float2)Asset.WorldSize * 0.5f;
            _zoom = Mathf.Clamp(FitZoom, MinZoom, MaxZoom);
            _rotation = 0f;
        }

        /// <summary>
        /// Follows a transform: centres on it and, if <paramref name="rotateWithTarget"/>, turns the map so its heading points up.
        /// </summary>
        public void FollowTransform(Transform target, bool rotateWithTarget)
        {
            if (target == null)
            {
                return;
            }

            float3 p = target.position;
            p = Origin != null ? Origin.ToWorld(p) : p; // the view works in world coordinates (T-43)
            _centre = p.xz;
            if (rotateWithTarget)
            {
                _rotation = -target.eulerAngles.y;
            }
        }

        /// <summary>World position to a screen position in pixels.</summary>
        public Vector2 WorldToScreen(float3 world) => WorldToScreen(world.xz);

        /// <summary>World (x, z) to a screen position in pixels.</summary>
        public Vector2 WorldToScreen(float2 worldXZ)
        {
            float ppm = Asset != null ? Asset.PixelsPerMetre : 1f;
            float2 d = (worldXZ - _centre) * ppm * _zoom; // metres to screen pixels, y up
            float rad = math.radians(_rotation);
            float c = math.cos(rad), s = math.sin(rad);
            float2 r = new float2(d.x * c + d.y * s, -d.x * s + d.y * c);
            return new Vector2(_size.x * 0.5f + r.x, _size.y * 0.5f - r.y);
        }

        /// <summary>The loaded world's floating origin (T-43), or null; set by the view from its map.</summary>
        public LowPolyWorldbuilder.Core.OriginFrame Origin { get; set; }

        /// <summary>The Unity-space X and Z under a screen point (<see cref="ScreenToWorld"/> shifted by <see cref="Origin"/>).</summary>
        public float2 ScreenToUnity(Vector2 screen)
        {
            float2 world = ScreenToWorld(screen);
            return Origin != null ? world - Origin.OffsetF.xz : world;
        }

        /// <summary>Screen position to world (x, z): the click-to-world position.</summary>
        public float2 ScreenToWorld(Vector2 screen)
        {
            float ppm = Asset != null ? Asset.PixelsPerMetre : 1f;
            float2 r = new float2(screen.x - _size.x * 0.5f, _size.y * 0.5f - screen.y);
            float rad = math.radians(_rotation);
            float c = math.cos(rad), s = math.sin(rad);
            float2 d = new float2(r.x * c - r.y * s, r.x * s + r.y * c);
            return _centre + d / (ppm * _zoom);
        }

        /// <summary>
        /// The content element's transform for the whole map as one block (tiles and zone overlay positioned in content pixels,
        /// y down from the top-left of the padded grid): the content point at the view's centre, and the scale and rotation.
        /// </summary>
        public void GetContentTransform(out Vector2 pivot, out float scale, out float rotationClockwise)
        {
            Vector2 content = ContentSize;
            float2 pixel = Asset != null ? Asset.WorldToPixel(new float3(_centre.x, 0f, _centre.y)) : float2.zero;
            pivot = new Vector2(pixel.x, content.y - pixel.y);
            scale = _zoom;
            rotationClockwise = _rotation;
        }

        /// <summary>Content position (y down) of a world point, as used by the tiles and the zone overlay.</summary>
        public Vector2 WorldToContent(float2 worldXZ)
        {
            float2 pixel = Asset != null ? Asset.WorldToPixel(new float3(worldXZ.x, 0f, worldXZ.y)) : float2.zero;
            return new Vector2(pixel.x, ContentSize.y - pixel.y);
        }

        /// <summary>True if tile (x, y) reaches into the view (cheap test for hiding off-screen tiles).</summary>
        public bool IsTileVisible(int x, int y)
        {
            if (Asset == null)
            {
                return false;
            }

            int t = Asset.TilePixels;
            float2 min = Asset.PixelToWorld(new float2(x * t, y * t));
            float2 max = Asset.PixelToWorld(new float2((x + 1) * t, (y + 1) * t));
            Vector2 a = WorldToScreen(new float2(min.x, min.y)), b = WorldToScreen(new float2(max.x, min.y));
            Vector2 c = WorldToScreen(new float2(max.x, max.y)), d = WorldToScreen(new float2(min.x, max.y));
            float lo = Mathf.Min(Mathf.Min(a.x, b.x), Mathf.Min(c.x, d.x)), hi = Mathf.Max(Mathf.Max(a.x, b.x), Mathf.Max(c.x, d.x));
            float top = Mathf.Min(Mathf.Min(a.y, b.y), Mathf.Min(c.y, d.y)), bottom = Mathf.Max(Mathf.Max(a.y, b.y), Mathf.Max(c.y, d.y));
            return hi >= 0f && lo <= _size.x && bottom >= 0f && top <= _size.y;
        }

        /// <summary>
        /// Where and how a marker is drawn. Returns false if it is hidden: not visible, not discovered, outside its zoom
        /// range, or off screen without clamp-to-edge.
        /// </summary>
        /// <param name="record">The marker.</param>
        /// <param name="screen">Icon centre in pixels.</param>
        /// <param name="scale">Icon scale (1 unless the type scales with zoom).</param>
        /// <param name="rotationClockwise">Icon rotation in degrees (the owner's heading, if the type rotates with its owner).</param>
        /// <param name="clamped">True if the marker was moved to the view's edge.</param>
        public bool TryPlaceMarker(in MapMarkerRecord record, out Vector2 screen, out float scale, out float rotationClockwise, out bool clamped)
        {
            screen = default;
            scale = 1f;
            rotationClockwise = 0f;
            clamped = false;
            MapMarkerType type = record.Type;
            if (!record.Alive || type == null || !record.Visible || !record.Discovered || !type.VisibleAtZoom(_zoom))
            {
                return false;
            }

            scale = type.ScaleWithZoom ? Mathf.Clamp(_zoom, 0.25f, 4f) : 1f;
            rotationClockwise = type.RotateWithOwner ? record.Yaw + _rotation : 0f;
            screen = WorldToScreen(record.Position);
            float half = type.Size * scale * 0.5f;
            if (CircularClamp)
            {
                Vector2 centre = _size * 0.5f;
                float radius = Mathf.Min(_size.x, _size.y) * 0.5f - half;
                Vector2 offset = screen - centre;
                if (offset.magnitude <= radius)
                {
                    return true;
                }

                if (!type.ClampToEdge)
                {
                    return false;
                }

                screen = centre + offset.normalized * Mathf.Max(0f, radius);
                clamped = true;
                return true;
            }

            bool inside = screen.x >= -half && screen.x <= _size.x + half && screen.y >= -half && screen.y <= _size.y + half;
            if (inside)
            {
                return true;
            }

            if (!type.ClampToEdge)
            {
                return false;
            }

            screen = new Vector2(Mathf.Clamp(screen.x, half, Mathf.Max(half, _size.x - half)), Mathf.Clamp(screen.y, half, Mathf.Max(half, _size.y - half)));
            clamped = true;
            return true;
        }
    }
}
