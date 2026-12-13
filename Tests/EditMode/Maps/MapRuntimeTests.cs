using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Zones;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-37: the runtime map module, the shared view maths and both UI controls.</summary>
    public class MapRuntimeTests
    {
        private readonly List<UnityEngine.Object> _destroy = new List<UnityEngine.Object>();
        private MapAsset _asset;
        private MapMarkerType _pin, _city, _edge, _label;

        [SetUp]
        public void SetUp()
        {
            _asset = Track(ScriptableObject.CreateInstance<MapAsset>());
            _asset.SetGeometry(new Vector2(-500f, -500f), new Vector2(1000f, 1000f), 1f, 512, 0f, 100f);
            var tex = Track(new Texture2D(4, 4));
            Sprite icon = Track(Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f)));
            _pin = Type("Pin", icon, 20f);
            _city = Type("City", icon, 20f);
            _city.MinZoom = 0.5f;
            _city.MaxZoom = 2f;
            _edge = Type("Edge", icon, 20f);
            _edge.ClampToEdge = true;
            _label = Type("Label", null, 20f);
            _label.LabelStyle = MapLabelStyle.TextOnly;
            _asset.MarkerTypes.AddRange(new[] { _pin, _city, _edge, _label });
        }

        [TearDown]
        public void TearDown()
        {
            foreach (UnityEngine.Object o in _destroy)
            {
                if (o != null)
                {
                    UnityEngine.Object.DestroyImmediate(o);
                }
            }

            _destroy.Clear();
        }

        private T Track<T>(T o) where T : UnityEngine.Object
        {
            _destroy.Add(o);
            return o;
        }

        private MapMarkerType Type(string name, Sprite icon, float size)
        {
            var t = Track(ScriptableObject.CreateInstance<MapMarkerType>());
            t.name = name;
            t.Icon = icon;
            t.Size = size;
            return t;
        }

        [Test]
        public void MarkersAddMoveHideDiscoverAndRemoveWithHandles()
        {
            var map = new WorldMap(_asset, null);
            var log = new List<string>();
            map.MarkerAdded += h => log.Add("add" + h.Slot);
            map.MarkerChanged += h => log.Add("chg" + h.Slot);
            map.MarkerRemoved += h => log.Add("rem" + h.Slot);

            MarkerHandle a = map.AddMarker(_pin, new float3(10f, 5f, 20f), "A");
            MarkerHandle b = map.AddMarker(_pin, new float3(-100f, 0f, 0f), "B");
            Assert.That(map.Count, Is.EqualTo(2));
            Assert.That(map.IsValid(a));

            var found = new List<MarkerHandle>();
            Assert.That(map.GetMarkersInRect(new Rect(0f, 0f, 50f, 50f), found), Is.EqualTo(1));
            Assert.That(found[0], Is.EqualTo(a));

            Assert.That(map.Move(a, new float3(-90f, 0f, 5f)));
            found.Clear();
            Assert.That(map.GetMarkersInRect(new Rect(-150f, -10f, 100f, 30f), found), Is.EqualTo(2));

            map.SetVisible(a, false);
            map.SetDiscovered(b, false);
            found.Clear();
            Assert.That(map.GetMarkersInRect(new Rect(-150f, -10f, 100f, 30f), found), Is.Zero, "hidden and undiscovered markers are not reported");
            Assert.That(map.GetMarkersInRect(new Rect(-150f, -10f, 100f, 30f), found, true), Is.EqualTo(2));
            map.SetVisible(a, true);
            map.SetDiscovered(b, true);

            Assert.That(map.Remove(a));
            Assert.That(map.IsValid(a), Is.False);
            Assert.That(map.Remove(a), Is.False, "a second remove does nothing");
            MarkerHandle c = map.AddMarker(_pin, new float3(1f, 0f, 1f));
            Assert.That(c.Slot, Is.EqualTo(a.Slot), "the slot is reused");
            Assert.That(map.IsValid(a), Is.False, "but the old handle stays invalid");
            Assert.That(map.IsValid(c));
            Assert.That(map.Move(a, float3.zero), Is.False);

            CollectionAssert.AreEqual(new[] { "add0", "add1", "chg0", "chg0", "chg1", "chg0", "chg1", "rem0", "add0" }, log);
        }

        [Test]
        public void WorldToMapAndBackFollowTheAsset()
        {
            var map = new WorldMap(_asset, null);
            float2 m = map.WorldToMap(new float3(0f, 3f, 0f));
            Assert.That(m.x, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(m.y, Is.EqualTo(0.5f).Within(1e-5f));
            float2 w = map.MapToWorld(new float2(0.25f, 0.75f));
            Assert.That(w.x, Is.EqualTo(-250f).Within(1e-3f));
            Assert.That(w.y, Is.EqualTo(250f).Within(1e-3f));
        }

        [Test]
        public void FollowersTrackTheirTransformAndStayWhereTheyWereIfItIsDestroyed()
        {
            var map = new WorldMap(_asset, null);
            var go = Track(new GameObject("Owner"));
            go.transform.position = new Vector3(10f, 0f, 10f);
            MarkerHandle h = map.AddMarker(_pin, go.transform, "me");
            go.transform.position = new Vector3(40f, 2f, -30f);
            int before = map.Version;
            map.Tick();
            Assert.That(map.TryGetPosition(h, out float3 p));
            Assert.That(p.x, Is.EqualTo(40f));
            Assert.That(p.z, Is.EqualTo(-30f));
            Assert.That(map.Version, Is.GreaterThan(before));

            UnityEngine.Object.DestroyImmediate(go);
            map.Tick();
            map.TryGetPosition(h, out p);
            Assert.That(p.x, Is.EqualTo(40f), "the marker stays");
            map.Tick();
        }

        [Test]
        public void MarkerUpdatesAllocateNothing()
        {
            var map = new WorldMap(_asset, null);
            var owners = new List<Transform>();
            for (int i = 0; i < 200; i++)
            {
                var go = Track(new GameObject("o" + i));
                owners.Add(go.transform);
                map.AddMarker(i % 2 == 0 ? _pin : _city, go.transform, "m" + i);
            }

            var model = new MapViewModel { Asset = _asset, ViewportSize = new Vector2(400f, 300f) };
            var rect = new Rect(-100f, -100f, 200f, 200f);
            var results = new List<MarkerHandle>(256);
            for (int warm = 0; warm < 3; warm++)
            {
                RunFrame(map, model, owners, rect, results, warm);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 0; frame < 100; frame++)
            {
                RunFrame(map, model, owners, rect, results, frame);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Debug.Log($"T-37 per-frame marker update, 200 followers x 100 frames: {allocated} bytes allocated");
            Assert.That(allocated, Is.Zero);
        }

        private static void RunFrame(WorldMap map, MapViewModel model, List<Transform> owners, Rect rect, List<MarkerHandle> results, int frame)
        {
            for (int i = 0; i < owners.Count; i++)
            {
                owners[i].position = new Vector3(i * 2f - 200f + frame * 0.1f, 0f, i - 100f);
            }

            map.Tick();
            int visible = 0;
            for (int slot = 0; slot < map.SlotCount; slot++)
            {
                ref readonly MapMarkerRecord r = ref map.GetRecord(slot);
                if (model.TryPlaceMarker(in r, out _, out _, out _, out _))
                {
                    visible++;
                }
            }

            results.Clear();
            map.GetMarkersInRect(rect, results);
            Assert.That(visible, Is.GreaterThan(0));
        }

        [Test]
        public void ViewMathPlacesMarkersAndRoundTripsClicks()
        {
            var model = new MapViewModel { Asset = _asset, ViewportSize = new Vector2(400f, 300f) };
            model.CentreWorld = new float2(0f, 0f);
            model.Zoom = 1f;
            Vector2 s = model.WorldToScreen(new float3(10f, 0f, 20f));
            Assert.That(s.x, Is.EqualTo(210f).Within(1e-3f));
            Assert.That(s.y, Is.EqualTo(130f).Within(1e-3f), "north is up");

            model.RotationDegrees = 90f;
            s = model.WorldToScreen(new float3(10f, 0f, 0f));
            Assert.That(s.x, Is.EqualTo(200f).Within(1e-3f));
            Assert.That(s.y, Is.EqualTo(160f).Within(1e-3f), "turned clockwise by 90 degrees, east is down");

            var rng = new System.Random(7);
            for (int i = 0; i < 100; i++)
            {
                model.CentreWorld = new float2((float)rng.NextDouble() * 400f - 200f, (float)rng.NextDouble() * 400f - 200f);
                model.Zoom = 0.2f + (float)rng.NextDouble() * 6f;
                model.RotationDegrees = (float)rng.NextDouble() * 360f;
                var world = new float2((float)rng.NextDouble() * 800f - 400f, (float)rng.NextDouble() * 800f - 400f);
                float2 back = model.ScreenToWorld(model.WorldToScreen(world));
                Assert.That(back.x, Is.EqualTo(world.x).Within(1e-2f));
                Assert.That(back.y, Is.EqualTo(world.y).Within(1e-2f));
            }

            // Zooming about a screen point keeps the world point under it.
            model.RotationDegrees = 30f;
            float2 under = model.ScreenToWorld(new Vector2(120f, 80f));
            model.ZoomAt(new Vector2(120f, 80f), 1.7f);
            float2 after = model.ScreenToWorld(new Vector2(120f, 80f));
            Assert.That(after.x, Is.EqualTo(under.x).Within(1e-2f));
            Assert.That(after.y, Is.EqualTo(under.y).Within(1e-2f));

            // Following a target that faces east turns the map so east is up.
            var go = Track(new GameObject("Player"));
            go.transform.position = new Vector3(50f, 0f, 60f);
            go.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
            model.Zoom = 1f;
            model.FollowTransform(go.transform, true);
            Vector2 ahead = model.WorldToScreen(new float3(60f, 0f, 60f));
            Assert.That(ahead.x, Is.EqualTo(200f).Within(1e-2f));
            Assert.That(ahead.y, Is.EqualTo(140f).Within(1e-2f), "ten metres east is ten pixels up");
        }

        [Test]
        public void ZoomVisibilityClampAndRotationDecideHowMarkersAreShown()
        {
            var map = new WorldMap(_asset, null);
            MarkerHandle city = map.AddMarker(_city, new float3(0f, 0f, 0f), "City");
            MarkerHandle far = map.AddMarker(_pin, new float3(1000f, 0f, 0f), "Far");
            MarkerHandle edge = map.AddMarker(_edge, new float3(1000f, 0f, 0f), "Edge");
            var model = new MapViewModel { Asset = _asset, ViewportSize = new Vector2(400f, 300f), Zoom = 1f };

            Assert.That(model.TryPlaceMarker(in map.GetRecord(city.Slot), out _, out _, out _, out _), "inside the zoom range");
            model.Zoom = 4f;
            Assert.That(model.TryPlaceMarker(in map.GetRecord(city.Slot), out _, out _, out _, out _), Is.False, "zoomed in past the maximum");
            model.Zoom = 0.2f;
            Assert.That(model.TryPlaceMarker(in map.GetRecord(city.Slot), out _, out _, out _, out _), Is.False, "zoomed out past the minimum");
            model.Zoom = 1f;
            Assert.That(model.TryPlaceMarker(in map.GetRecord(far.Slot), out _, out _, out _, out _), Is.False, "off screen");
            Assert.That(model.TryPlaceMarker(in map.GetRecord(edge.Slot), out Vector2 at, out _, out _, out bool clamped));
            Assert.That(clamped);
            Assert.That(at.x, Is.EqualTo(390f).Within(1e-3f), "stuck to the right edge, half an icon inside");
            Assert.That(at.y, Is.EqualTo(150f).Within(1e-3f));

            model.CircularClamp = true;
            Assert.That(model.TryPlaceMarker(in map.GetRecord(edge.Slot), out at, out _, out _, out clamped));
            Assert.That(Vector2.Distance(at, new Vector2(200f, 150f)), Is.EqualTo(140f).Within(1e-2f), "on the circle");

            map.SetDiscovered(city, false);
            model.CircularClamp = false;
            Assert.That(model.TryPlaceMarker(in map.GetRecord(city.Slot), out _, out _, out _, out _), Is.False, "undiscovered");
        }

        [Test]
        public void TriangulationCoversConcavePolygonsInEitherWinding()
        {
            var l = new List<float2> { new float2(0, 0), new float2(10, 0), new float2(10, 4), new float2(4, 4), new float2(4, 10), new float2(0, 10) };
            foreach (bool reverse in new[] { false, true })
            {
                var poly = new List<float2>(l);
                if (reverse)
                {
                    poly.Reverse();
                }

                var indices = new List<int>();
                int triangles = MapGeometry.Triangulate(poly, indices);
                Assert.That(triangles, Is.EqualTo(4), "n - 2 triangles");
                float area = 0f;
                for (int i = 0; i < indices.Count; i += 3)
                {
                    float2 a = poly[indices[i]], b = poly[indices[i + 1]], c = poly[indices[i + 2]];
                    area += math.abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5f;
                }

                Assert.That(area, Is.EqualTo(10f * 4f + 4f * 6f).Within(1e-3f), "the triangles add up to the L-shape's area");
            }
        }

        [Test]
        public void AuthoredMarkersRoundTripAndAreResolvedByTypeName()
        {
            var go = Track(new GameObject("Shop sign"));
            go.transform.position = new Vector3(5f, 1f, 9f);
            go.transform.rotation = Quaternion.Euler(0f, 45f, 0f);
            var marker = go.AddComponent<MapMarker>();
            marker.Type = _city;
            marker.Text = "Shop";
            marker.Discovered = false;

            MapMarkerSet set = MapMarker.CollectScene();
            Assert.That(set.Markers.Count, Is.EqualTo(1));
            MapMarkerSet loaded = MapMarkerSet.FromBytes(set.ToBytes());
            Assert.That(loaded.Markers[0].Text, Is.EqualTo("Shop"));
            Assert.That(loaded.Markers[0].TypeName, Is.EqualTo("City"));
            Assert.That(loaded.Markers[0].Position.z, Is.EqualTo(9f));
            Assert.That(loaded.Markers[0].Yaw, Is.EqualTo(45f).Within(1e-3f));
            Assert.That(loaded.ContentHash(), Is.EqualTo(set.ContentHash()));
            Assert.Throws<System.IO.InvalidDataException>(() => MapMarkerSet.FromBytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));

            var map = new WorldMap(_asset, null);
            map.AddAuthored(loaded);
            Assert.That(map.Count, Is.EqualTo(1));
            Assert.That(map.GetRecord(0).Authored);
            Assert.That(map.GetRecord(0).Discovered, Is.False);
            Assert.That(map.GetRecord(0).Type, Is.SameAs(_city));
        }

        [Test]
        public void MarkersAreBakedIntoTheArchiveAndAppearInTheMap()
        {
            var markers = new MapMarkerSet();
            markers.Markers.Add(new AuthoredMarker { TypeName = "City", Position = new float3(12f, 0f, -34f), Text = "Harbour", Yaw = 10f });
            string root = Path.Combine(Path.GetTempPath(), "lpw_t37_" + Guid.NewGuid().ToString("N"));
            try
            {
                string cache = Path.Combine(root, "cache");
                var context = new BakeContext { Name = "T37", Grid = new ChunkGrid(1f, 3, 64f), Markers = markers };
                using (var baker = new WorldBaker(context, cache, new IBakeStep[] { new MarkerBakeStep() }, Array.Empty<IWorldBakeProcessor>()))
                {
                    Assert.That(baker.RunToCompletion().TotalChunks, Is.EqualTo(1));
                }

                ChunkArchive archive = ChunkArchive.Open(Path.Combine(cache, ArchivePaths.ArchiveFileName));
                MapMarkerSet loaded = MarkerArchive.Load(archive);
                Assert.That(loaded.ContentHash(), Is.EqualTo(markers.ContentHash()));
                var map = new WorldMap(_asset, null);
                map.AddAuthored(loaded);
                Assert.That(map.Count, Is.EqualTo(1));
                Assert.That(map.GetRecord(0).Text, Is.EqualTo("Harbour"));
                Assert.That(MarkerArchive.Load(null).Markers, Is.Empty, "no archive, no markers");

                using (var baker = new WorldBaker(context, cache, new IBakeStep[] { new MarkerBakeStep() }, Array.Empty<IWorldBakeProcessor>()))
                {
                    Assert.That(baker.RunToCompletion().DirtyChunks, Is.EqualTo(0), "unchanged markers rebake nothing");
                }
            }
            finally
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, true);
                }
            }
        }

        [Test]
        public void ViewRefreshWithMovingMarkersAllocatesNothingOncePooled()
        {
            WorldMap map = MapWithMarkers(out _);
            var owner = Track(new GameObject("Owner"));
            MarkerHandle follower = map.AddMarker(_pin, owner.transform, "Me");
            var size = new Vector2(400f, 300f);
            var toolkit = new MapView { ViewportOverride = size };
            toolkit.Map = map;
            var viewGo = Track(new GameObject("Map", typeof(RectTransform), typeof(MapViewUGUI)));
            ((RectTransform)viewGo.transform).sizeDelta = size;
            var ugui = viewGo.GetComponent<MapViewUGUI>();
            ugui.SetMap(map);
            for (int i = 0; i < 5; i++)
            {
                owner.transform.position = new Vector3(i, 0f, i);
                map.Tick();
                toolkit.Refresh(false);
                ugui.Refresh(false);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                owner.transform.position = new Vector3(i * 0.5f, 0f, -i * 0.25f);
                map.Tick();
                toolkit.Refresh(false);
                ugui.Refresh(false);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Debug.Log($"T-37 view refresh with a moving marker, both controls x 100 frames: {allocated} bytes allocated");
            Assert.That(map.IsValid(follower));
            Assert.That(allocated, Is.Zero);
        }

        private WorldMap MapWithMarkers(out MarkerHandle[] handles)
        {
            var set = new ZoneSet();
            var zone = new ZoneDefinition { Name = "Old Town", Color = Color.red };
            zone.Shapes.Add(ZoneShape.CreatePolygon(new[] { new float2(-50f, -50f), new float2(50f, -50f), new float2(50f, 50f), new float2(-50f, 50f) }, -100f, 100f));
            set.Add(zone);
            var map = new WorldMap(_asset, new ZoneIndex(set));
            handles = new[]
            {
                map.AddMarker(_pin, new float3(10f, 0f, 20f), "Well"),
                map.AddMarker(_city, new float3(-60f, 0f, 30f), "Town"),
                map.AddMarker(_edge, new float3(900f, 0f, 0f), "Far"),
                map.AddMarker(_label, new float3(0f, 0f, -40f), "Lake"),
                map.AddMarker(_pin, new float3(2000f, 0f, 0f), "Gone"),
            };
            return map;
        }

        [Test]
        public void UiToolkitAndUguiPlaceTheSameMarkersAtTheSamePositions()
        {
            WorldMap map = MapWithMarkers(out MarkerHandle[] handles);
            var size = new Vector2(400f, 300f);

            var toolkit = new MapView { ViewportOverride = size };
            toolkit.Map = map;
            toolkit.Model.CentreWorld = new float2(0f, 0f);
            toolkit.Model.Zoom = 1f;
            toolkit.Model.RotationDegrees = 25f;
            toolkit.Refresh(true);

            var canvas = Track(new GameObject("Canvas", typeof(RectTransform)));
            var viewGo = Track(new GameObject("Map", typeof(RectTransform), typeof(MapViewUGUI)));
            viewGo.transform.SetParent(canvas.transform, false);
            ((RectTransform)viewGo.transform).sizeDelta = size;
            var ugui = viewGo.GetComponent<MapViewUGUI>();
            ugui.SetMap(map);
            ugui.Model.CentreWorld = new float2(0f, 0f);
            ugui.Model.Zoom = 1f;
            ugui.Model.RotationDegrees = 25f;
            ugui.Refresh(true);

            Assert.That(toolkit.VisibleMarkerCount, Is.EqualTo(4), "Well, Town (zoom 1 is inside 0.5 to 2), Far (clamped to the edge) and Lake; Gone is off screen");
            Assert.That(ugui.VisibleMarkerCount, Is.EqualTo(toolkit.VisibleMarkerCount));
            foreach (MarkerHandle h in handles)
            {
                bool a = toolkit.TryGetMarkerScreenPosition(h, out Vector2 pa);
                bool b = ugui.TryGetMarkerScreenPosition(h, out Vector2 pb);
                Assert.That(a, Is.EqualTo(b), "visibility of marker " + h.Slot);
                if (a)
                {
                    Assert.That(Vector2.Distance(pa, pb), Is.LessThan(1e-3f), "position of marker " + h.Slot);
                }
            }

            // A marker added at runtime appears at the matching position, follows its transform and obeys zoom visibility.
            var owner = Track(new GameObject("Owner"));
            owner.transform.position = new Vector3(-20f, 0f, -10f);
            MarkerHandle follower = map.AddMarker(_city, owner.transform, "Me");
            toolkit.Refresh(false);
            ugui.Refresh(false);
            Assert.That(toolkit.TryGetMarkerScreenPosition(follower, out Vector2 at));
            Vector2 expected = toolkit.Model.WorldToScreen(new float3(-20f, 0f, -10f));
            Assert.That(Vector2.Distance(at, expected), Is.LessThan(1e-3f));
            owner.transform.position = new Vector3(30f, 0f, 15f);
            map.Tick();
            toolkit.Refresh(false);
            ugui.Refresh(false);
            Assert.That(toolkit.TryGetMarkerScreenPosition(follower, out at));
            Assert.That(Vector2.Distance(at, toolkit.Model.WorldToScreen(new float3(30f, 0f, 15f))), Is.LessThan(1e-3f), "the marker follows");
            Assert.That(ugui.TryGetMarkerScreenPosition(follower, out Vector2 atU));
            Assert.That(Vector2.Distance(at, atU), Is.LessThan(1e-3f));
            toolkit.Model.Zoom = 4f;
            ugui.Model.Zoom = 4f;
            toolkit.Refresh(false);
            ugui.Refresh(false);
            Assert.That(toolkit.TryGetMarkerScreenPosition(follower, out _), Is.False, "zoom visibility: the city type hides above zoom 2");
            Assert.That(ugui.TryGetMarkerScreenPosition(follower, out _), Is.False);

            // Click to world position.
            float2 clicked = float2.zero;
            ugui.MapClicked += w => clicked = w;
            ugui.Model.Zoom = 1f;
            ugui.Model.RotationDegrees = 0f;
            ugui.Model.CentreWorld = new float2(100f, 50f);
            ugui.Refresh(true);
            ugui.OnPointerClick(new PointerEventData(null) { position = new Vector2(50f, -40f) });
            Assert.That(clicked.x, Is.EqualTo(150f).Within(0.5f), "50 px right of the centre is 50 m east");
            Assert.That(clicked.y, Is.EqualTo(10f).Within(0.5f), "40 px below the centre is 40 m south");
        }
    }
}
