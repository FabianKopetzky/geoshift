using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-38: terrace, erode, naturalize, roughen, path / ramp and primitive stamps.</summary>
    public class TerraformToolsTests
    {
        private NativeScope _scope;
        private FieldOpRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("TerraformToolsTests");
            _runner = new FieldOpRunner(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.Dispose();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        private TerrainField Terrain(Func<float2, float> height, int3 min, int3 max, float lipschitz = 0.8f)
        {
            return TestFields.FromSdf(_scope, p => (p.y - height(p.xz)) * lipschitz, min, max, -1);
        }

        private static BrushShape Flat(float3 center, float radius)
        {
            BrushShape shape = TestFields.Brush(center, radius);
            shape.SetConstantFalloff(1f);
            return shape;
        }

        private static float Rough(float2 xz) =>
            10f + 0.08f * xz.x + 2.2f * Noise.Perlin(new float3(xz.x, 0f, xz.y) / 5f, 7u) + 1.2f * Noise.Ridged(new float3(xz.x, 3f, xz.y) / 3f, 9u, 2);

        private static float Roughness(TerrainField field, int x0, int x1, int z0, int z1)
        {
            float sum = 0f;
            int n = 0;
            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    float h = TestFields.Height(field, x, z);
                    float lap = TestFields.Height(field, x + 1, z) + TestFields.Height(field, x - 1, z) + TestFields.Height(field, x, z + 1)
                        + TestFields.Height(field, x, z - 1) - 4f * h;
                    sum += math.abs(lap);
                    n++;
                }
            }

            return sum / n;
        }

        private static float MaxHeightChange(TerrainField a, TerrainField b, int x0, int x1, int z0, int z1, out float minChange, out float meanChange)
        {
            float max = 0f;
            minChange = float.MaxValue;
            float sum = 0f;
            int n = 0;
            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    float d = TestFields.Height(b, x, z) - TestFields.Height(a, x, z);
                    max = math.max(max, math.abs(d));
                    minChange = math.min(minChange, d);
                    sum += d;
                    n++;
                }
            }

            meanChange = sum / n;
            return max;
        }

        [Test]
        public void TerraceTurnsASlopeIntoShelvesAtTheInterval()
        {
            using (TerrainField field = Terrain(xz => 6f + 0.35f * xz.x, new int3(-20, -8, -20), new int3(80, 40, 60)))
            {
                BrushShape shape = Flat(new float3(20f, 13f, 20f), 30f);
                FieldOpResult r = _runner.Apply(field, TerraceOp.Create(shape, 4f, 0f, 0.25f, 1f, 1f));
                Assert.That(r.NonFiniteCount, Is.Zero);
                int onShelf = 0;
                int columns = 0;
                float maxJump = 0f;
                float previous = TestFields.Height(field, 2, 20);
                for (int x = 3; x <= 38; x++)
                {
                    float h = TestFields.Height(field, x, 20);
                    float nearest = math.round(h / 4f) * 4f;
                    columns++;
                    if (math.abs(h - nearest) < 0.5f)
                    {
                        onShelf++;
                    }

                    maxJump = math.max(maxJump, h - previous);
                    previous = h;
                }

                Debug.Log($"[Geoshift] Terrace: {onShelf} / {columns} columns on a shelf, steepest riser {maxJump:F2} m per metre (slope was 0.35)");
                Assert.That(onShelf / (float)columns, Is.GreaterThan(0.6f), "Most columns lie on a shelf");
                Assert.That(maxJump, Is.GreaterThan(0.9f), "The risers are steeper than the original slope");
            }
        }

        [Test]
        public void ErodeMakesARoughSculptClearlySmootherWithoutMovingItAway()
        {
            using (TerrainField field = Terrain(Rough, new int3(-20, -8, -20), new int3(100, 40, 80), 0.6f))
            using (TerrainField before = Terrain(Rough, new int3(-20, -8, -20), new int3(100, 40, 80), 0.6f))
            {
                BrushShape shape = Flat(new float3(40f, 14f, 30f), 28f);
                float rough0 = Roughness(field, 30, 50, 20, 40);
                for (int i = 0; i < 30; i++)
                {
                    FieldOpResult r = _runner.Apply(field, ErodeOp.Create(shape, ErodeMode.Both, 25f, 1f, 1f));
                    Assert.That(r.NonFiniteCount, Is.Zero);
                }

                float rough1 = Roughness(field, 30, 50, 20, 40);
                MaxHeightChange(before, field, 30, 50, 20, 40, out _, out float mean);
                Debug.Log($"[Geoshift] Erode: roughness {rough0:F3} -> {rough1:F3} after 30 iterations, mean height change {mean:F2} m");
                Assert.That(rough1, Is.LessThan(0.6f * rough0), "Clearly smoother");
                Assert.That(math.abs(mean), Is.LessThan(0.6f), "The volume stays about the same");
            }
        }

        [Test]
        public void ThermalErosionRelaxesASteepSlopeTowardsTheTalusAngle()
        {
            // 60° slope (tan 1.73) between x = 20 and 30, talus 30°.
            using (TerrainField field = Terrain(xz => 8f + 1.73f * math.clamp(xz.x - 20f, 0f, 10f), new int3(-10, -8, -10), new int3(60, 48, 50), 0.5f))
            {
                BrushShape shape = Flat(new float3(25f, 15f, 20f), 22f);
                float h0 = TestFields.Height(field, 25, 20);
                float slope0 = (TestFields.Height(field, 26, 20) - TestFields.Height(field, 24, 20)) * 0.5f;
                for (int i = 0; i < 40; i++)
                {
                    _runner.Apply(field, ErodeOp.Create(shape, ErodeMode.Thermal, 30f, 1f, 1f));
                }

                float slope1 = (TestFields.Height(field, 27, 20) - TestFields.Height(field, 23, 20)) * 0.25f;
                Debug.Log($"[Geoshift] Thermal erosion: slope {slope0:F2} -> {slope1:F2} (talus tan 30° = 0.58)");
                Assert.That(slope0, Is.GreaterThan(1.4f));
                Assert.That(slope1, Is.LessThan(0.85f * slope0), "The steep slope slumped");
                Assert.That(TestFields.Height(field, 25, 20), Is.EqualTo(h0).Within(2.5f));
            }
        }

        [Test]
        public void NaturalizeAddsDetailWithinHalfAVoxel()
        {
            Func<float2, float> smooth = xz => 10f + 0.05f * xz.x;
            using (TerrainField field = Terrain(smooth, new int3(-10, -8, -10), new int3(70, 32, 60)))
            using (TerrainField before = Terrain(smooth, new int3(-10, -8, -10), new int3(70, 32, 60)))
            {
                BrushShape shape = Flat(new float3(30f, 11f, 20f), 24f);
                RoughenOp op = RoughenOp.Naturalize(shape, 3f, 4f, 1f, 5u, 1f);
                Assert.That(op.Amplitude, Is.EqualTo(0.5f), "Amplitude is limited to half a voxel");
                _runner.Apply(field, op);
                float change = MaxHeightChange(before, field, 15, 45, 10, 30, out _, out _);
                float rough0 = Roughness(before, 15, 45, 10, 30);
                float rough1 = Roughness(field, 15, 45, 10, 30);
                Debug.Log($"[Geoshift] Naturalize: largest height change {change:F2} m, roughness {rough0:F3} -> {rough1:F3}");
                Assert.That(change, Is.LessThanOrEqualTo(0.5f + 0.2f));
                Assert.That(change, Is.GreaterThan(0.1f), "It changes something");
                Assert.That(rough1, Is.GreaterThan(rough0 + 0.02f), "More detail than the smooth ground");
            }
        }

        [Test]
        public void RoughenRaisesLowersOrBothWithinTheAmplitude()
        {
            Func<float2, float> flat = xz => 10f;
            foreach (RoughenKind kind in new[] { RoughenKind.Perlin, RoughenKind.Ridged, RoughenKind.Voronoi })
            {
                float[] min = new float[3];
                float[] mean = new float[3];
                float[] max = new float[3];
                ulong[] hashes = new ulong[3];
                RoughenDirection[] directions = { RoughenDirection.Both, RoughenDirection.Raise, RoughenDirection.Lower };
                for (int i = 0; i < 3; i++)
                {
                    using (TerrainField field = Terrain(flat, new int3(-10, -8, -10), new int3(50, 32, 50)))
                    using (TerrainField before = Terrain(flat, new int3(-10, -8, -10), new int3(50, 32, 50)))
                    {
                        BrushShape shape = Flat(new float3(20f, 10f, 20f), 24f);
                        _runner.Apply(field, RoughenOp.Create(shape, kind, directions[i], 4f, 1f, 1f, 3u, 1f));
                        max[i] = MaxHeightChange(before, field, 5, 35, 5, 35, out min[i], out mean[i]);
                        hashes[i] = field.ComputeContentHash();
                        Assert.That(max[i], Is.LessThanOrEqualTo(1f + 0.3f), $"{kind} {directions[i]} stays within the amplitude");
                    }
                }

                Debug.Log($"[Geoshift] Roughen {kind}: both {min[0]:F2}..{max[0]:F2}, raise mean {mean[1]:F2}, lower mean {mean[2]:F2}");
                Assert.That(min[0], Is.LessThan(-0.2f), $"{kind} lowers somewhere");
                Assert.That(max[0], Is.GreaterThan(0.2f), $"{kind} changes the ground");
                Assert.That(mean[1], Is.GreaterThan(0.1f), $"{kind} raise raises");
                Assert.That(min[1], Is.GreaterThan(-0.25f), $"{kind} raise does not dig");
                Assert.That(mean[2], Is.LessThan(-0.1f), $"{kind} lower lowers");
                Assert.That(hashes[1], Is.Not.EqualTo(hashes[2]));
            }
        }

        [Test]
        public void RoughenIsDeterministicPerSeed()
        {
            Func<float2, float> flat = xz => 10f;
            ulong Run(uint seed)
            {
                using (TerrainField field = Terrain(flat, new int3(-10, -8, -10), new int3(50, 32, 50)))
                {
                    _runner.Apply(field, RoughenOp.Create(Flat(new float3(20f, 10f, 20f), 20f), RoughenKind.Ridged, RoughenDirection.Both, 4f, 1f, 1f, seed, 1f));
                    return field.ComputeContentHash();
                }
            }

            Assert.That(Run(1u), Is.EqualTo(Run(1u)));
            Assert.That(Run(1u), Is.Not.EqualTo(Run(2u)));
        }

        private const float RoadX0 = 20f;
        private const float RoadX1 = 100f;
        private const float RoadZ = 40f;

        private static float RoadTerrain(float2 xz) =>
            6f + 0.1f * xz.x + 5f * math.exp(-math.square((xz.x - 60f) / 12f)) - 4f * math.exp(-math.square((xz.x - 85f) / 10f));

        private static float RoadHeight(float x) => 8f + 8f * (x - RoadX0) / (RoadX1 - RoadX0);

        private static RampOp Road(float halfWidth = 5f, float slope = 35f, float reach = 24f)
        {
            var nodes = new[] { new float3(RoadX0, RoadHeight(RoadX0), RoadZ), new float3(RoadX1, RoadHeight(RoadX1), RoadZ) };
            return RampOp.Create(nodes, new[] { halfWidth, halfWidth }, slope, reach, 1f);
        }

        [Test]
        public void RampConnectsTwoHeightsWithSmoothEmbankments()
        {
            using (TerrainField field = Terrain(RoadTerrain, new int3(-10, -8, -10), new int3(140, 48, 90)))
            {
                RampOp op = Road();
                FieldOpResult r = _runner.Apply(field, op);
                Assert.That(r.NonFiniteCount, Is.Zero);

                // The bed follows the grade from 8 m to 16 m, through the bump (cut) and the hollow (fill).
                for (int x = 24; x <= 96; x += 4)
                {
                    Assert.That(TestFields.Height(field, x, (int)RoadZ), Is.EqualTo(RoadHeight(x)).Within(0.6f), $"Centre line at x = {x}");
                }

                // The bed is flat across its width.
                foreach (int x in new[] { 60, 85 })
                {
                    for (int dz = -4; dz <= 4; dz++)
                    {
                        Assert.That(TestFields.Height(field, x, (int)RoadZ + dz), Is.EqualTo(RoadHeight(x)).Within(0.6f), $"Bed at x = {x}, dz = {dz}");
                    }
                }

                // Cut bank beside the bump: rises at 35° from the bed's edge, joins the terrain and is smooth.
                float cutExpected = RoadHeight(60) + 3f * math.tan(math.radians(35f));
                Assert.That(TestFields.Height(field, 60, (int)RoadZ + 8), Is.EqualTo(cutExpected).Within(0.9f), "Cut bank 3 m from the edge");
                Assert.That(TestFields.Height(field, 60, (int)RoadZ + 8), Is.GreaterThan(RoadHeight(60) + 1f));
                float fillExpected = RoadHeight(85) - 3f * math.tan(math.radians(35f));
                Assert.That(TestFields.Height(field, 85, (int)RoadZ + 8), Is.EqualTo(fillExpected).Within(0.9f), "Fill bank 3 m from the edge");
                foreach (int x in new[] { 60, 85 })
                {
                    float previous = TestFields.Height(field, x, (int)RoadZ);
                    for (int dz = 1; dz <= 45; dz++)
                    {
                        float h = TestFields.Height(field, x, (int)RoadZ + dz);
                        Assert.That(math.abs(h - previous), Is.LessThan(1.05f), $"No cliff at x = {x}, dz = {dz}");
                        previous = h;
                    }

                    Assert.That(TestFields.Height(field, x, (int)RoadZ + 45), Is.EqualTo(RoadTerrain(new float2(x, RoadZ + 45f))).Within(0.3f), "Far terrain untouched");
                }
            }
        }

        [Test]
        public void RampWithFewerThanTwoNodesIsRejected()
        {
            Assert.Throws<ArgumentException>(() => RampOp.Create(new[] { new float3(0f, 0f, 0f) }, new[] { 2f }, 35f, 10f, 1f));
        }

        [Test]
        public void StampPrimitivesAreExactDistanceFunctions()
        {
            StampOp Make(StampShape shape, float3 size, quaternion rotation) => StampOp.Create(shape, StampMode.Add, new float3(10f, 20f, 30f), rotation, size, 0f, 1f);
            float3 c = new float3(10f, 20f, 30f);

            StampOp sphere = Make(StampShape.Sphere, new float3(5f), quaternion.identity);
            Assert.That(sphere.Distance(c), Is.EqualTo(-5f).Within(1e-4f));
            Assert.That(sphere.Distance(c + new float3(8f, 0f, 0f)), Is.EqualTo(3f).Within(1e-4f));

            StampOp box = Make(StampShape.Box, new float3(2f, 3f, 4f), quaternion.identity);
            Assert.That(box.Distance(c + new float3(5f, 0f, 0f)), Is.EqualTo(3f).Within(1e-4f));
            Assert.That(box.Distance(c + new float3(2f, 3f + 3f, 4f + 4f)), Is.EqualTo(5f).Within(1e-4f), "Corner distance");
            StampOp turned = Make(StampShape.Box, new float3(2f, 3f, 4f), quaternion.RotateY(math.radians(90f)));
            Assert.That(turned.Distance(c + new float3(4f, 0f, 0f)), Is.EqualTo(0f).Within(1e-4f), "The long axis now points along x");

            StampOp capsule = Make(StampShape.Capsule, new float3(2f, 5f, 2f), quaternion.identity);
            Assert.That(capsule.Distance(c + new float3(0f, 5f, 0f)), Is.EqualTo(0f).Within(1e-4f), "Top of the cap");
            Assert.That(capsule.Distance(c + new float3(6f, 1f, 0f)), Is.EqualTo(4f).Within(1e-4f));

            StampOp cone = Make(StampShape.Cone, new float3(4f, 6f, 4f), quaternion.identity);
            Assert.That(cone.Distance(c + new float3(0f, 6f, 0f)), Is.EqualTo(0f).Within(1e-4f), "Apex");
            Assert.That(cone.Distance(c + new float3(4f, -6f, 0f)), Is.EqualTo(0f).Within(1e-4f), "Base rim");
            Assert.That(cone.Distance(c), Is.LessThan(0f));
            Assert.That(cone.Distance(c + new float3(0f, 8f, 0f)), Is.EqualTo(2f).Within(1e-4f));
        }

        [Test]
        public void StampsAddAndSubtractTheirVolume()
        {
            var shapes = new[]
            {
                (StampShape.Sphere, new float3(5f), 523.6f),
                (StampShape.Box, new float3(4.3f), 636f),
                (StampShape.Capsule, new float3(2f, 5f, 2f), 108.9f),
                (StampShape.Cone, new float3(4f, 6f, 4f), 201.1f),
            };
            foreach ((StampShape shape, float3 size, float volume) in shapes)
            {
                using (TerrainField field = TestFields.FromSdf(_scope, p => 2f, new int3(-4, -4, -4), new int3(44, 44, 44)))
                {
                    var center = new float3(20f, 20f, 20f);
                    _runner.Apply(field, StampOp.Create(shape, StampMode.Add, center, quaternion.RotateX(0.3f), size, 0f, 1f));
                    int solid = CountSolid(field);
                    Debug.Log($"[Geoshift] Stamp {shape}: {solid} solid voxels, volume {volume:F0}");
                    Assert.That(solid, Is.EqualTo(volume).Within(0.15f * volume), $"{shape} add");
                    Assert.That(field.GetVoxel(new int3(20, 20, 20)).IsSolid, Is.True);

                    _runner.Apply(field, StampOp.Create(shape, StampMode.Subtract, center, quaternion.RotateX(0.3f), size * 0.5f, 0f, 1f));
                    int after = CountSolid(field);
                    Assert.That(after, Is.LessThan(solid), $"{shape} subtract removes");
                    Assert.That(field.GetVoxel(new int3(20, 20, 20)).IsSolid, Is.False, $"{shape} subtract hollows the centre");
                }
            }
        }

        private static int CountSolid(TerrainField field)
        {
            int n = 0;
            for (int z = -4; z < 44; z++)
            {
                for (int y = -4; y < 44; y++)
                {
                    for (int x = -4; x < 44; x++)
                    {
                        if (field.GetVoxel(new int3(x, y, z)).IsSolid)
                        {
                            n++;
                        }
                    }
                }
            }

            return n;
        }

        [Test]
        public void SmoothUnionBlendsAStampIntoTheGround()
        {
            Func<float2, float> ground = xz => 10f;
            using (TerrainField hard = Terrain(ground, new int3(-10, -8, -10), new int3(50, 40, 50)))
            using (TerrainField soft = Terrain(ground, new int3(-10, -8, -10), new int3(50, 40, 50)))
            {
                var at = new float3(20f, 14f, 20f);
                _runner.Apply(hard, StampOp.Create(StampShape.Sphere, StampMode.Add, at, quaternion.identity, new float3(5f), 0f, 1f));
                _runner.Apply(soft, StampOp.Create(StampShape.Sphere, StampMode.SmoothUnion, at, quaternion.identity, new float3(5f), 4f, 1f));
                int more = 0;
                for (int z = 10; z <= 30; z++)
                {
                    for (int x = 10; x <= 30; x++)
                    {
                        float hh = TestFields.Height(hard, x, z);
                        float hs = TestFields.Height(soft, x, z);
                        Assert.That(hs, Is.GreaterThanOrEqualTo(hh - 0.1f), "A smooth union never removes terrain");
                        if (hs > hh + 0.2f)
                        {
                            more++;
                        }
                    }
                }

                Assert.That(more, Is.GreaterThan(10), "The blend fills the crease where stamp and ground meet");
            }
        }

        [Test]
        public void EveryToolIsOneUndoStep()
        {
            BrushShape shape = Flat(new float3(25f, 14f, 25f), 15f);
            var c = new float3(25f, 14f, 25f);
            UndoCheck("Terrace", shape, TerraceOp.Create(shape, 4f, 0f, 0.3f, 1f, 1f));
            UndoCheck("Erode", shape, ErodeOp.Create(shape, ErodeMode.Both, 30f, 1f, 1f));
            UndoCheck("Naturalize", shape, RoughenOp.Naturalize(shape, 3f, 0.5f, 1f, 1u, 1f));
            UndoCheck("Roughen", shape, RoughenOp.Create(shape, RoughenKind.Voronoi, RoughenDirection.Both, 4f, 1f, 1f, 1u, 1f));
            UndoCheck("Stamp", shape, StampOp.Create(StampShape.Cone, StampMode.Add, c, quaternion.identity, new float3(5f), 0f, 1f));
            UndoCheck("Path", shape, RampOp.Create(new[] { new float3(5f, 14f, 25f), new float3(45f, 18f, 25f) }, new[] { 3f, 3f }, 35f, 10f, 1f));
        }

        private void UndoCheck<TOp>(string name, in BrushShape shape, TOp op) where TOp : unmanaged, IFieldOp
        {
            using (TerrainField field = Terrain(xz => 12f + 0.08f * xz.x + Rough(xz) * 0.2f, new int3(-10, -8, -10), new int3(70, 40, 60)))
            using (var stack = new FieldUndoStack(field))
            {
                ulong before = field.ComputeContentHash();
                stack.BeginRecording();
                _runner.Apply(field, op, default, FieldOpSettings.Default, stack);
                Assert.That(stack.EndRecording(name), Is.True, name);
                Assert.That(field.ComputeContentHash(), Is.Not.EqualTo(before), name);
                Undo.PerformUndo();
                stack.Synchronize();
                Assert.That(field.ComputeContentHash(), Is.EqualTo(before), $"{name} undone");
                Undo.PerformRedo();
                stack.Synchronize();
                Assert.That(field.ComputeContentHash(), Is.Not.EqualTo(before), $"{name} redone");
            }
        }

        [TestCase("terrace")]
        [TestCase("erode")]
        [TestCase("roughen")]
        [TestCase("stamp")]
        [TestCase("path")]
        [TestCase("sculpt")]
        public void ToolsKeepTheMeshWatertight(string tool)
        {
            // A floating island (closed surface), like the other watertight tests.
            using (TerrainField field = TestFields.FromSdf(_scope, p => math.length((p - new float3(25f, 14f, 25f)) * new float3(1f, 1.4f, 1f)) - 28f * 0.95f,
                new int3(-12, -12, -12), new int3(64, 48, 64)))
            {
                BrushShape shape = Flat(new float3(25f, 33f, 25f), 12f);
                FieldOpResult r;
                switch (tool)
                {
                    case "terrace":
                        r = _runner.Apply(field, TerraceOp.Create(shape, 3f, 0f, 0.2f, 1f, 1f));
                        break;
                    case "erode":
                        r = _runner.Apply(field, ErodeOp.Create(shape, ErodeMode.Both, 30f, 1f, 1f));
                        break;
                    case "roughen":
                        r = _runner.Apply(field, RoughenOp.Create(shape, RoughenKind.Ridged, RoughenDirection.Both, 3f, 1f, 1f, 4u, 1f));
                        break;
                    case "stamp":
                        r = _runner.Apply(field, StampOp.Create(StampShape.Box, StampMode.SmoothUnion, new float3(25f, 36f, 25f), quaternion.RotateY(0.6f), new float3(4f), 3f, 1f));
                        break;
                    case "path":
                        r = _runner.Apply(field, RampOp.Create(new[] { new float3(12f, 33f, 20f), new float3(38f, 33f, 30f) }, new[] { 3f, 3f }, 35f, 10f, 1f));
                        break;
                    default:
                        r = _runner.Apply(field, BrushOp.Create(shape, BrushOpMode.Raise, 1f, 1f, 0.5f, PushDirection.AveragedNormal, true));
                        break;
                }

                Debug.Log($"[Geoshift] {tool}: {r.TopologyFlips} topology flips corrected");
                Assert.That(r.NonFiniteCount, Is.Zero);
                TestFields.AssertWatertight(field);
            }
        }
    }
}
