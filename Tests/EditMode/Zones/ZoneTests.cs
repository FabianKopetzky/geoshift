using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Zones;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-34: zone data, shapes, index and queries. Nested zones and a 3D cave zone, smooth feathering, categorical and
    /// numeric blending, the query cost with 200 zones, schema changes that keep values and the archive section.
    /// </summary>
    public class ZoneTests
    {
        private static readonly float2[] Square = { new float2(-100f, -100f), new float2(100f, -100f), new float2(100f, 100f), new float2(-100f, 100f) };
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lpw_zones_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        private static ZoneSet NewSet()
        {
            var set = new ZoneSet();
            ZoneSchema schema = ZoneSchema.CreateStarter();
            set.SyncSchema(schema);
            UnityEngine.Object.DestroyImmediate(schema);
            return set;
        }

        private static ZoneDefinition Zone(string name, int priority, float feather, params ZoneShape[] shapes)
        {
            var z = new ZoneDefinition { Name = name, Priority = priority, Feather = feather };
            z.Shapes.AddRange(shapes);
            return z;
        }

        private static ZoneShape Square2(float half, float minY = -10f, float maxY = 300f, float cx = 0f, float cz = 0f)
        {
            return ZoneShape.CreatePolygon(new[]
            {
                new float2(cx - half, cz - half), new float2(cx + half, cz - half), new float2(cx + half, cz + half), new float2(cx - half, cz + half),
            }, minY, maxY);
        }

        [Test]
        public void NestedZonesAndCaveZoneUnderMountain()
        {
            var set = NewSet();
            ZoneDefinition north = set.Add(Zone("Northlands", 0, 0f, Square2(100f)));
            ZoneDefinition forest = Zone("Forest", 0, 0f, Square2(30f, cx: 40f, cz: 40f));
            forest.ParentId = north.Id;
            set.Add(forest);
            ZoneDefinition mountain = set.Add(Zone("Mountain", 1, 0f, ZoneShape.CreatePolygon(new[] { new float2(-60f, -60f), new float2(0f, -60f), new float2(0f, 0f), new float2(-60f, 0f) }, 0f, 150f)));
            ZoneDefinition cave = set.Add(Zone("Cave", 5, 0f, ZoneShape.CreateBox(new float3(-30f, 20f, -30f), new float3(20f, 6f, 20f), 30f)));

            var index = new ZoneIndex(set);
            Assert.That(index.GetZoneAt(new float3(40f, 5f, 40f)).Name, Is.EqualTo("Forest"), "child beats parent at equal priority");
            Assert.That(index.GetZoneAt(new float3(-80f, 5f, 80f)).Name, Is.EqualTo("Northlands"));
            Assert.That(index.GetZoneAt(new float3(150f, 5f, 0f)), Is.Null);
            Assert.That(index.GetZoneAt(new float3(-30f, 20f, -30f)).Name, Is.EqualTo("Cave"), "inside the cave");
            Assert.That(index.GetZoneAt(new float3(-30f, 100f, -30f)).Name, Is.EqualTo("Mountain"), "on the mountain above the cave");
            Assert.That(index.GetZoneAt(new float3(-30f, 40f, -30f)).Name, Is.EqualTo("Mountain"), "in the rock between");

            var stack = new List<ZoneDefinition>();
            Assert.That(index.GetZonesAt(new float3(-30f, 20f, -30f), stack), Is.EqualTo(3));
            CollectionAssert.AreEqual(new[] { "Cave", "Mountain", "Northlands" }, new[] { stack[0].Name, stack[1].Name, stack[2].Name });
            Assert.That(index.GetZoneByName("Forest").Id, Is.EqualTo(forest.Id));
            Assert.That(index.GetZoneById(cave.Id).Name, Is.EqualTo("Cave"));
            Assert.That(index.GetZoneById("nope"), Is.Null);
            Assert.That(mountain, Is.Not.Null);
        }

        [Test]
        public void ShapeDistancesAreSignedAndExact()
        {
            ZoneShape sphere = ZoneShape.CreateSphere(new float3(10f, 0f, 0f), 5f);
            Assert.That(sphere.SignedDistance(new float3(10f, 0f, 0f)), Is.EqualTo(-5f).Within(1e-4f));
            Assert.That(sphere.SignedDistance(new float3(20f, 0f, 0f)), Is.EqualTo(5f).Within(1e-4f));

            ZoneShape box = ZoneShape.CreateBox(float3.zero, new float3(4f, 2f, 6f), 90f); // yaw turns x and z
            Assert.That(box.SignedDistance(new float3(2.5f, 0f, 0f)), Is.EqualTo(-0.5f).Within(1e-4f), "after 90° the long axis runs along x");
            Assert.That(box.SignedDistance(new float3(4f, 0f, 0f)), Is.EqualTo(1f).Within(1e-4f));

            ZoneShape poly = Square2(10f, 0f, 20f);
            Assert.That(poly.SignedDistance(new float3(0f, 10f, 0f)), Is.EqualTo(-10f).Within(1e-4f));
            Assert.That(poly.SignedDistance(new float3(14f, 10f, 0f)), Is.EqualTo(4f).Within(1e-4f));
            Assert.That(poly.SignedDistance(new float3(0f, 25f, 0f)), Is.EqualTo(5f).Within(1e-4f), "above the Y range");

            var cube = new List<float3>();
            for (int i = 0; i < 8; i++)
            {
                cube.Add(new float3((i & 1) * 2f - 1f, ((i >> 1) & 1) * 2f - 1f, ((i >> 2) & 1) * 2f - 1f) * 3f);
            }

            cube.Add(float3.zero); // an interior point must not break the hull
            ZoneShape hull = ZoneShape.CreateHull(cube);
            Assert.That(hull.SignedDistance(float3.zero), Is.EqualTo(-3f).Within(1e-3f));
            Assert.That(hull.SignedDistance(new float3(5f, 0f, 0f)), Is.EqualTo(2f).Within(1e-3f));
            Assert.That(hull.SignedDistance(new float3(2.9f, 2.9f, -2.9f)), Is.LessThan(0f));
        }

        [Test]
        public void FeatheredTemperatureChangesSmoothlyAndMonotonically()
        {
            var set = NewSet();
            ZoneDefinition world = set.Add(Zone("Temperate", 0, 0f, Square2(500f)));
            world.Values["Temperature"] = ZoneValue.FromFloat(10f);
            ZoneDefinition hot = Zone("Desert", 1, 20f, Square2(100f, -500f, 500f)); // a tall range: only the east border feathers here
            hot.Values["Temperature"] = ZoneValue.FromFloat(40f);
            hot.ParentId = world.Id;
            set.Add(hot);
            var index = new ZoneIndex(set);

            // Walk east from deep inside the desert (x = 60) across its border (x = 100) to open land: only ever cooler, never a jump.
            float previous = float.MaxValue;
            float maxStep = 0f;
            float first = 0f, last = 0f;
            for (float x = 60f; x <= 140f; x += 0.25f)
            {
                float t = index.GetFloat(new float3(x, 5f, 0f), "Temperature");
                if (x == 60f)
                {
                    first = t;
                }
                else
                {
                    maxStep = Math.Max(maxStep, Math.Abs(t - previous));
                }

                Assert.That(t, Is.LessThanOrEqualTo(previous + 1e-4f), "monotonic at x = " + x);
                last = t;
                previous = t;
            }

            Assert.That(first, Is.EqualTo(40f).Within(1e-3f), "deep inside the desert");
            Assert.That(index.GetFloat(new float3(100f, 5f, 0f), "Temperature"), Is.EqualTo(10f).Within(1e-3f), "on the border the desert has no influence yet");
            Assert.That(index.GetFloat(new float3(90f, 5f, 0f), "Temperature"), Is.EqualTo(25f).Within(1e-3f), "half a feather inside: halfway");
            Assert.That(maxStep, Is.LessThan(30f / 20f * 0.25f + 1e-3f), "no jump larger than the slope of the feather");
            Assert.That(last, Is.EqualTo(10f).Within(1e-3f));
        }

        [Test]
        public void CategoricalTakesHighestPriorityAndNumbersInheritFromTheParent()
        {
            var set = NewSet();
            ZoneDefinition a = set.Add(Zone("A", 0, 0f, Square2(100f)));
            a.Values["Ambient Audio"] = ZoneValue.FromString("wind");
            a.Values["Danger Level"] = ZoneValue.FromInt(2);
            ZoneDefinition b = Zone("B", 3, 0f, Square2(20f));
            b.ParentId = a.Id;
            b.Values["Ambient Audio"] = ZoneValue.FromString("birds");
            set.Add(b);
            ZoneDefinition c = Zone("C", 9, 0f, Square2(5f));
            c.ParentId = b.Id; // sets nothing: inherits from B and A
            set.Add(c);
            var index = new ZoneIndex(set);

            Assert.That(index.GetString(new float3(0f, 5f, 0f), "Ambient Audio"), Is.EqualTo("birds"), "C has no value: B's applies (parent)");
            Assert.That(index.GetString(new float3(50f, 5f, 0f), "Ambient Audio"), Is.EqualTo("wind"));
            Assert.That(index.GetString(new float3(500f, 5f, 0f), "Ambient Audio"), Is.EqualTo(""), "outside every zone: the schema default");
            Assert.That(index.GetInt(new float3(0f, 5f, 0f), "Danger Level"), Is.EqualTo(2), "inherited through B from A");
            Assert.That(index.GetProperty<float>(new float3(500f, 5f, 0f), "Temperature"), Is.EqualTo(15f), "schema default");
            Assert.That(index.GetProperty<int>(new float3(0f, 5f, 0f), "Danger Level"), Is.EqualTo(2));
            Assert.That(index.GetProperty<string>(new float3(0f, 5f, 0f), "Ambient Audio"), Is.EqualTo("birds"));
            Assert.That(index.GetProperty<float>(new float3(0f, 5f, 0f), "Unknown"), Is.EqualTo(0f));
            Assert.That(index.HasProperty("Humidity"), Is.True);
        }

        [Test]
        public void ColoursBlendAndCustomTypesAreUsed()
        {
            var set = new ZoneSet();
            set.Properties.Add(new ZonePropertyDefinition { Key = "Tint", Type = ZonePropertyType.Color, DefaultColor = Color.black });
            set.Properties.Add(new ZonePropertyDefinition { Key = "Mood", Type = ZonePropertyType.Custom, CustomTypeId = "mood" });
            ZoneDefinition z = Zone("Z", 0, 10f, Square2(50f));
            z.Values["Tint"] = ZoneValue.FromColor(Color.white);
            z.Values["Mood"] = new ZoneValue { X = 8f };
            set.Add(z);
            var types = new ZoneTypeRegistry();
            types.Register(new DoubleMood());
            var index = new ZoneIndex(set, types);

            Color half = index.GetColor(new float3(45f, 0f, 0f), "Tint"); // 5 m inside a 10 m feather: half weight
            Assert.That(half.r, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(index.GetFloat(new float3(0f, 0f, 0f), "Mood"), Is.EqualTo(16f), "custom blend ran (value doubled)");
            Assert.That(index.GetFloat(new float3(45f, 0f, 0f), "Mood"), Is.EqualTo(8f).Within(1e-3f), "t = 0.5: lerp(0, 16, 0.5)");
        }

        private sealed class DoubleMood : IZonePropertyType
        {
            public string Id => "mood";

            public bool Blendable => true;

            public ZoneValue Blend(in ZoneValue a, in ZoneValue b, float t) => new ZoneValue { X = Mathf.Lerp(a.X, b.X * 2f, t) };
        }

        [Test]
        public void AddingAPropertyKeepsExistingValuesAndFilesRoundTrip()
        {
            var set = NewSet();
            ZoneDefinition z = Zone("Z", 2, 5f, Square2(50f), ZoneShape.CreateSphere(new float3(0f, 0f, 200f), 20f));
            z.Tags.Add("safe");
            z.Values["Temperature"] = ZoneValue.FromFloat(-7.5f);
            z.Values["Ambient Audio"] = ZoneValue.FromString("snow");
            set.Add(z);

            ZoneSchema schema = ZoneSchema.CreateStarter();
            schema.Add(new ZonePropertyDefinition { Key = "Radiation", Type = ZonePropertyType.Float, DefaultNumber = 3f });
            schema.Properties.Reverse(); // reordering must not matter either
            Assert.That(set.SyncSchema(schema), Is.True);
            UnityEngine.Object.DestroyImmediate(schema);
            Assert.That(set.Properties.Count, Is.EqualTo(5));

            var index = new ZoneIndex(set);
            Assert.That(index.GetFloat(new float3(0f, 0f, 0f), "Temperature"), Is.EqualTo(-7.5f));
            Assert.That(index.GetString(new float3(0f, 0f, 0f), "Ambient Audio"), Is.EqualTo("snow"));
            Assert.That(index.GetFloat(new float3(0f, 0f, 0f), "Radiation"), Is.EqualTo(3f), "new property: default");

            byte[] bytes = set.ToBytes();
            ZoneSet back = ZoneSet.FromBytes(bytes);
            Assert.That(back.ToBytes(), Is.EqualTo(bytes), "write, read, write is stable");
            Assert.That(back.ContentHash(), Is.EqualTo(set.ContentHash()));
            Assert.That(back.Zones[0].Shapes.Count, Is.EqualTo(2));
            Assert.That(back.Zones[0].Tags, Is.EqualTo(new[] { "safe" }));
            Assert.Throws<InvalidDataException>(() => ZoneSet.FromBytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
            Assert.Throws<InvalidDataException>(() => ZoneSet.FromBytes(bytes, 0, bytes.Length - 10));
        }

        [Test]
        public void QueryCostWith200ZonesIsUnderFiveMicroseconds()
        {
            var set = NewSet();
            var rng = new Rng(1234u);
            for (int i = 0; i < 200; i++)
            {
                float cx = rng.NextFloat(-1900f, 1900f), cz = rng.NextFloat(-1900f, 1900f);
                float half = rng.NextFloat(20f, 150f);
                var poly = new List<float2>();
                for (int k = 0; k < 12; k++) // 12-corner polygons: a realistic cost
                {
                    float a = k / 12f * math.PI * 2f;
                    poly.Add(new float2(cx + math.cos(a) * half * rng.NextFloat(0.7f, 1f), cz + math.sin(a) * half * rng.NextFloat(0.7f, 1f)));
                }

                ZoneDefinition z = Zone("Z" + i, i % 7, i % 3 * 10f, ZoneShape.CreatePolygon(poly, -50f, 400f));
                z.Values["Temperature"] = ZoneValue.FromFloat(i % 50);
                z.Values["Ambient Audio"] = ZoneValue.FromString("a" + i);
                set.Add(z);
            }

            var index = new ZoneIndex(set);
            var points = new float3[4096];
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = new float3(rng.NextFloat(-2000f, 2000f), rng.NextFloat(0f, 200f), rng.NextFloat(-2000f, 2000f));
            }

            float sink = 0f;
            for (int i = 0; i < 2000; i++)
            {
                sink += index.GetFloat(points[i & 4095], "Temperature") + (index.GetZoneAt(points[i & 4095]) != null ? 1 : 0);
            }

            const int Iterations = 200000;
            double getFloatMicros = 0.0, mixedMicros = 0.0;
            int collected = -1;
            for (int attempt = 0; attempt < 3 && collected != 0; attempt++)
            {
                GC.Collect(); // another thread of the editor may still trigger a collection: allow a few attempts
                int collections = GC.CollectionCount(0);
                var clock = Stopwatch.StartNew();
                for (int i = 0; i < Iterations; i++)
                {
                    sink += index.GetFloat(points[i & 4095], "Temperature");
                }

                getFloatMicros = clock.Elapsed.TotalMilliseconds * 1000.0 / Iterations;
                clock.Restart();
                for (int i = 0; i < Iterations; i++)
                {
                    sink += index.GetString(points[i & 4095], "Ambient Audio").Length;
                    sink += index.GetZoneAt(points[(i * 7) & 4095]) != null ? 1 : 0;
                }

                mixedMicros = clock.Elapsed.TotalMilliseconds * 1000.0 / (Iterations * 2);
                collected = GC.CollectionCount(0) - collections;
            }

            UnityEngine.Debug.Log($"[Geoshift] Zone queries with 200 zones: GetFloat {getFloatMicros:F2} µs, GetString/GetZoneAt {mixedMicros:F2} µs average over {Iterations} (sink {sink}).");
            Assert.That(getFloatMicros, Is.LessThan(5.0));
            Assert.That(mixedMicros, Is.LessThan(5.0));
            Assert.That(collected, Is.EqualTo(0), "queries allocate nothing");
        }

        [Test]
        public void ZonesAreBakedIntoTheArchiveAndLoadBack()
        {
            var set = NewSet();
            ZoneDefinition z = Zone("Meadow", 1, 8f, Square2(60f), ZoneShape.CreateBox(new float3(0f, 30f, 0f), new float3(10f, 10f, 10f), 15f));
            z.Values["Humidity"] = ZoneValue.FromFloat(0.9f);
            set.Add(z);
            var grid = new ChunkGrid(1f, 3, 64f);
            string cache = Path.Combine(_root, "cache");
            var context = new BakeContext { Name = "T34", Grid = grid, Zones = set };
            BakeStatistics stats;
            using (var baker = new WorldBaker(context, cache, new IBakeStep[] { new ZoneBakeStep() }, Array.Empty<IWorldBakeProcessor>()))
            {
                stats = baker.RunToCompletion();
            }

            Assert.That(stats.TotalChunks, Is.EqualTo(1));
            ChunkArchive archive = ChunkArchive.Open(Path.Combine(cache, ArchivePaths.ArchiveFileName));
            ZoneSet loaded = ZoneArchive.Load(archive);
            Assert.That(loaded.ContentHash(), Is.EqualTo(set.ContentHash()));
            var index = new ZoneIndex(loaded);
            Assert.That(index.GetFloat(new float3(0f, 5f, 0f), "Humidity"), Is.EqualTo(0.9f).Within(1e-4f));
            Assert.That(index.GetZoneAt(new float3(0f, 30f, 0f)).Name, Is.EqualTo("Meadow"));

            // A second bake of unchanged zones rebakes nothing; an edit rebakes the section.
            using (var baker = new WorldBaker(context, cache, new IBakeStep[] { new ZoneBakeStep() }, Array.Empty<IWorldBakeProcessor>()))
            {
                Assert.That(baker.RunToCompletion().DirtyChunks, Is.EqualTo(0));
            }

            z.Priority = 4;
            set.MarkChanged();
            using (var baker = new WorldBaker(context, cache, new IBakeStep[] { new ZoneBakeStep() }, Array.Empty<IWorldBakeProcessor>()))
            {
                Assert.That(baker.RunToCompletion().DirtyChunks, Is.EqualTo(1));
            }

            Assert.That(ZoneArchive.Load(ChunkArchive.Open(Path.Combine(cache, ArchivePaths.ArchiveFileName))).Zones[0].Priority, Is.EqualTo(4));
        }

        [Test]
        public void EmptyIndexAnswersEverything()
        {
            var index = new ZoneIndex();
            Assert.That(index.GetZoneAt(float3.zero), Is.Null);
            Assert.That(index.GetFloat(float3.zero, "x"), Is.EqualTo(0f));
            Assert.That(index.GetZoneStackAt(float3.zero, new List<ZoneHit>()), Is.EqualTo(0));
        }
    }
}
