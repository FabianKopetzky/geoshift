using System.Collections.Generic;
using LowPolyWorldbuilder.Zones;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-35: the zone tracker (one entered and one exited event per crossing, no chatter on a jittering border), the volume
    /// blender (weights change smoothly across a feather and follow the priority stack), ambience crossfades without
    /// jumps, and the map accessor.
    /// </summary>
    public class ZoneHookTests
    {
        private readonly List<Object> _destroy = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (Object o in _destroy)
            {
                if (o != null)
                {
                    Object.DestroyImmediate(o);
                }
            }

            _destroy.Clear();
        }

        private static ZoneShape Square(float half, float cx = 0f, float cz = 0f, float minY = -50f, float maxY = 300f)
        {
            return ZoneShape.CreatePolygon(new[] { new float2(cx - half, cz - half), new float2(cx + half, cz - half), new float2(cx + half, cz + half), new float2(cx - half, cz + half) }, minY, maxY);
        }

        private static ZoneDefinition Zone(ZoneSet set, string name, int priority, float feather, ZoneShape shape, string parent = "")
        {
            var z = new ZoneDefinition { Name = name, Priority = priority, Feather = feather, ParentId = parent };
            z.Shapes.Add(shape);
            set.Add(z);
            return z;
        }

        private ZoneTracker NewTracker(ZoneIndex index, out List<string> log)
        {
            var go = new GameObject("Player");
            _destroy.Add(go);
            var tracker = go.AddComponent<ZoneTracker>();
            tracker.Hysteresis = 1f;
            tracker.UseIndex(index);
            var events = new List<string>();
            tracker.OnZoneEntered += z => events.Add("enter " + z.Name);
            tracker.OnZoneExited += z => events.Add("exit " + z.Name);
            tracker.OnZoneChanged += (a, b) => events.Add("change " + (a?.Name ?? "-") + ">" + (b?.Name ?? "-"));
            log = events;
            return tracker;
        }

        private static void Move(ZoneTracker tracker, float x, float z = 0f)
        {
            tracker.transform.position = new Vector3(x, 5f, z);
            tracker.Poll();
        }

        [Test]
        public void WalkingBackAndForthRaisesOneEnterAndOneExitPerCrossing()
        {
            var set = new ZoneSet();
            Zone(set, "Arena", 0, 0f, Square(50f));
            ZoneTracker tracker = NewTracker(new ZoneIndex(set), out List<string> log);

            // Four crossings of the east border at x = 50, in 0.25 m steps with a 0.3 m jitter on every step.
            float[] waypoints = { 20f, 80f, 20f, 80f, 20f };
            float x = waypoints[0];
            Move(tracker, x);
            int step = 0;
            for (int w = 1; w < waypoints.Length; w++)
            {
                while (Mathf.Abs(x - waypoints[w]) > 0.01f)
                {
                    x = Mathf.MoveTowards(x, waypoints[w], 0.25f);
                    Move(tracker, x + ((step++ & 1) == 0 ? 0.3f : -0.3f));
                }
            }

            CollectionAssert.AreEqual(new[]
            {
                "enter Arena", "change ->Arena", // placed inside at the start
                "exit Arena", "change Arena>-",
                "enter Arena", "change ->Arena",
                "exit Arena", "change Arena>-",
                "enter Arena", "change ->Arena",
            }, log);
        }

        [Test]
        public void JitteringOnABorderRaisesNothing()
        {
            var set = new ZoneSet();
            Zone(set, "Arena", 0, 0f, Square(50f));
            ZoneTracker tracker = NewTracker(new ZoneIndex(set), out List<string> log);
            Move(tracker, 40f);
            log.Clear();
            for (int i = 0; i < 400; i++)
            {
                Move(tracker, 50f + (i % 2 == 0 ? 0.6f : -0.6f)); // ±0.6 m around the border, hysteresis 1 m
            }

            Assert.That(log, Is.Empty, "no chatter inside the dead band");

            // Without hysteresis the same walk chatters: that is what the band prevents.
            tracker.Hysteresis = 0f;
            for (int i = 0; i < 20; i++)
            {
                Move(tracker, 50f + (i % 2 == 0 ? 0.6f : -0.6f));
            }

            Assert.That(log.Count, Is.GreaterThan(10));
        }

        [Test]
        public void NestedZonesChangeThePrimaryZone()
        {
            var set = new ZoneSet();
            ZoneDefinition north = Zone(set, "Northlands", 0, 0f, Square(100f));
            Zone(set, "Forest", 1, 0f, Square(20f, 40f, 40f), north.Id);
            ZoneTracker tracker = NewTracker(new ZoneIndex(set), out List<string> log);
            Move(tracker, -50f, -50f);
            Move(tracker, 40f, 40f);
            Move(tracker, 120f, 0f);
            CollectionAssert.AreEqual(new[]
            {
                "enter Northlands", "change ->Northlands",
                "enter Forest", "change Northlands>Forest",
                "exit Northlands", "exit Forest", "change Forest>-",
            }, log);
            Assert.That(tracker.Current, Is.Null);
        }

        [Test]
        public void UnityEventsCarryZoneNames()
        {
            var set = new ZoneSet();
            Zone(set, "Arena", 0, 0f, Square(50f));
            ZoneTracker tracker = NewTracker(new ZoneIndex(set), out _);
            var names = new List<string>();
            tracker.EnteredEvent.AddListener(n => names.Add("in:" + n));
            tracker.ExitedEvent.AddListener(n => names.Add("out:" + n));
            tracker.ChangedEvent.AddListener((a, b) => names.Add("ch:" + a + "/" + b));
            Move(tracker, 0f);
            Move(tracker, 200f);
            CollectionAssert.AreEqual(new[] { "in:Arena", "ch:/Arena", "out:Arena", "ch:Arena/" }, names);
        }

        [Test]
        public void VolumeWeightsChangeSmoothlyAcrossTheFeatherAndFollowThePriorityStack()
        {
            var set = new ZoneSet();
            ZoneDefinition world = Zone(set, "Plains", 0, 0f, Square(300f, minY: -500f, maxY: 500f));
            Zone(set, "Swamp", 1, 20f, Square(100f, minY: -500f, maxY: 500f), world.Id);
            var index = new ZoneIndex(set);

            var plainsGo = new GameObject("PlainsVolume");
            var swampGo = new GameObject("SwampVolume");
            var blenderGo = new GameObject("Blender");
            _destroy.Add(plainsGo);
            _destroy.Add(swampGo);
            _destroy.Add(blenderGo);
            Volume plains = plainsGo.AddComponent<Volume>();
            Volume swamp = swampGo.AddComponent<Volume>();
            var blender = blenderGo.AddComponent<ZoneVolumeBlender>();
            blender.FadeSeconds = 0f;
            blender.UseIndex(index);
            blender.Entries.Add(new ZoneVolumeBlender.Entry { ZoneName = "Plains", Volume = plains });
            blender.Entries.Add(new ZoneVolumeBlender.Entry { ZoneName = "Swamp", Volume = swamp });

            float previousSwamp = 1.1f, maxStep = 0f;
            for (float x = 60f; x <= 130f; x += 0.25f)
            {
                blender.Evaluate(new float3(x, 5f, 0f), 0f);
                Assert.That(swamp.weight, Is.LessThanOrEqualTo(previousSwamp + 1e-4f), "swamp weight only falls walking out, x = " + x);
                Assert.That(plains.weight + swamp.weight, Is.EqualTo(1f).Within(1e-4f), "the stack shares 1 between the zones, x = " + x);
                if (previousSwamp <= 1f)
                {
                    maxStep = Mathf.Max(maxStep, Mathf.Abs(previousSwamp - swamp.weight));
                }

                previousSwamp = swamp.weight;
            }

            Assert.That(maxStep, Is.LessThan(1f / 20f * 0.25f + 1e-3f), "no jump larger than the feather's slope");
            blender.Evaluate(new float3(0f, 5f, 0f), 0f);
            Assert.That(swamp.weight, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(plains.weight, Is.EqualTo(0f).Within(1e-4f), "deep in the swamp the higher priority takes it all");
            blender.Evaluate(new float3(200f, 5f, 0f), 0f);
            Assert.That(swamp.weight, Is.EqualTo(0f));
            Assert.That(plains.weight, Is.EqualTo(1f).Within(1e-4f));
            blender.Evaluate(new float3(500f, 5f, 0f), 0f);
            Assert.That(plains.weight, Is.EqualTo(0f), "outside every zone");

            // With a fade a teleport ramps instead of jumping.
            blender.FadeSeconds = 1f;
            blender.Evaluate(new float3(0f, 5f, 0f), 0.1f);
            Assert.That(swamp.weight, Is.EqualTo(0.1f).Within(1e-4f));
        }

        [Test]
        public void AmbienceCrossfadesWithoutJumps()
        {
            var set = new ZoneSet();
            set.Properties.Add(new ZonePropertyDefinition { Key = "Ambient Audio", Type = ZonePropertyType.String });
            ZoneDefinition meadow = Zone(set, "Meadow", 0, 0f, Square(50f));
            meadow.Values["Ambient Audio"] = ZoneValue.FromString("birds");
            ZoneDefinition cave = Zone(set, "Cave", 1, 0f, Square(50f, 200f));
            cave.Values["Ambient Audio"] = ZoneValue.FromString("DRIPS");
            var go = new GameObject("Ambience");
            _destroy.Add(go);
            var ambience = go.AddComponent<ZoneAmbience>();
            ambience.UseIndex(new ZoneIndex(set));
            ambience.FadeSeconds = 2f;
            ambience.Sounds.Add(new ZoneAmbience.Sound { Key = "birds" });
            ambience.Sounds.Add(new ZoneAmbience.Sound { Key = "drips" });

            const float Dt = 1f / 60f;
            for (int i = 0; i < 200; i++)
            {
                ambience.Step(new Vector3(0f, 5f, 0f), Dt);
            }

            Assert.That(ambience.Mixer.Fade(0), Is.EqualTo(1f));
            Assert.That(ambience.Mixer.Fade(1), Is.EqualTo(0f));

            float last0 = 1f, last1 = 0f, maxJump = 0f;
            int steps = 0;
            while (ambience.Mixer.Fade(1) < 1f && steps < 1000)
            {
                ambience.Step(new Vector3(200f, 5f, 0f), Dt);
                float f0 = ambience.Mixer.Fade(0), f1 = ambience.Mixer.Fade(1);
                maxJump = Mathf.Max(maxJump, Mathf.Abs(f0 - last0), Mathf.Abs(f1 - last1));
                Assert.That(f0 + f1, Is.EqualTo(1f).Within(1e-4f), "the crossfade always sums to 1");
                last0 = f0;
                last1 = f1;
                steps++;
            }

            Assert.That(steps, Is.InRange(118, 122), "two seconds at 60 Hz");
            Assert.That(maxJump, Is.LessThanOrEqualTo(Dt / 2f + 1e-5f), "no step larger than dt / fade (no clicks)");
            Assert.That(ambience.Mixer.Fade(0), Is.EqualTo(0f));

            // Leaving every zone fades everything out.
            for (int i = 0; i < 200; i++)
            {
                ambience.Step(new Vector3(-900f, 5f, 0f), Dt);
            }

            Assert.That(ambience.Mixer.Fade(1), Is.EqualTo(0f));
        }

        [Test]
        public void MapAccessorGivesOutlinesAndLabels()
        {
            var set = new ZoneSet();
            Zone(set, "Plains", 0, 0f, Square(100f));
            var cave = Zone(set, "Cave", 5, 0f, ZoneShape.CreateBox(new float3(10f, 0f, 20f), new float3(8f, 4f, 6f), 90f));
            cave.Shapes.Add(ZoneShape.CreateSphere(new float3(-30f, 0f, 0f), 5f));
            var index = new ZoneIndex(set);
            IReadOnlyList<ZoneMapEntry> entries = index.MapEntries;
            Assert.That(entries.Count, Is.EqualTo(3), "one entry per shape");
            Assert.That(entries[0].Label, Is.EqualTo("Plains"), "drawn low priority first");
            Assert.That(entries[0].Outline.Length, Is.EqualTo(4));
            Assert.That(entries[0].LabelPosition.x, Is.EqualTo(0f).Within(1e-3f));
            ZoneMapEntry box = entries[1];
            Assert.That(box.Zone.Name, Is.EqualTo("Cave"));
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (float2 p in box.Outline)
            {
                minX = Mathf.Min(minX, p.x);
                maxX = Mathf.Max(maxX, p.x);
                minZ = Mathf.Min(minZ, p.y);
                maxZ = Mathf.Max(maxZ, p.y);
            }

            Assert.That(maxX - minX, Is.EqualTo(6f).Within(1e-3f), "the box is turned 90°: its 6 m side runs along x");
            Assert.That(maxZ - minZ, Is.EqualTo(8f).Within(1e-3f));
            Assert.That(entries[2].Outline.Length, Is.EqualTo(24), "a sphere is a ring");
        }
    }
}
