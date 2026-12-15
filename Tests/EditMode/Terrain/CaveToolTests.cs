using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-11: tunnels, chambers, preview, path editor and air placement.</summary>
    public class CaveToolTests
    {
        private const float Radius = 3f;
        private const float Floor = 0.4f;

        private NativeScope _scope;
        private FieldOpRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("CaveToolTests");
            _runner = new FieldOpRunner(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.Dispose();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        /// <summary>A cone-shaped test mountain, 30 m high at (40, 40), on ground at 2.4 m.</summary>
        private TerrainField Mountain()
        {
            return TestFields.FromSdf(_scope, p =>
            {
                float h = math.max(2.4f, 30f - 0.45f * math.length(p.xz - new float2(40f, 40f)));
                return (p.y - h) * 0.85f;
            }, new int3(0, -8, 0), new int3(80, 40, 80), -1);
        }

        private static readonly float3[] s_Tunnel = { new float3(10f, 9f, 40f), new float3(30f, 10f, 42f), new float3(50f, 11f, 38f), new float3(70f, 10f, 40f) };

        private static CapsuleSweepOp Tunnel(CaveOpMode mode, uint seed = 7u, float3[] nodes = null)
        {
            nodes ??= s_Tunnel;
            var shape = new CaveShapeSettings { RadiusNoise = 0.15f, Wobble = 0.6f, NoiseScale = 10f, Floor = Floor, Seed = seed, Blend = 0.5f };
            var radii = new float[nodes.Length];
            for (int i = 0; i < radii.Length; i++)
            {
                radii[i] = Radius;
            }

            return CapsuleSweepOp.Create(nodes, radii, shape, mode, 1f);
        }

        private static bool Solid(TerrainField field, int x, int y, int z) => field.GetVoxel(new int3(x, y, z)).IsSolid;

        /// <summary>Height of the cave floor below a point on the centre line (first solid voxel going down, sub-voxel).</summary>
        private static float FloorBelow(TerrainField field, int x, int z, int fromY)
        {
            for (int y = fromY; y > fromY - 12; y--)
            {
                float a = field.GetVoxel(new int3(x, y, z)).DistanceVoxels;
                float b = field.GetVoxel(new int3(x, y - 1, z)).DistanceVoxels;
                if (a >= 0f && b < 0f)
                {
                    return y - a / (a - b);
                }
            }

            Assert.Fail($"No floor below ({x}, {fromY}, {z})");
            return 0f;
        }

        [Test]
        public void SixtyMetreTunnelUnderTheMountainIsOpenWithRockAboveAndAWalkableFloor()
        {
            using (TerrainField field = Mountain())
            {
                float length = 0f;
                for (int i = 1; i < s_Tunnel.Length; i++)
                {
                    length += math.distance(s_Tunnel[i - 1], s_Tunnel[i]);
                }

                Assert.That(length, Is.GreaterThanOrEqualTo(60f));
                FieldOpResult r = _runner.Apply(field, Tunnel(CaveOpMode.Subtract));
                Assert.That(r.NonFiniteCount, Is.Zero);

                float previous = float.NaN;
                for (int x = 22; x <= 58; x++)
                {
                    // Centre line by linear interpolation between the nodes.
                    float3 c = CentreAt(x);
                    var v = (int3)math.round(c);
                    Assert.That(Solid(field, v.x, v.y, v.z), Is.False, $"Open at x = {x}");
                    Assert.That(Solid(field, v.x, v.y + (int)Radius + 3, v.z), Is.True, $"Rock above at x = {x}");

                    float floor = FloorBelow(field, v.x, v.z, v.y);
                    Assert.That(floor, Is.EqualTo(c.y - Radius * (1f - Floor)).Within(1f), $"Floor height at x = {x}");
                    float left = FloorBelow(field, v.x, v.z - 1, v.y);
                    float right = FloorBelow(field, v.x, v.z + 1, v.y);
                    Assert.That(math.abs(left - floor) + math.abs(right - floor), Is.LessThan(0.5f), $"Floor is flat across at x = {x}");
                    if (!float.IsNaN(previous))
                    {
                        Assert.That(math.degrees(math.atan(math.abs(floor - previous))), Is.LessThan(35f), $"Floor slope at x = {x}");
                    }

                    previous = floor;
                }
            }
        }

        private static float3 CentreAt(float x)
        {
            for (int i = 1; i < s_Tunnel.Length; i++)
            {
                if (x <= s_Tunnel[i].x)
                {
                    float t = (x - s_Tunnel[i - 1].x) / (s_Tunnel[i].x - s_Tunnel[i - 1].x);
                    return math.lerp(s_Tunnel[i - 1], s_Tunnel[i], t);
                }
            }

            return s_Tunnel[s_Tunnel.Length - 1];
        }

        [Test]
        public void PreviewShowsTheCarvedRockQuicklyWithoutTouchingTheField()
        {
            using (TerrainField field = Mountain())
            using (var preview = new FieldPreviewLayer())
            {
                ulong before = field.ComputeContentHash();
                preview.Update(field, Tunnel(CaveOpMode.Intersect)); // warm-up (Burst compilation)
                double worst = 0.0;
                var nodes = (float3[])s_Tunnel.Clone();
                for (int i = 0; i < 5; i++)
                {
                    nodes[1] += new float3(0f, 0.5f, 0.3f); // a handle drag
                    preview.Update(field, Tunnel(CaveOpMode.Intersect, 7u, nodes));
                    worst = math.max(worst, preview.LastUpdateMs);
                }

                Debug.Log($"[Geoshift] Tunnel preview: worst {worst:F1} ms, {preview.BricksCopied} bricks, {preview.TriangleCount} triangles");
                Assert.That(preview.HasPreview, Is.True);
                Assert.That(preview.TriangleCount, Is.GreaterThan(100));
                Assert.That(worst, Is.LessThan(100.0), "Preview update per handle drag");
                Assert.That(field.ComputeContentHash(), Is.EqualTo(before), "The preview never changes the field");
                Bounds b = preview.Bounds;
                Assert.That(b.min.x, Is.GreaterThan(4f).And.LessThan(14f), "Preview covers the tunnel, not the copied mountain");
                Assert.That(b.max.y, Is.LessThan(17f));
            }
        }

        [Test]
        public void CommittedTunnelIsOneUndoStep()
        {
            using (TerrainField field = Mountain())
            using (var stack = new FieldUndoStack(field))
            {
                ulong before = field.ComputeContentHash();
                stack.BeginRecording();
                _runner.Apply(field, Tunnel(CaveOpMode.Subtract), default, FieldOpSettings.Default, stack);
                Assert.That(stack.EndRecording("Carve Tunnel"), Is.True);
                Assert.That(field.ComputeContentHash(), Is.Not.EqualTo(before));
                Undo.PerformUndo();
                stack.Synchronize();
                Assert.That(field.ComputeContentHash(), Is.EqualTo(before));
            }
        }

        [Test]
        public void ChamberIsANoisyEllipsoidWithAFlatFloor()
        {
            using (TerrainField field = Mountain())
            {
                var shape = new CaveShapeSettings { RadiusNoise = 0.2f, Wobble = 0.5f, NoiseScale = 8f, Floor = 0.5f, Seed = 3u, Blend = 0.5f };
                var centre = new float3(40f, 14f, 40f);
                _runner.Apply(field, EllipsoidOp.Create(centre, new float3(9f, 5f, 7f), quaternion.identity, shape, CaveOpMode.Subtract, 1f));
                Assert.That(Solid(field, 40, 14, 40), Is.False, "Centre");
                Assert.That(Solid(field, 46, 14, 40), Is.False, "Along the long axis");
                Assert.That(Solid(field, 40, 14, 50), Is.True, "Beyond the short axis");
                Assert.That(Solid(field, 40, 22, 40), Is.True, "Rock above");
                float a = FloorBelow(field, 37, 40, 14);
                float b = FloorBelow(field, 43, 40, 14);
                Assert.That(a, Is.EqualTo(14f - 2.5f).Within(0.8f));
                Assert.That(math.abs(a - b), Is.LessThan(0.5f), "Flat floor");
            }
        }

        [Test]
        public void CaveNoiseIsDeterministicPerSeed()
        {
            using (TerrainField a = Mountain())
            using (TerrainField b = Mountain())
            using (TerrainField c = Mountain())
            {
                _runner.Apply(a, Tunnel(CaveOpMode.Subtract, 11u));
                _runner.Apply(b, Tunnel(CaveOpMode.Subtract, 11u));
                _runner.Apply(c, Tunnel(CaveOpMode.Subtract, 12u));
                Assert.That(a.ComputeContentHash(), Is.EqualTo(b.ComputeContentHash()));
                Assert.That(a.ComputeContentHash(), Is.Not.EqualTo(c.ComputeContentHash()));
            }
        }

        [Test]
        public void TunnelOpRejectsBadNodeLists()
        {
            var shape = CaveShapeSettings.Default;
            Assert.Throws<ArgumentException>(() => CapsuleSweepOp.Create(new float3[0], new float[0], shape, CaveOpMode.Subtract, 1f));
            Assert.Throws<ArgumentException>(() => CapsuleSweepOp.Create(new float3[33], new float[33], shape, CaveOpMode.Subtract, 1f));
            Assert.Throws<ArgumentException>(() => CapsuleSweepOp.Create(new float3[2], new float[3], shape, CaveOpMode.Subtract, 1f));
        }

        [Test]
        public void PathEditorAddsInsertsRemovesAndMeasures()
        {
            var path = new PathEditor(4);
            Assert.That(path.Add(new float3(0f, 0f, 0f), 2f), Is.True);
            Assert.That(path.Add(new float3(10f, 0f, 0f), 4f), Is.True);
            Assert.That(path.Add(new float3(10f, 10f, 0f), 2f), Is.True);
            Assert.That(path.InsertAtSegment(0), Is.True);
            Assert.That(path.Count, Is.EqualTo(4));
            Assert.That(path.Nodes[1].Position, Is.EqualTo(new float3(5f, 0f, 0f)));
            Assert.That(path.Nodes[1].Radius, Is.EqualTo(3f));
            Assert.That(path.Selected, Is.EqualTo(1));
            Assert.That(path.Add(new float3(0f, 0f, 9f), 1f), Is.False, "Full");
            Assert.That(path.Length, Is.EqualTo(20f).Within(1e-4f));
            Assert.That(path.MaxSlopeDegrees, Is.EqualTo(90f).Within(1e-3f));
            Assert.That(PathEditor.SlopeDegrees(new float3(0f), new float3(1f, 1f, 0f)), Is.EqualTo(45f).Within(1e-3f));

            int version = path.Version;
            path.RemoveAt(3);
            Assert.That(path.Count, Is.EqualTo(3));
            Assert.That(path.Selected, Is.EqualTo(2));
            Assert.That(path.Version, Is.GreaterThan(version));
            Assert.That(path.MaxSlopeDegrees, Is.Zero);
            path.Clear();
            Assert.That(path.Count, Is.Zero);
            Assert.That(path.Selected, Is.EqualTo(-1));
        }

        [Test]
        public void AirPlacementPutsTheBrushAlongTheViewRay()
        {
            FieldHit hit = WorldTool.AirHit(new Ray(new Vector3(1f, 2f, 3f), new Vector3(0f, 0f, 2f)), 15f);
            Assert.That(hit.Position, Is.EqualTo(new float3(1f, 2f, 18f)));
            Assert.That(hit.Normal, Is.EqualTo(new float3(0f, 0f, -1f)));
            Assert.That(hit.Distance, Is.EqualTo(15f));
        }

        [Test]
        public void FuzzedCaveOpsStayFiniteAndWatertight()
        {
            using (TerrainField field = TestFields.FromSdf(_scope, p =>
                   {
                       float3 q = math.abs(p - new float3(28f, 24f, 28f)) - new float3(16f, 12f, 16f);
                       return math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f);
                   }, new int3(0), new int3(56, 48, 56)))
            {
                var rng = new Rng(1111u, 11);
                int nonFinite = 0;
                for (int i = 0; i < 120; i++)
                {
                    var shape = new CaveShapeSettings
                    {
                        RadiusNoise = rng.NextFloat(0f, 1f), Wobble = rng.NextFloat(0f, 3f), NoiseScale = rng.NextFloat(2f, 20f),
                        Floor = rng.NextFloat(0f, 1f), Seed = (uint)i, Blend = rng.NextFloat(0f, 1f),
                    };
                    var mode = (CaveOpMode)rng.NextInt(0, 2);
                    var c = new float3(rng.NextFloat(14f, 42f), rng.NextFloat(14f, 34f), rng.NextFloat(14f, 42f));
                    FieldOpResult r;
                    if (rng.NextBool())
                    {
                        int count = rng.NextInt(1, 5);
                        var nodes = new float3[count];
                        var radii = new float[count];
                        for (int n = 0; n < count; n++)
                        {
                            nodes[n] = c + new float3(rng.NextFloat(-6f, 6f), rng.NextFloat(-4f, 4f), rng.NextFloat(-6f, 6f));
                            radii[n] = rng.NextFloat(0.5f, 4f);
                        }

                        r = _runner.Apply(field, CapsuleSweepOp.Create(nodes, radii, shape, mode, 1f));
                    }
                    else
                    {
                        var radii = new float3(rng.NextFloat(1f, 6f), rng.NextFloat(1f, 5f), rng.NextFloat(1f, 6f));
                        r = _runner.Apply(field, EllipsoidOp.Create(c, radii, quaternion.Euler(rng.NextFloat3() * 3f), shape, mode, 1f));
                    }

                    nonFinite += r.NonFiniteCount;
                }

                Assert.That(nonFinite, Is.Zero);
                TestFields.AssertWatertight(field);
            }
        }
    }
}
