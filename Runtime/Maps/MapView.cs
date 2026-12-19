using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Maps
{
    /// <summary>
    /// UI Toolkit map control (MM-07, T-37): pan (drag), zoom (wheel), rotate, follow a target, click to a world position, a
    /// marker layer and a zone overlay. Create it in code (<c>new MapView()</c>), give it a <see cref="WorldMap"/> and add it to
    /// a document. The maths is <see cref="MapViewModel"/>, shared with <see cref="MapViewUGUI"/>. Style it through the USS
    /// classes <c>lpw-map</c>, <c>lpw-map-marker</c>, <c>lpw-map-marker-label</c> and <c>lpw-map-zone-label</c>.
    /// </summary>
    public class MapView : VisualElement
    {
        private const float DragThreshold = 4f;

        private readonly MapViewModel _model = new MapViewModel();
        private readonly VisualElement _content = new VisualElement { name = "lpw-map-content", pickingMode = PickingMode.Ignore };
        private readonly VisualElement _zones = new VisualElement { name = "lpw-map-zones", pickingMode = PickingMode.Ignore };
        private readonly VisualElement _zoneLabels = new VisualElement { name = "lpw-map-zone-labels", pickingMode = PickingMode.Ignore };
        private readonly VisualElement _markers = new VisualElement { name = "lpw-map-markers", pickingMode = PickingMode.Ignore };
        private readonly List<VisualElement> _tiles = new List<VisualElement>();
        private readonly List<MarkerVisual> _markerPool = new List<MarkerVisual>();
        private readonly List<Label> _zoneLabelPool = new List<Label>();
        private WorldMap _map;
        private MapStyle _style = MapStyle.Shaded;
        private Transform _follow;
        private bool _rotateWithTarget;
        private bool _showZones = true;
        private bool _interactive = true;
        private MapAsset _builtFor;
        private MapStyle _builtStyle = (MapStyle)(-1);
        private int _lastVersion = -1;
        private int _lastZoneCount = -1;
        private int _signature;
        private Vector2 _pointerStart;
        private Vector2 _pointerLast;
        private bool _dragging;
        private bool _pointerDown;

        /// <summary>Creates the control.</summary>
        public MapView()
        {
            AddToClassList("lpw-map");
            style.overflow = Overflow.Hidden;
            style.flexGrow = 1f;
            style.backgroundColor = new Color(0.08f, 0.1f, 0.12f, 1f);
            _content.style.position = Position.Absolute;
            _zones.style.position = Position.Absolute;
            _zones.generateVisualContent += DrawZones;
            _content.Add(_zones);
            foreach (VisualElement layer in new[] { _zoneLabels, _markers })
            {
                layer.style.position = Position.Absolute;
                layer.style.left = 0f;
                layer.style.top = 0f;
                layer.style.right = 0f;
                layer.style.bottom = 0f;
            }

            Add(_content);
            Add(_zoneLabels);
            Add(_markers);
            RegisterCallback<GeometryChangedEvent>(e => Refresh(true));
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
            RegisterCallback<WheelEvent>(OnWheel);
            schedule.Execute(() => Refresh(false)).Every(16);
        }

        /// <summary>The view maths (centre, zoom, rotation); change it and the view follows.</summary>
        public MapViewModel Model => _model;

        /// <summary>A fixed view size in pixels for offscreen use and tests; zero uses the laid-out size.</summary>
        public Vector2 ViewportOverride { get; set; }

        /// <summary>Raised when the user clicks the map (not a drag), with the Unity-space (x, z) position (T-43: shifted by the floating origin).</summary>
        public event Action<float2> MapClicked;

        /// <summary>The world map supplying markers, the map asset and the zone overlay.</summary>
        public WorldMap Map
        {
            get => _map;
            set
            {
                _map = value;
                _model.Asset = value?.Asset;
                _model.Origin = value?.Origin;
                Refresh(true);
            }
        }

        /// <summary>The layer (style) shown, if the map has it.</summary>
        public MapStyle Style
        {
            get => _style;
            set
            {
                _style = value;
                Refresh(true);
            }
        }

        /// <summary>Draws the zone outlines and names.</summary>
        public bool ShowZones
        {
            get => _showZones;
            set
            {
                _showZones = value;
                Refresh(true);
            }
        }

        /// <summary>Allows panning, zooming and clicking with the pointer.</summary>
        public bool Interactive
        {
            get => _interactive;
            set => _interactive = value;
        }

        /// <summary>The transform the view stays centred on (null: free).</summary>
        public Transform FollowTarget
        {
            get => _follow;
            set => _follow = value;
        }

        /// <summary>With a follow target, turns the map so the target's heading points up.</summary>
        public bool RotateWithTarget
        {
            get => _rotateWithTarget;
            set => _rotateWithTarget = value;
        }

        /// <summary>Shows the whole map.</summary>
        public void Fit()
        {
            _model.ViewportSize = ViewSize();
            _model.Fit();
            Refresh(true);
        }

        /// <summary>The number of marker visuals currently shown (tests and diagnostics).</summary>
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

        /// <summary>The screen position (centre) of the marker visual for a handle, if shown (tests and diagnostics).</summary>
        public bool TryGetMarkerScreenPosition(MarkerHandle handle, out Vector2 position)
        {
            foreach (MarkerVisual v in _markerPool)
            {
                if (v.Slot == handle.Slot && v.Shown)
                {
                    position = v.Centre;
                    return true;
                }
            }

            position = default;
            return false;
        }

        /// <summary>Updates tiles, overlay and markers to the current state. Cheap when nothing changed.</summary>
        public void Refresh(bool force)
        {
            _model.ViewportSize = ViewSize();
            if (_follow != null)
            {
                _model.FollowTransform(_follow, _rotateWithTarget);
            }

            MapAsset asset = _model.Asset;
            if (asset != _builtFor || _style != _builtStyle)
            {
                RebuildTiles(asset);
            }

            int zoneCount = _showZones && _map?.Zones != null ? _map.Zones.MapEntries.Count : 0;
            int signature = HashCode.Combine(_model.CentreWorld.x, _model.CentreWorld.y, _model.Zoom, _model.RotationDegrees, _model.ViewportSize.x, _model.ViewportSize.y, _showZones);
            int version = _map != null ? _map.Version : 0;
            if (!force && signature == _signature && version == _lastVersion && zoneCount == _lastZoneCount)
            {
                return;
            }

            if (signature != _signature || force)
            {
                ApplyContentTransform();
            }

            _signature = signature;
            _lastVersion = version;
            _lastZoneCount = zoneCount;
            UpdateTiles();
            UpdateMarkers();
            UpdateZoneLabels();
            _zones.MarkDirtyRepaint();
        }

        private Vector2 ViewSize() => ViewportOverride.x > 0f ? ViewportOverride : new Vector2(Mathf.Max(1f, resolvedStyle.width), Mathf.Max(1f, resolvedStyle.height));

        private void RebuildTiles(MapAsset asset)
        {
            foreach (VisualElement old in _tiles)
            {
                old.RemoveFromHierarchy();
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
            _content.style.width = size.x;
            _content.style.height = size.y;
            _zones.style.width = size.x;
            _zones.style.height = size.y;
            int t = asset.TilePixels;
            for (int y = 0; y < asset.TilesY; y++)
            {
                for (int x = 0; x < asset.TilesX; x++)
                {
                    var tile = new VisualElement { pickingMode = PickingMode.Ignore };
                    tile.style.position = Position.Absolute;
                    tile.style.width = t;
                    tile.style.height = t;
                    tile.style.left = x * t;
                    tile.style.top = size.y - (y + 1) * t;
                    Texture2D texture = asset.GetTile(layer, x, y);
                    if (texture != null)
                    {
                        tile.style.backgroundImage = Background.FromTexture2D(texture);
                    }

                    _content.Insert(_tiles.Count, tile);
                    _tiles.Add(tile);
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
            Vector2 half = _model.ViewportSize * 0.5f;
            _content.style.transformOrigin = new TransformOrigin(pivot.x, pivot.y);
            _content.style.translate = new Translate(half.x - pivot.x, half.y - pivot.y);
            _content.style.scale = new Scale(new Vector3(scale, scale, 1f));
            _content.style.rotate = new Rotate(new Angle(rotation, AngleUnit.Degree));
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
                    _tiles[i].style.display = _model.IsTileVisible(x, y) ? DisplayStyle.Flex : DisplayStyle.None;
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
                        var visual = new MarkerVisual(this);
                        _markerPool.Add(visual);
                        _markers.Add(visual.Root);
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
                        var label = new Label { pickingMode = PickingMode.Ignore };
                        label.AddToClassList("lpw-map-zone-label");
                        label.style.position = Position.Absolute;
                        label.style.color = Color.white;
                        label.style.unityTextAlign = TextAnchor.MiddleCenter;
                        label.style.width = 200f;
                        _zoneLabelPool.Add(label);
                        _zoneLabels.Add(label);
                    }

                    Label l = _zoneLabelPool[used++];
                    if (l.text != entries[i].Label)
                    {
                        l.text = entries[i].Label;
                    }

                    l.style.display = DisplayStyle.Flex;
                    l.style.left = s.x - 100f;
                    l.style.top = s.y - 9f;
                }
            }

            for (int i = used; i < _zoneLabelPool.Count; i++)
            {
                _zoneLabelPool[i].style.display = DisplayStyle.None;
            }
        }

        private void DrawZones(MeshGenerationContext ctx)
        {
            ZoneIndex zones = _showZones ? _map?.Zones : null;
            if (zones == null || _model.Asset == null)
            {
                return;
            }

            Painter2D p = ctx.painter2D;
            IReadOnlyList<ZoneMapEntry> entries = zones.MapEntries;
            p.lineWidth = 2f / Mathf.Max(0.05f, _model.Zoom);
            for (int i = 0; i < entries.Count; i++)
            {
                float2[] outline = entries[i].Outline;
                if (outline == null || outline.Length < 3)
                {
                    continue;
                }

                Color c = entries[i].Color;
                p.fillColor = new Color(c.r, c.g, c.b, 0.25f);
                p.strokeColor = new Color(c.r, c.g, c.b, 0.9f);
                p.BeginPath();
                p.MoveTo(_model.WorldToContent(outline[0]));
                for (int k = 1; k < outline.Length; k++)
                {
                    p.LineTo(_model.WorldToContent(outline[k]));
                }

                p.ClosePath();
                p.Fill();
                p.Stroke();
            }
        }

        private void OnPointerDown(PointerDownEvent e)
        {
            if (!_interactive || e.button != 0)
            {
                return;
            }

            _pointerDown = true;
            _dragging = false;
            _pointerStart = _pointerLast = e.localPosition;
            this.CapturePointer(e.pointerId);
        }

        private void OnPointerMove(PointerMoveEvent e)
        {
            if (!_pointerDown)
            {
                return;
            }

            Vector2 now = e.localPosition;
            if (!_dragging && (now - _pointerStart).magnitude > DragThreshold)
            {
                _dragging = true;
            }

            if (_dragging)
            {
                if (_follow == null)
                {
                    _model.PanByScreen(now - _pointerLast);
                }

                Refresh(true);
            }

            _pointerLast = now;
        }

        private void OnPointerUp(PointerUpEvent e)
        {
            if (!_pointerDown)
            {
                return;
            }

            _pointerDown = false;
            if (this.HasPointerCapture(e.pointerId))
            {
                this.ReleasePointer(e.pointerId);
            }

            if (!_dragging)
            {
                _model.ViewportSize = ViewSize();
                MapClicked?.Invoke(_model.ScreenToUnity(e.localPosition));
            }

            _dragging = false;
        }

        private void OnWheel(WheelEvent e)
        {
            if (!_interactive)
            {
                return;
            }

            _model.ZoomAt(e.localMousePosition, e.delta.y > 0f ? 1f / 1.15f : 1.15f);
            Refresh(true);
            e.StopPropagation();
        }

        private sealed class MarkerVisual
        {
            private readonly VisualElement _icon = new VisualElement { pickingMode = PickingMode.Ignore };
            private readonly Label _label = new Label { pickingMode = PickingMode.Ignore };
            private MapMarkerType _shownType;

            public MarkerVisual(MapView owner)
            {
                Root = new VisualElement { pickingMode = PickingMode.Ignore };
                Root.AddToClassList("lpw-map-marker");
                Root.style.position = Position.Absolute;
                _icon.style.position = Position.Absolute;
                _label.AddToClassList("lpw-map-marker-label");
                _label.style.position = Position.Absolute;
                _label.style.whiteSpace = WhiteSpace.NoWrap;
                Root.Add(_icon);
                Root.Add(_label);
            }

            public VisualElement Root { get; }

            public int Slot { get; private set; } = -1;

            public bool Shown { get; private set; }

            public Vector2 Centre { get; private set; }

            public void Show(int slot, in MapMarkerRecord r, Vector2 screen, float scale, float rotation)
            {
                MapMarkerType type = r.Type;
                Slot = slot;
                Shown = true;
                Centre = screen;
                Root.style.display = DisplayStyle.Flex;
                Root.style.left = screen.x;
                Root.style.top = screen.y;
                float size = type.Size * scale;
                bool hasIcon = type.LabelStyle != MapLabelStyle.TextOnly && type.Icon != null;
                _icon.style.display = hasIcon ? DisplayStyle.Flex : DisplayStyle.None;
                if (hasIcon)
                {
                    if (_shownType != type)
                    {
                        _icon.style.backgroundImage = Background.FromSprite(type.Icon);
                        _icon.style.unityBackgroundImageTintColor = type.Color;
                    }

                    _icon.style.width = size;
                    _icon.style.height = size;
                    _icon.style.left = -size * 0.5f;
                    _icon.style.top = -size * 0.5f;
                    _icon.style.rotate = new Rotate(new Angle(rotation, AngleUnit.Degree));
                }

                bool hasText = type.LabelStyle != MapLabelStyle.None && !string.IsNullOrEmpty(r.Text);
                _label.style.display = hasText ? DisplayStyle.Flex : DisplayStyle.None;
                if (hasText)
                {
                    if (_label.text != r.Text)
                    {
                        _label.text = r.Text;
                    }

                    _label.style.color = type.LabelColor;
                    _label.style.fontSize = type.LabelSize;
                    if (type.LabelStyle == MapLabelStyle.Right)
                    {
                        _label.style.left = size * 0.5f + 2f;
                        _label.style.top = -type.LabelSize * 0.6f;
                    }
                    else if (type.LabelStyle == MapLabelStyle.Below)
                    {
                        _label.style.left = -50f;
                        _label.style.width = 100f;
                        _label.style.unityTextAlign = TextAnchor.UpperCenter;
                        _label.style.top = size * 0.5f + 1f;
                    }
                    else
                    {
                        _label.style.left = -50f;
                        _label.style.width = 100f;
                        _label.style.unityTextAlign = TextAnchor.MiddleCenter;
                        _label.style.top = -type.LabelSize * 0.6f;
                    }
                }

                _shownType = type;
            }

            public void Hide()
            {
                Shown = false;
                Slot = -1;
                Root.style.display = DisplayStyle.None;
            }
        }
    }

    /// <summary>
    /// A small <see cref="MapView"/> for the corner of the screen (MM-07): square or circular, north-up or rotating with its
    /// target. Set <see cref="MapView.FollowTarget"/> to the player; <see cref="MapView.Interactive"/> is off by default.
    /// </summary>
    public sealed class MinimapView : MapView
    {
        private bool _circular;

        /// <summary>Creates a minimap of 160 pixels.</summary>
        public MinimapView()
        {
            AddToClassList("lpw-minimap");
            style.flexGrow = 0f;
            style.width = 160f;
            style.height = 160f;
            Interactive = false;
            Model.Zoom = 1f;
            ShowZones = false;
        }

        /// <summary>A round minimap: the view is clipped to a circle and edge markers stick to the circle.</summary>
        public bool Circular
        {
            get => _circular;
            set
            {
                _circular = value;
                Model.CircularClamp = value;
                float r = value ? 80f : 0f;
                style.borderTopLeftRadius = r;
                style.borderTopRightRadius = r;
                style.borderBottomLeftRadius = r;
                style.borderBottomRightRadius = r;
                Refresh(true);
            }
        }

        /// <summary>True: the map turns so the target's heading is up; false: north is up.</summary>
        public bool Rotating
        {
            get => RotateWithTarget;
            set => RotateWithTarget = value;
        }
    }
}
