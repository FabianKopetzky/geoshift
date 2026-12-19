using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LowPolyWorldbuilder.Maps
{
    /// <summary>
    /// uGUI map control (MM-07, T-37), the equivalent of the UI Toolkit <see cref="MapView"/>: pan (drag), zoom (scroll),
    /// rotate, follow a target, click to a world position, a pooled marker layer and the zone overlay. Add it to a UI object
    /// (it adds a clipping mask and the child objects itself), then call <see cref="SetMap"/>. The maths is the shared
    /// <see cref="MapViewModel"/>, so markers, tiles and clicks land exactly where the UI Toolkit control puts them. Set
    /// <see cref="Circular"/> and <see cref="Interactive"/> to make a minimap.
    /// </summary>
    [AddComponentMenu("Geoshift/Map View (uGUI)")]
    [RequireComponent(typeof(RectTransform))]
    public sealed class MapViewUGUI : MonoBehaviour, IDragHandler, IScrollHandler, IPointerClickHandler
    {
        [SerializeField] private MapStyle _style = MapStyle.Shaded;
        [SerializeField] private bool _showZones = true;
        [SerializeField] private bool _interactive = true;
        [SerializeField] private bool _rotateWithTarget;
        [SerializeField] private Transform _followTarget;
        [SerializeField] private bool _circular;

        private readonly MapViewModel _model = new MapViewModel();
        private readonly List<RawImage> _tiles = new List<RawImage>();
        private readonly List<MarkerVisual> _markerPool = new List<MarkerVisual>();
        private readonly List<Text> _zoneLabelPool = new List<Text>();
        private RectTransform _rect;
        private RectTransform _content;
        private RectTransform _markers;
        private RectTransform _labels;
        private ZoneGraphic _zones;
        private WorldMap _map;
        private MapAsset _builtFor;
        private MapStyle _builtStyle = (MapStyle)(-1);
        private int _signature;
        private int _lastVersion = -1;
        private Font _font;

        /// <summary>Raised when the user clicks the map (not a drag), with the Unity-space (x, z) position (T-43: shifted by the floating origin).</summary>
        public event Action<float2> MapClicked;

        /// <summary>The view maths (centre, zoom, rotation).</summary>
        public MapViewModel Model => _model;

        /// <summary>The layer (style) shown, if the map has it.</summary>
        public MapStyle Style { get => _style; set => _style = value; }

        /// <summary>Draws the zone outlines and names.</summary>
        public bool ShowZones { get => _showZones; set => _showZones = value; }

        /// <summary>Allows panning, zooming and clicking with the pointer.</summary>
        public bool Interactive { get => _interactive; set => _interactive = value; }

        /// <summary>The transform the view stays centred on (null: free).</summary>
        public Transform FollowTarget { get => _followTarget; set => _followTarget = value; }

        /// <summary>With a follow target, turns the map so the target's heading points up.</summary>
        public bool RotateWithTarget { get => _rotateWithTarget; set => _rotateWithTarget = value; }

        /// <summary>Round view: edge markers stick to a circle. Add a circular mask sprite to the object for the clip.</summary>
        public bool Circular { get => _circular; set { _circular = value; _model.CircularClamp = value; } }

        /// <summary>The world map supplying markers, the map asset and the zones.</summary>
        public WorldMap Map => _map;

        /// <summary>Sets the world map to show.</summary>
        public void SetMap(WorldMap map)
        {
            _map = map;
            _model.Asset = map?.Asset;
            _model.Origin = map?.Origin;
            Refresh(true);
        }

        /// <summary>Shows the whole map.</summary>
        public void Fit()
        {
            EnsureBuilt();
            _model.ViewportSize = _rect.rect.size;
            _model.Fit();
            Refresh(true);
        }

        /// <summary>Number of marker objects currently shown (tests and diagnostics).</summary>
        public int VisibleMarkerCount
        {
            get
            {
                int n = 0;
                foreach (MarkerVisual v in _markerPool)
                {
                    n += v.Shown ? 1 : 0;
                }

                return n;
            }
        }

        /// <summary>The screen position (view pixels from the top-left, centre of the icon) of a shown marker.</summary>
        public bool TryGetMarkerScreenPosition(MarkerHandle handle, out Vector2 position)
        {
            foreach (MarkerVisual v in _markerPool)
            {
                if (v.Shown && v.Slot == handle.Slot)
                {
                    position = v.Centre;
                    return true;
                }
            }

            position = default;
            return false;
        }

        private void Awake() => EnsureBuilt();

        private void LateUpdate() => Refresh(false);

        /// <summary>Updates tiles, overlay and markers. Cheap when nothing changed.</summary>
        public void Refresh(bool force)
        {
            EnsureBuilt();
            _model.ViewportSize = _rect.rect.size;
            _model.CircularClamp = _circular;
            if (_followTarget != null)
            {
                _model.FollowTransform(_followTarget, _rotateWithTarget);
            }

            MapAsset asset = _model.Asset;
            if (asset != _builtFor || _style != _builtStyle)
            {
                RebuildTiles(asset);
            }

            int signature = HashCode.Combine(_model.CentreWorld.x, _model.CentreWorld.y, _model.Zoom, _model.RotationDegrees, _model.ViewportSize.x, _model.ViewportSize.y, _showZones);
            int version = _map != null ? _map.Version : 0;
            if (!force && signature == _signature && version == _lastVersion)
            {
                return;
            }

            bool moved = signature != _signature || force;
            _signature = signature;
            _lastVersion = version;
            if (moved)
            {
                ApplyContentTransform();
            }

            UpdateTiles();
            UpdateMarkers();
            UpdateZoneLabels();
            _zones.gameObject.SetActive(_showZones && _map?.Zones != null);
            _zones.SetVerticesDirty();
        }

        private void EnsureBuilt()
        {
            if (_content != null)
            {
                return;
            }

            _rect = (RectTransform)transform;
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (GetComponent<Graphic>() == null)
            {
                var hit = gameObject.AddComponent<Image>();
                hit.color = new Color(0.08f, 0.1f, 0.12f, 1f);
            }

            if (GetComponent<RectMask2D>() == null)
            {
                gameObject.AddComponent<RectMask2D>();
            }

            _content = NewChild("Content", new Vector2(0f, 1f));
            _zones = new GameObject("Zones", typeof(RectTransform), typeof(CanvasRenderer), typeof(ZoneGraphic)).GetComponent<ZoneGraphic>();
            _zones.transform.SetParent(_content, false);
            var zr = (RectTransform)_zones.transform;
            zr.anchorMin = zr.anchorMax = zr.pivot = new Vector2(0f, 1f);
            zr.anchoredPosition = Vector2.zero;
            _zones.Owner = this;
            _zones.raycastTarget = false;
            _labels = NewChild("ZoneLabels", new Vector2(0f, 1f));
            _labels.anchorMin = Vector2.zero;
            _labels.anchorMax = Vector2.one;
            _labels.offsetMin = _labels.offsetMax = Vector2.zero;
            _markers = NewChild("Markers", new Vector2(0f, 1f));
            _markers.anchorMin = Vector2.zero;
            _markers.anchorMax = Vector2.one;
            _markers.offsetMin = _markers.offsetMax = Vector2.zero;
            _model.CircularClamp = _circular;
        }

        private RectTransform NewChild(string childName, Vector2 anchor)
        {
            var go = new GameObject(childName, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(transform, false);
            rt.anchorMin = rt.anchorMax = anchor;
            return rt;
        }

        private void RebuildTiles(MapAsset asset)
        {
            foreach (RawImage tile in _tiles)
            {
                Destroy(tile.gameObject);
            }

            _tiles.Clear();
            _builtFor = asset;
            _builtStyle = _style;
            if (asset == null)
            {
                return;
            }

            MapLayer layer = asset.GetLayer(_style) ?? (asset.Layers.Count > 0 ? asset.Layers[0] : null);
            Vector2 size = _model.ContentSize;
            _content.sizeDelta = size;
            ((RectTransform)_zones.transform).sizeDelta = size;
            int t = asset.TilePixels;
            for (int y = 0; y < asset.TilesY; y++)
            {
                for (int x = 0; x < asset.TilesX; x++)
                {
                    var go = new GameObject($"Tile {x},{y}", typeof(RectTransform), typeof(RawImage));
                    var rt = (RectTransform)go.transform;
                    rt.SetParent(_content, false);
                    rt.SetSiblingIndex(_tiles.Count);
                    rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
                    rt.sizeDelta = new Vector2(t, t);
                    rt.anchoredPosition = new Vector2(x * t, -(size.y - (y + 1) * t));
                    var img = go.GetComponent<RawImage>();
                    img.texture = asset.GetTile(layer, x, y);
                    img.raycastTarget = false;
                    _tiles.Add(img);
                }
            }
        }

        private void ApplyContentTransform()
        {
            if (_model.Asset == null)
            {
                return;
            }

            _model.GetContentTransform(out Vector2 pivot, out float scale, out float rotation);
            Vector2 size = _model.ContentSize;
            Vector2 view = _model.ViewportSize;
            _content.pivot = new Vector2(pivot.x / size.x, 1f - pivot.y / size.y);
            _content.anchoredPosition = new Vector2(view.x * 0.5f, -view.y * 0.5f);
            _content.localScale = new Vector3(scale, scale, 1f);
            _content.localRotation = Quaternion.Euler(0f, 0f, -rotation);
        }

        private void UpdateTiles()
        {
            MapAsset asset = _model.Asset;
            if (asset == null)
            {
                return;
            }

            for (int y = 0, i = 0; y < asset.TilesY; y++)
            {
                for (int x = 0; x < asset.TilesX; x++, i++)
                {
                    bool visible = _model.IsTileVisible(x, y);
                    if (_tiles[i].enabled != visible)
                    {
                        _tiles[i].enabled = visible;
                    }
                }
            }
        }

        private void UpdateMarkers()
        {
            int used = 0;
            if (_map != null)
            {
                for (int slot = 0; slot < _map.SlotCount; slot++)
                {
                    ref readonly MapMarkerRecord r = ref _map.GetRecord(slot);
                    if (!_model.TryPlaceMarker(in r, out Vector2 screen, out float scale, out float rotation, out _))
                    {
                        continue;
                    }

                    if (used == _markerPool.Count)
                    {
                        _markerPool.Add(new MarkerVisual(_markers, _font));
                    }

                    _markerPool[used++].Show(slot, in r, screen, scale, rotation);
                }
            }

            for (int i = used; i < _markerPool.Count; i++)
            {
                _markerPool[i].Hide();
            }
        }

        private void UpdateZoneLabels()
        {
            int used = 0;
            ZoneIndex zones = _showZones ? _map?.Zones : null;
            if (zones != null)
            {
                IReadOnlyList<ZoneMapEntry> entries = zones.MapEntries;
                for (int i = 0; i < entries.Count; i++)
                {
                    Vector2 s = _model.WorldToScreen(entries[i].LabelPosition);
                    if (s.x < 0f || s.y < 0f || s.x > _model.ViewportSize.x || s.y > _model.ViewportSize.y || string.IsNullOrEmpty(entries[i].Label))
                    {
                        continue;
                    }

                    if (used == _zoneLabelPool.Count)
                    {
                        var go = new GameObject("Zone label", typeof(RectTransform), typeof(Text));
                        var rt = (RectTransform)go.transform;
                        rt.SetParent(_labels, false);
                        rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
                        rt.sizeDelta = new Vector2(200f, 20f);
                        var text = go.GetComponent<Text>();
                        text.font = _font;
                        text.alignment = TextAnchor.MiddleCenter;
                        text.raycastTarget = false;
                        text.horizontalOverflow = HorizontalWrapMode.Overflow;
                        _zoneLabelPool.Add(text);
                    }

                    Text l = _zoneLabelPool[used++];
                    l.gameObject.SetActive(true);
                    if (l.text != entries[i].Label)
                    {
                        l.text = entries[i].Label;
                    }

                    ((RectTransform)l.transform).anchoredPosition = new Vector2(s.x, -s.y);
                }
            }

            for (int i = used; i < _zoneLabelPool.Count; i++)
            {
                _zoneLabelPool[i].gameObject.SetActive(false);
            }
        }

        /// <inheritdoc/>
        public void OnDrag(PointerEventData eventData)
        {
            if (!_interactive || _followTarget != null)
            {
                return;
            }

            _model.PanByScreen(new Vector2(eventData.delta.x, -eventData.delta.y));
            Refresh(true);
        }

        /// <inheritdoc/>
        public void OnScroll(PointerEventData eventData)
        {
            if (!_interactive)
            {
                return;
            }

            RectTransformUtility.ScreenPointToLocalPointInRectangle(_rect, eventData.position, eventData.pressEventCamera, out Vector2 local);
            _model.ZoomAt(ToView(local), eventData.scrollDelta.y > 0f ? 1.15f : 1f / 1.15f);
            Refresh(true);
        }

        /// <inheritdoc/>
        public void OnPointerClick(PointerEventData eventData)
        {
            if (!_interactive || eventData.dragging)
            {
                return;
            }

            EnsureBuilt();
            _model.ViewportSize = _rect.rect.size;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(_rect, eventData.position, eventData.pressEventCamera, out Vector2 local);
            MapClicked?.Invoke(_model.ScreenToUnity(ToView(local)));
        }

        private Vector2 ToView(Vector2 local)
        {
            Rect r = _rect.rect;
            return new Vector2(local.x - r.xMin, r.yMax - local.y);
        }

        private sealed class MarkerVisual
        {
            private readonly RectTransform _root;
            private readonly Image _icon;
            private readonly Text _label;
            private MapMarkerType _shownType;

            public MarkerVisual(RectTransform parent, Font font)
            {
                var go = new GameObject("Marker", typeof(RectTransform));
                _root = (RectTransform)go.transform;
                _root.SetParent(parent, false);
                _root.anchorMin = _root.anchorMax = new Vector2(0f, 1f);
                _root.sizeDelta = Vector2.zero;
                var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
                iconGo.transform.SetParent(_root, false);
                _icon = iconGo.GetComponent<Image>();
                _icon.raycastTarget = false;
                var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
                labelGo.transform.SetParent(_root, false);
                _label = labelGo.GetComponent<Text>();
                _label.font = font;
                _label.raycastTarget = false;
                _label.horizontalOverflow = HorizontalWrapMode.Overflow;
                _label.verticalOverflow = VerticalWrapMode.Overflow;
                Hide();
            }

            public int Slot { get; private set; } = -1;

            public bool Shown { get; private set; }

            public Vector2 Centre { get; private set; }

            public void Show(int slot, in MapMarkerRecord r, Vector2 screen, float scale, float rotation)
            {
                MapMarkerType type = r.Type;
                Slot = slot;
                Shown = true;
                Centre = screen;
                if (!_root.gameObject.activeSelf)
                {
                    _root.gameObject.SetActive(true);
                }

                _root.anchoredPosition = new Vector2(screen.x, -screen.y);
                float size = type.Size * scale;
                bool hasIcon = type.LabelStyle != MapLabelStyle.TextOnly && type.Icon != null;
                _icon.enabled = hasIcon;
                if (hasIcon)
                {
                    if (_shownType != type)
                    {
                        _icon.sprite = type.Icon;
                        _icon.color = type.Color;
                    }

                    var rt = (RectTransform)_icon.transform;
                    rt.sizeDelta = new Vector2(size, size);
                    rt.localRotation = Quaternion.Euler(0f, 0f, -rotation);
                }

                bool hasText = type.LabelStyle != MapLabelStyle.None && !string.IsNullOrEmpty(r.Text);
                _label.enabled = hasText;
                if (hasText)
                {
                    if (_label.text != r.Text)
                    {
                        _label.text = r.Text;
                    }

                    _label.color = type.LabelColor;
                    _label.fontSize = Mathf.RoundToInt(type.LabelSize);
                    var lr = (RectTransform)_label.transform;
                    if (type.LabelStyle == MapLabelStyle.Right)
                    {
                        _label.alignment = TextAnchor.MiddleLeft;
                        lr.sizeDelta = new Vector2(120f, type.LabelSize * 1.4f);
                        lr.anchoredPosition = new Vector2(size * 0.5f + 62f, 0f);
                    }
                    else if (type.LabelStyle == MapLabelStyle.Below)
                    {
                        _label.alignment = TextAnchor.UpperCenter;
                        lr.sizeDelta = new Vector2(120f, type.LabelSize * 1.4f);
                        lr.anchoredPosition = new Vector2(0f, -size * 0.5f - type.LabelSize * 0.7f);
                    }
                    else
                    {
                        _label.alignment = TextAnchor.MiddleCenter;
                        lr.sizeDelta = new Vector2(120f, type.LabelSize * 1.4f);
                        lr.anchoredPosition = Vector2.zero;
                    }
                }

                _shownType = type;
            }

            public void Hide()
            {
                Shown = false;
                Slot = -1;
                _root.gameObject.SetActive(false);
            }
        }

        /// <summary>Draws the zone outlines (filled, with a border) in content coordinates.</summary>
        private sealed class ZoneGraphic : MaskableGraphic
        {
            private readonly List<int> _indices = new List<int>();
            private readonly List<float2> _scratch = new List<float2>();

            public MapViewUGUI Owner;

            protected override void OnPopulateMesh(VertexHelper vh)
            {
                vh.Clear();
                ZoneIndex zones = Owner != null && Owner._showZones ? Owner._map?.Zones : null;
                if (zones == null || Owner._model.Asset == null)
                {
                    return;
                }

                MapViewModel model = Owner._model;
                float width = 2f / Mathf.Max(0.05f, model.Zoom);
                IReadOnlyList<ZoneMapEntry> entries = zones.MapEntries;
                for (int i = 0; i < entries.Count; i++)
                {
                    float2[] outline = entries[i].Outline;
                    if (outline == null || outline.Length < 3)
                    {
                        continue;
                    }

                    Color c = entries[i].Color;
                    int baseIndex = vh.currentVertCount;
                    _scratch.Clear();
                    for (int k = 0; k < outline.Length; k++)
                    {
                        Vector2 p = model.WorldToContent(outline[k]);
                        _scratch.Add(new float2(p.x, -p.y));
                        vh.AddVert(new Vector3(p.x, -p.y, 0f), new Color(c.r, c.g, c.b, 0.25f), Vector2.zero);
                    }

                    _indices.Clear();
                    MapGeometry.Triangulate(_scratch, _indices);
                    for (int k = 0; k + 2 < _indices.Count; k += 3)
                    {
                        vh.AddTriangle(baseIndex + _indices[k], baseIndex + _indices[k + 1], baseIndex + _indices[k + 2]);
                    }

                    var edge = new Color(c.r, c.g, c.b, 0.9f);
                    for (int k = 0; k < _scratch.Count; k++)
                    {
                        float2 a = _scratch[k], b = _scratch[(k + 1) % _scratch.Count];
                        float2 d = math.normalizesafe(b - a);
                        float2 n = new float2(-d.y, d.x) * (width * 0.5f);
                        int v = vh.currentVertCount;
                        vh.AddVert(new Vector3(a.x - n.x, a.y - n.y, 0f), edge, Vector2.zero);
                        vh.AddVert(new Vector3(a.x + n.x, a.y + n.y, 0f), edge, Vector2.zero);
                        vh.AddVert(new Vector3(b.x + n.x, b.y + n.y, 0f), edge, Vector2.zero);
                        vh.AddVert(new Vector3(b.x - n.x, b.y - n.y, 0f), edge, Vector2.zero);
                        vh.AddTriangle(v, v + 1, v + 2);
                        vh.AddTriangle(v, v + 2, v + 3);
                    }
                }
            }
        }
    }
}
