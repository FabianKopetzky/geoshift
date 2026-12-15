using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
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
    /// <summary>T-12: the cliff op (face, ledges, talus, plateau, ends), its preview, undo and robustness.</summary>
    public class CliffToolTests
    {
        private const float CliffHeight = 20f;

        private NativeScope _scope;
        private FieldOpRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("CliffToolTests");
            _runner = new FieldOpRunner(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.Dispose();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        /// <summary>Gentle terrain (about 3°) at 6 m and more.</summary>
        private static float Ground(float2 xz) => 6f + 0.04f * xz.x + 0.03f * xz.y;

        private TerrainField Gentle()
        {
            return TestFields.FromSdf(_scope, p => (p.y - Ground(p.xz)) * 0.95f, new int3(-40, -8, -40), new int3(160, 56, 120), -1);
        }

        /// <summary>The gate's curve: four nodes on the terrain, about 104 m long.</summary>
        private static float3[] Nodes()
        {
            var xz = new[] { new float2(20f, 30f), new float2(55f, 38f), new float2(90f, 32f), new float2(122f, 36f) };
            var nodes = new float3[xz.Length];
            for (int i = 0; i < xz.Length; i++)
            {
                nodes[i] = new float3(xz[i].x, Ground(xz[i]), xz[i].y);
            }

            return nodes;
        }

        private static CliffOp Cliff(CliffOpMode mode, CliffShapeSettings shape, float3[] nodes = null)
        {
            nodes ??= Nodes();
            var heights = new float[nodes.Length];
            for (int i = 0; i < heights.Length; i++)
            {
                heights[i] = CliffHeight;
            }

            return CliffOp.Create(nodes, heights, shape, mode, 1f);
        }

        private static CliffOp Cliff(CliffOpMode mode) => Cliff(mode, CliffShapeSettings.Default);

        /// <summary>The z of the curve at a column x (where the op's signed distance changes sign).</summary>
        private static int CurveZ(in CliffOp op, int x)
        {
            for (int z = 0; z < 80; z++)
            {
                op.Column(new float2(x, z), out float s, out _, out _);
                if (s >= 0f)
                {
                    return z;
                }
            }

            Assert.Fail($"No curve at x = {x}");
            return 0;
        }

        [Test]
        public void HundredMetreCliffOnGentleTerrainHasAFaceLedgesTalusAndPlateau()
        {
            float3[] nodes = Nodes();
            float length = 0f;
            for (int i = 1; i < nodes.Length; i++)
            {
                length += math.distance(nodes[i - 1], nodes[i]);
            }

            Assert.That(length, Is.GreaterThanOrEqualTo(100f));
            using (TerrainField field = Gentle())
            {
                CliffOp op = Cliff(CliffOpMode.Lift);
                Assert.That(op.FitToTerrain(field), Is.True);
                FieldOpResult r = _runner.Apply(field, op);
                Debug.Log($"[Geoshift] Cliff commit: {r.Milliseconds:F1} ms, {r.BricksVisited} bricks visited, {r.BricksWritten} written, {r.TopologyFlips} topology flips");
                Assert.That(r.NonFiniteCount, Is.Zero);

                int columns = 0;
                int withLedge = 0;
                int steep = 0;
                int withTalus = 0;
                for (int x = 36; x <= 104; x += 2)
                {
                    int z0 = CurveZ(op, x);
                    float width = op.FaceWidth(CliffHeight, Ground(new float2(x, z0)));
                    float talus = CliffShapeSettings.Default.Talus * CliffHeight / math.tan(math.radians(CliffOp.TalusAngle));
                    int front = z0 - (int)math.ceil(talus + 6f);
                    int plateau = z0 + (int)math.ceil(width + 8f);
                    int behind = z0 + (int)math.ceil(op.ReachBehind(CliffHeight) + 4f);

                    Assert.That(TestFields.Height(field, x, front), Is.EqualTo(Ground(new float2(x, front))).Within(0.6f), $"Untouched in front at x = {x}");
                    Assert.That(TestFields.Height(field, x, plateau) - Ground(new float2(x, plateau)), Is.EqualTo(CliffHeight).Within(0.6f), $"Plateau at x = {x}");
                    Assert.That(TestFields.Height(field, x, behind), Is.EqualTo(Ground(new float2(x, behind))).Within(0.6f), $"Blended back at x = {x}");

                    // Profile across the face: steepest step and flat treads (ledges) between the talus and the top.
                    float maxRise = 0f;
                    bool ledge = false;
                    float top = Ground(new float2(x, z0)) + CliffHeight;
                    int start = z0 - 12;
                    int count = plateau - start + 1;
                    var profile = new float[count];
                    for (int i = 0; i < count; i++)
                    {
                        profile[i] = TestFields.Height(field, x, start + i);
                    }

                    // Talus: the terrain rises gently from the apron's toe for at least 2 m before the face turns steep.
                    int toe = -1;
                    int face = -1;
                    for (int i = 1; i < count && face < 0; i++)
                    {
                        if (toe < 0 && profile[i] - Ground(new float2(x, start + i)) > 0.3f)
                        {
                            toe = i;
                        }

                        if (profile[i] - profile[i - 1] > math.tan(math.radians(60f)))
                        {
                            face = i;
                        }
                    }

                    withTalus += toe >= 0 && face - toe >= 2 ? 1 : 0;

                    for (int i = 1; i < count; i++)
                    {
                        maxRise = math.max(maxRise, profile[i] - profile[i - 1]);
                    }

                    // A ledge: a stretch of 2 m above the talus and below the top edge that rises less than 35°.
                    for (int i = 2; i < count; i++)
                    {
                        float above = profile[i - 2] - Ground(new float2(x, start + i - 2));
                        if (profile[i] - profile[i - 2] < 2f * math.tan(math.radians(35f)) && above > 0.4f * CliffHeight && profile[i] < top - 2f)
                        {
                            ledge = true;
                        }
                    }

                    columns++;
                    withLedge += ledge ? 1 : 0;
                    steep += maxRise > math.tan(math.radians(60f)) ? 1 : 0;
                }

                Debug.Log($"[Geoshift] Cliff profile: {steep}/{columns} columns steeper than 60°, {withLedge}/{columns} with a ledge, {withTalus}/{columns} with a talus apron at least 2 m deep");
                Assert.That(withTalus, Is.GreaterThanOrEqualTo(columns * 8 / 10), "Talus apron");
                Assert.That(steep, Is.GreaterThanOrEqualTo(columns * 9 / 10), "Steep face");
                Assert.That(withLedge, Is.GreaterThanOrEqualTo(columns * 7 / 10), "Ledges");

                // Past the ends the height tapers to nothing within one cliff height.
                Assert.That(TestFields.Height(field, -6, 30), Is.EqualTo(Ground(new float2(-6f, 30f))).Within(0.6f), "Untouched past the start");
                Assert.That(TestFields.Height(field, 148, 50), Is.EqualTo(Ground(new float2(148f, 50f))).Within(0.6f), "Untouched past the end");
            }
        }

        [Test]
        public void FlipPutsTheHighSideOnTheRight()
        {
            using (TerrainField field = Gentle())
            {
                CliffShapeSettings shape = CliffShapeSettings.Default;
                shape.FlipSide = true;
                CliffOp op = Cliff(CliffOpMode.Lift, shape);
                _runner.Apply(field, op);
                int x = 70;
                int z0 = CurveZ(Cliff(CliffOpMode.Lift), x);
                float width = op.FaceWidth(CliffHeight, Ground(new float2(x, z0)));
                int right = z0 - (int)math.ceil(width + 8f);
                int left = z0 + 20;
                Assert.That(TestFields.Height(field, x, right) - Ground(new float2(x, right)), Is.EqualTo(CliffHeight).Within(0.6f), "High side on the right");
                Assert.That(TestFields.Height(field, x, left), Is.EqualTo(Ground(new float2(x, left))).Within(0.6f), "Low side on the left");
            }
        }

        [Test]
        public void PreviewShowsTheAddedRockQuicklyWithoutTouchingTheField()
        {
            using (TerrainField field = Gentle())
            using (var preview = new FieldPreviewLayer())
            {
                ulong before = field.ComputeContentHash();
                CliffOp warm = Cliff(CliffOpMode.AddedVolume);
                warm.FitToTerrain(field);
                preview.Update(field, warm); // warm-up (Burst compilation)
                double worst = 0.0;
                float3[] nodes = Nodes();
                for (int i = 0; i < 5; i++)
                {
                    nodes[1] += new float3(0.5f, 0f, 0.3f); // a handle drag
                    // The tool fits every op to the terrain; the fit is part of the measured time.
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    CliffOp op = Cliff(CliffOpMode.AddedVolume, CliffShapeSettings.Default, nodes);
                    op.FitToTerrain(field);
                    double fitMs = sw.Elapsed.TotalMilliseconds;
                    preview.Update(field, op, CliffTool.PreviewSettings);
                    worst = math.max(worst, fitMs + preview.LastUpdateMs);
                    Debug.Log($"[Geoshift] Cliff preview update: fit {fitMs:F1} ms, copy {preview.LastCopyMs:F1} ms, op {preview.LastOpMs:F1} ms, mesh {preview.LastMeshMs:F1} ms");
                }

                Debug.Log($"[Geoshift] Cliff preview: worst {worst:F1} ms, {preview.BricksCopied} bricks, {preview.TriangleCount} triangles");
                Assert.That(preview.HasPreview, Is.True);
                Assert.That(preview.TriangleCount, Is.GreaterThan(1000));
                Assert.That(worst, Is.LessThan(100.0), "Preview update per handle drag");
                Assert.That(field.ComputeContentHash(), Is.EqualTo(before), "The preview never changes the field");
                Bounds b = preview.Bounds;
                Assert.That(b.max.y, Is.GreaterThan(30f).And.LessThan(40f), "The added rock reaches the cliff top");
                Assert.That(b.min.z, Is.GreaterThan(15f), "Only the added rock, not the copied terrain");
            }
        }

        [Test]
        public void CommittedCliffIsOneUndoStep()
        {
            using (TerrainField field = Gentle())
            using (var stack = new FieldUndoStack(field))
            {
                ulong before = field.ComputeContentHash();
                stack.BeginRecording();
                _runner.Apply(field, Cliff(CliffOpMode.Lift), default, FieldOpSettings.Default, stack);
                Assert.That(stack.EndRecording("Build Cliff"), Is.True);
                Assert.That(field.ComputeContentHash(), Is.Not.EqualTo(before));
                Undo.PerformUndo();
                stack.Synchronize();
                Assert.That(field.ComputeContentHash(), Is.EqualTo(before));
            }
        }

        [Test]
        public void CliffNoiseIsDeterministicPerSeed()
        {
            using (TerrainField a = Gentle())
            using (TerrainField b = Gentle())
            using (TerrainField c = Gentle())
            {
                CliffShapeSettings shape = CliffShapeSettings.Default;
                _runner.Apply(a, Cliff(CliffOpMode.Lift, shape));
                _runner.Apply(b, Cliff(CliffOpMode.Lift, shape));
                shape.Seed = 2u;
                _runner.Apply(c, Cliff(CliffOpMode.Lift, shape));
                Assert.That(a.ComputeContentHash(), Is.EqualTo(b.ComputeContentHash()));
                Assert.That(a.ComputeContentHash(), Is.Not.EqualTo(c.ComputeContentHash()));
            }
        }

        [Test]
        public void CliffOpSmoothsTheCurveAndRejectsBadNodeLists()
        {
            CliffShapeSettings shape = CliffShapeSettings.Default;
            CliffOp op = Cliff(CliffOpMode.Lift);
            Assert.That(op.PointCount, Is.EqualTo(3 * CliffOp.Subdivisions + 1));
            Assert.That(op.Position(0), Is.EqualTo(Nodes()[0]));
            Assert.That(op.Position(CliffOp.Subdivisions), Is.EqualTo(Nodes()[1]), "The smoothed curve passes through the nodes");
            Assert.Throws<ArgumentException>(() => CliffOp.Create(new float3[1], new float[1], shape, CliffOpMode.Lift, 1f));
            Assert.Throws<ArgumentException>(() => CliffOp.Create(new float3[33], new float[33], shape, CliffOpMode.Lift, 1f));
            Assert.Throws<ArgumentException>(() => CliffOp.Create(new float3[2], new float[3], shape, CliffOpMode.Lift, 1f));
        }

        [Test]
        public void ToolDefaultsAreTheOpDefaults()
        {
            Assert.That(new SculptSettings().CliffShape, Is.EqualTo(CliffShapeSettings.Default));
        }

        [Test]
        public void FuzzedCliffsStayFiniteAndWatertight()
        {
            using (TerrainField field = TestFields.FromSdf(_scope, p => (p.y - Ground(p.xz)) * 0.9f, new int3(0, -8, 0), new int3(96, 48, 96)))
            {
                var rng = new Rng(1212u, 12);
                int nonFinite = 0;
                for (int i = 0; i < 40; i++)
                {
                    var shape = new CliffShapeSettings
                    {
                        FaceAngle = rng.NextFloat(20f, 90f), PlateauDepth = rng.NextFloat(0f, 12f), LayerThickness = rng.NextFloat(0.5f, 8f),
                        LedgeDepth = rng.NextFloat(0f, 4f), Talus = rng.NextFloat(0f, 1f), Roughness = rng.NextFloat(0f, 3f),
                        Erosion = rng.NextFloat(0f, 5f), NoiseScale = rng.NextFloat(1f, 16f), Seed = (uint)i, FlipSide = rng.NextBool(),
                    };
                    int count = rng.NextInt(2, 6);
                    var nodes = new float3[count];
                    var heights = new float[count];
                    var c = new float2(rng.NextFloat(30f, 66f), rng.NextFloat(30f, 66f));
                    for (int n = 0; n < count; n++)
                    {
                        float2 xz = c + new float2(rng.NextFloat(-14f, 14f), rng.NextFloat(-14f, 14f));
                        nodes[n] = new float3(xz.x, Ground(xz) + rng.NextFloat(-2f, 2f), xz.y);
                        heights[n] = rng.NextFloat(0f, 12f);
                    }

                    FieldOpResult r = _runner.Apply(field, CliffOp.Create(nodes, heights, shape, CliffOpMode.Lift, 1f));
                    nonFinite += r.NonFiniteCount;
                }

                Assert.That(nonFinite, Is.Zero);
                TestFields.AssertWatertight(field);
            }
        }
    }
}
