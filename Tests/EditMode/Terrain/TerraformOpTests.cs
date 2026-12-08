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

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-10: Flatten, Level, Extrude and Undercut on the cliff-wall test terrain.</summary>
    public class TerraformOpTests
    {
        private const float Ground = 2.4f;
        private const float CliffTop = 30.4f;
        private const float FaceZ = 24f;

        private NativeScope _scope;
        private FieldOpRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("TerraformOpTests");
            _runner = new FieldOpRunner(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.Dispose();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        private static float Box(float3 p, float3 min, float3 max)
        {
            float3 c = (min + max) * 0.5f;
            float3 q = math.abs(p - c) - (max - min) * 0.5f;
            return math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f);
        }

        /// <summary>Ground at 2.4 m and a rock block x 8..56, z 24..48, up to 30.4 m: its face at z = 24 looks to -z.</summary>
        private TerrainField Cliff()
        {
            return TestFields.FromSdf(_scope,
                p => math.min(p.y - Ground, Box(p, new float3(8f, -8f, FaceZ), new float3(56f, CliffTop, 48f))),
                new int3(0, -8, 0), new int3(64, 40, 64), -1);
        }

        private static BrushShape Brush(float3 centre, float radius, float hardness)
        {
            var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = centre, Rotation = quaternion.identity, Extents = radius };
            var table = new float[BrushShape.FalloffResolution];
            for (int i = 0; i < table.Length; i++)
            {
                float t = i / (float)(table.Length - 1);
                table[i] = hardness >= 1f ? 1f : 1f - math.smoothstep(hardness, 1f, t);
            }

            shape.SetFalloff(table);
            return shape;
        }

        private FieldOpResult Apply<TOp>(TerrainField field, TOp op) where TOp : unmanaged, IFieldOp
        {
            FieldOpResult r = _runner.Apply(field, op, default, FieldOpSettings.Default);
            Assert.That(r.NonFiniteCount, Is.Zero);
            return r;
        }

        private static bool Solid(TerrainField field, int x, int y, int z) => field.GetVoxel(new int3(x, y, z)).IsSolid;

        [Test]
        public void RoundConeMatchesSpheresAndCapsules()
        {
            var a = new float3(1f, 2f, 3f);
            var b = new float3(6f, 2f, 3f);
            var p = new float3(3f, 5f, 3f);
            Assert.That(SweptOp.RoundCone(p, a, b, 1.5f, 1.5f), Is.EqualTo(SweptOp.Capsule(p, a, b, 1.5f)).Within(1e-4f));
            Assert.That(SweptOp.RoundCone(a, a, a, 2f, 1f), Is.EqualTo(-2f).Within(1e-5f), "Degenerate cone is the larger sphere");
            Assert.That(SweptOp.RoundCone(new float3(1f, 2f, 0f), a, b, 3f, 1f), Is.EqualTo(0f).Within(1e-4f), "On the start sphere");
            Assert.That(SweptOp.RoundCone(new float3(8f, 2f, 3f), a, b, 3f, 1f), Is.EqualTo(1f).Within(1e-4f), "Beyond the tip");
        }

        [Test]
        public void ExtrudeMakesALedge()
        {
            using (TerrainField field = Cliff())
            {
                Assert.That(Solid(field, 32, 16, 18), Is.False);
                var anchor = new float3(32f, 16f, FaceZ);
                SweptOp op = SweptOp.Extrude(anchor, new float3(0f, 0f, -1f), 8f, 3f, Brush(anchor, 3f, 1f), 1f, 0.5f, 1f);
                Apply(field, op);

                Assert.That(Solid(field, 32, 16, 18), Is.True, "Ledge in front of the wall");
                Assert.That(Solid(field, 32, 16, 15), Is.True, "Ledge reaches the drag length");
                Assert.That(Solid(field, 32, 16, 11), Is.False, "Nothing beyond the tip");
                Assert.That(Solid(field, 32, 10, 18), Is.False, "Air below the ledge: a ledge, not a ramp");
                Assert.That(Solid(field, 32, 22, 18), Is.False, "Air above the ledge");
                Assert.That(TestFields.Height(field, 32, 18), Is.EqualTo(19f).Within(0.6f));
            }
        }

        [Test]
        public void NewTerrainFarFromSolidTakesTheSurfaceMaterial()
        {
            Func<float3, float> cliff = p => math.min(p.y - Ground, Box(p, new float3(8f, -8f, FaceZ), new float3(56f, CliffTop, 48f)));
            using (TerrainField plain = TestFields.FromSdf(_scope, cliff, new int3(0, -8, 0), new int3(64, 40, 64), -1, 3))
            using (TerrainField surface = TestFields.FromSdf(_scope, cliff, new int3(0, -8, 0), new int3(64, 40, 64), -1, 3))
            {
                var anchor = new float3(32f, 16f, FaceZ);
                SweptOp op = SweptOp.Extrude(anchor, new float3(0f, 0f, -1f), 8f, 3f, Brush(anchor, 3f, 1f), 1f, 0.5f, 1f);
                _runner.Apply(plain, op, default, FieldOpSettings.Default);
                FieldOpSettings settings = FieldOpSettings.AtSurface(surface, anchor);
                Assert.That(settings.FallbackMaterial, Is.EqualTo(3));
                _runner.Apply(surface, op, default, settings);

                Assert.That(plain.GetVoxel(new int3(32, 16, 23)).MatA, Is.EqualTo(3), "Near the wall: inherited");
                Assert.That(plain.GetVoxel(new int3(32, 16, 17)).MatA, Is.EqualTo(FieldConstants.DefaultMaterial), "Far from solid: default");
                Assert.That(surface.GetVoxel(new int3(32, 16, 17)).MatA, Is.EqualTo(3), "Far from solid: the surface's material");
            }
        }

        [Test]
        public void ExtrudeAlongAnAxisAndInvertedCarves()
        {
            float3 up = ExtrudeTool.DirectionFor(ExtrudeDirection.AxisY, new float3(0.3f, 0.9f, 0f), new float3(0f, 0f, 1f));
            Assert.That(up, Is.EqualTo(new float3(0f, 1f, 0f)));
            float3 toCamera = ExtrudeTool.DirectionFor(ExtrudeDirection.View, new float3(0f, 1f, 0f), new float3(0f, 0f, 1f));
            Assert.That(toCamera, Is.EqualTo(new float3(0f, 0f, -1f)));

            using (TerrainField field = Cliff())
            {
                var anchor = new float3(32f, CliffTop, 36f);
                Apply(field, SweptOp.Create(anchor, anchor - new float3(0f, 6f, 0f), 2.5f, Brush(anchor, 2.5f, 1f), 1f, SweptOpMode.Subtract, 0.5f, 1f));
                Assert.That(Solid(field, 32, 27, 36), Is.False, "Pushed-in hole");
                Assert.That(Solid(field, 32, 27, 41), Is.True);
            }
        }

        [Test]
        public void UndercutMakesAnOverhangWithAnOptionalLip()
        {
            using (TerrainField plain = Cliff())
            using (TerrainField lipped = Cliff())
            {
                var anchor = new float3(24f, 10f, FaceZ);
                BrushShape profile = Brush(anchor, 4f, 1f);
                Apply(plain, SweptOp.Undercut(anchor, new float3(0f, 0f, -1f), 8f, 4f, profile, 1f, 0f, 0.5f, 1f, new float3(0f, 0f, 1f)));
                Apply(lipped, SweptOp.Undercut(anchor, new float3(0f, 0f, -1f), 8f, 4f, profile, 1f, 0.3f, 0.5f, 1f, new float3(0f, 0f, 1f)));

                Assert.That(Solid(plain, 24, 10, 28), Is.False, "Carved into the wall");
                Assert.That(Solid(plain, 24, 10, 31), Is.False, "Down to the drag depth");
                Assert.That(Solid(plain, 24, 10, 37), Is.True, "Not beyond it");
                Assert.That(Solid(plain, 24, 18, 28), Is.True, "Rock above the carve: an overhang");
                Assert.That(TestFields.Height(plain, 24, 28), Is.EqualTo(CliffTop).Within(0.6f), "Cliff top unchanged");

                Assert.That(Solid(plain, 24, 13, 25), Is.False, "No lip: the opening's top is carved");
                Assert.That(Solid(lipped, 24, 13, 25), Is.True, "Lip: a rim stays at the top of the opening");
                Assert.That(Solid(lipped, 24, 10, 28), Is.False, "The carve itself is unchanged");
            }
        }

        [Test]
        public void UndercutDirectionIsHorizontal()
        {
            float3 d = SweptOp.UndercutDirection(new float3(0.6f, 0.5f, -0.6f), new float3(0f, 0f, 1f));
            Assert.That(d.y, Is.Zero);
            Assert.That(math.length(d), Is.EqualTo(1f).Within(1e-5f));
            Assert.That(d.x, Is.LessThan(0f));
            Assert.That(d.z, Is.GreaterThan(0f));
            Assert.That(SweptOp.UndercutDirection(new float3(0f, 1f, 0f), new float3(1f, -0.5f, 0f)), Is.EqualTo(new float3(1f, 0f, 0f)), "Floor: falls back to the view");
        }

        [Test]
        public void FlattenProducesAPlaneWithinOneVoxel([Values(0f, 0.2f)] float tilt)
        {
            using (TerrainField field = TestFields.FromSdf(_scope,
                       p => (p.y - (6f + 2.5f * math.sin(p.x * 0.4f) * math.cos(p.z * 0.3f))) * 0.8f,
                       new int3(0, -8, 0), new int3(64, 24, 64), -1))
            {
                var point = new float3(32f, 6.3f, 32f);
                float3 normal = math.normalize(new float3(tilt, 1f, 0f));
                for (int pass = 0; pass < 2; pass++)
                {
                    for (float z = 20f; z <= 44f; z += 3f)
                    {
                        for (float x = 20f; x <= 44f; x += 3f)
                        {
                            var c = new float3(x, 0f, z);
                            c -= normal * math.dot(c - point, normal);
                            Apply(field, PlaneOp.Create(Brush(c, 5f, 0.6f), point, normal, PlaneMode.Both, 1f, 1f));
                        }
                    }
                }

                float worst = 0f;
                for (int z = 24; z <= 40; z++)
                {
                    for (int x = 24; x <= 40; x++)
                    {
                        float expected = point.y - normal.x / normal.y * (x - point.x);
                        worst = math.max(worst, math.abs(TestFields.Height(field, x, z, 30f) - expected));
                    }
                }

                Assert.That(worst, Is.LessThanOrEqualTo(1f), "Flattened surface stays within one voxel of the plane");
            }
        }

        [Test]
        public void FlattenCutOnlyNeverAdds()
        {
            using (TerrainField field = TestFields.FromSdf(_scope, p => p.y - (6f + 3f * math.sin(p.x * 0.3f)), new int3(0, -8, 0), new int3(64, 24, 64), -1))
            {
                float before = TestFields.Height(field, 37, 32, 30f); // trough (about 3 m); the crest is at x = 26 (about 9 m)
                var point = new float3(32f, 6f, 32f);
                Apply(field, PlaneOp.Create(Brush(new float3(32f, 6f, 32f), 10f, 0.8f), point, new float3(0f, 1f, 0f), PlaneMode.CutOnly, 1f, 1f));
                Assert.That(TestFields.Height(field, 37, 32, 30f), Is.EqualTo(before).Within(0.05f), "Trough untouched");
                Assert.That(TestFields.Height(field, 26, 32, 30f), Is.EqualTo(6f).Within(0.6f), "Crest cut to the plane");
            }
        }

        [Test]
        public void LevelSetsTheTargetHeight()
        {
            using (TerrainField field = Cliff())
            {
                // Fill on the ground, cut on the cliff top.
                Apply(field, HeightOp.Create(Brush(new float3(32f, Ground, 10f), 6f, 0.6f), 9.5f, PlaneMode.Both, 1f, 1f));
                Apply(field, HeightOp.Create(Brush(new float3(32f, CliffTop, 38f), 6f, 0.6f), 22.5f, PlaneMode.Both, 1f, 1f));
                for (int dz = -2; dz <= 2; dz++)
                {
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        Assert.That(TestFields.Height(field, 32 + dx, 10 + dz), Is.EqualTo(9.5f).Within(0.5f));
                        Assert.That(TestFields.Height(field, 32 + dx, 38 + dz), Is.EqualTo(22.5f).Within(0.5f));
                    }
                }
            }
        }

        [Test]
        public void LevelRangeLimitsHowFarTheSurfaceMoves()
        {
            using (TerrainField field = Cliff())
            {
                Apply(field, HeightOp.Create(Brush(new float3(32f, CliffTop, 38f), 6f, 0.6f), 10f, PlaneMode.Both, 1f, 1f, 4f, 4f));
                Apply(field, HeightOp.Create(Brush(new float3(32f, Ground, 10f), 6f, 0.6f), 20f, PlaneMode.Both, 1f, 1f, 4f, 3f));
                Assert.That(TestFields.Height(field, 32, 38), Is.EqualTo(CliffTop - 4f).Within(0.6f), "Cut at most 4 m");
                Assert.That(TestFields.Height(field, 32, 10), Is.EqualTo(Ground + 3f).Within(0.6f), "Filled at most 3 m");
                Assert.That(Solid(field, 32, 4, 30), Is.True, "Cliff interior untouched");
            }
        }

        [Test]
        public void EachToolStrokeIsOneUndoStepAndDragsRevertCleanly()
        {
            using (TerrainField field = Cliff())
            using (TerrainField reference = Cliff())
            using (var stack = new FieldUndoStack(field))
            {
                ulong initial = field.ComputeContentHash();
                var anchor = new float3(32f, 16f, FaceZ);
                BrushShape profile = Brush(anchor, 3f, 0f);
                SweptOp Extrude(float length) => SweptOp.Extrude(anchor, new float3(0f, 0f, -1f), length, 3f, profile, 0.35f, 0.5f, 1f);

                // A drag that grows, shrinks and settles at 6 m.
                stack.BeginRecording();
                foreach (float length in new[] { 3f, 9f, 6f })
                {
                    stack.RevertRecording();
                    _runner.Apply(field, Extrude(length), default, FieldOpSettings.Default, stack);
                }

                Assert.That(stack.EndRecording("Extrude"), Is.True);
                _runner.Apply(reference, Extrude(6f), default, FieldOpSettings.Default);
                Assert.That(field.ComputeContentHash(), Is.EqualTo(reference.ComputeContentHash()), "Reverting and re-applying equals one application");

                // Flatten and Level strokes of several dabs each.
                stack.BeginRecording();
                for (int i = 0; i < 4; i++)
                {
                    _runner.Apply(field, PlaneOp.Create(Brush(new float3(20f + i * 2f, Ground, 8f), 4f, 0.5f), new float3(0f, 4f, 0f), new float3(0f, 1f, 0f), PlaneMode.Both, 1f, 1f),
                        default, FieldOpSettings.Default, stack);
                }

                Assert.That(stack.EndRecording("Flatten"), Is.True);
                ulong afterFlatten = field.ComputeContentHash();
                stack.BeginRecording();
                for (int i = 0; i < 3; i++)
                {
                    _runner.Apply(field, HeightOp.Create(Brush(new float3(44f, Ground, 8f + i * 2f), 4f, 0.5f), 7f, PlaneMode.Both, 1f, 1f), default, FieldOpSettings.Default, stack);
                }

                Assert.That(stack.EndRecording("Level"), Is.True);
                Assert.That(stack.Count, Is.EqualTo(3), "One undo step per stroke");

                Undo.PerformUndo();
                stack.Synchronize();
                Assert.That(field.ComputeContentHash(), Is.EqualTo(afterFlatten));
                Undo.PerformUndo();
                stack.Synchronize();
                Undo.PerformUndo();
                stack.Synchronize();
                Assert.That(field.ComputeContentHash(), Is.EqualTo(initial));
            }
        }

        [Test]
        public void DragBackToZeroRecordsNothing()
        {
            using (TerrainField field = Cliff())
            using (var stack = new FieldUndoStack(field))
            {
                ulong initial = field.ComputeContentHash();
                var anchor = new float3(32f, 16f, FaceZ);
                stack.BeginRecording();
                _runner.Apply(field, SweptOp.Extrude(anchor, new float3(0f, 0f, -1f), 5f, 3f, Brush(anchor, 3f, 1f), 1f, 0.5f, 1f), default, FieldOpSettings.Default, stack);
                stack.RevertRecording();
                Assert.That(field.ComputeContentHash(), Is.EqualTo(initial));
                Assert.That(stack.EndRecording("Extrude"), Is.False, "A drag that ends where it began is no undo step");
            }
        }

        [Test]
        public void LineDragLengthFollowsTheMouseRay()
        {
            var anchor = new float3(0f, 0f, 0f);
            var dir = new float3(0f, 0f, -1f);
            // Camera to the side, looking at the point 7 m along the line.
            float length = SweepTool.LineDragLength(anchor, dir, new float3(20f, 3f, -7f), new float3(-20f, -3f, 0f));
            Assert.That(length, Is.EqualTo(7f).Within(1e-3f));
            Assert.That(SweepTool.LineDragLength(anchor, dir, new float3(20f, 0f, 5f), new float3(-1f, 0f, 0f)), Is.Zero, "Behind the anchor");
            Assert.That(float.IsNaN(SweepTool.LineDragLength(anchor, dir, new float3(0f, 0f, -20f), new float3(0f, 0f, 1f))), Is.True, "Parallel");
        }

        [Test]
        public void FuzzedTerraformOpsStayFiniteAndWatertight()
        {
            using (TerrainField field = TestFields.FromSdf(_scope, p => Box(p, new float3(12f, 12f, 12f), new float3(44f, 36f, 44f)),
                       new int3(0, 0, 0), new int3(56, 48, 56)))
            {
                var rng = new Rng(1010u, 10);
                int nonFinite = 0;
                int flips = 0;
                for (int i = 0; i < 300; i++)
                {
                    var c = new float3(rng.NextFloat(14f, 42f), rng.NextFloat(14f, 34f), rng.NextFloat(14f, 42f));
                    BrushShape brush = Brush(c, rng.NextFloat(1.5f, 6f), rng.NextFloat(0f, 1f));
                    var mode = (PlaneMode)rng.NextInt(0, 3);
                    FieldOpResult r;
                    switch (rng.NextInt(0, 4))
                    {
                        case 0:
                            float3 n = math.normalizesafe(new float3(rng.NextFloat(-1f, 1f), rng.NextFloat(-1f, 1f), rng.NextFloat(-1f, 1f)));
                            r = _runner.Apply(field, PlaneOp.Create(brush, c, n, mode, rng.NextFloat(0.2f, 1f), 1f));
                            break;
                        case 1:
                            r = _runner.Apply(field, HeightOp.Create(brush, rng.NextFloat(16f, 32f), mode, rng.NextFloat(0.2f, 1f), 1f,
                                rng.NextFloat(0f, 5f), rng.NextFloat(0f, 5f)));
                            break;
                        case 2:
                            float3 d = math.normalizesafe(new float3(rng.NextFloat(-1f, 1f), rng.NextFloat(-1f, 1f), rng.NextFloat(-1f, 1f)));
                            r = _runner.Apply(field, SweptOp.Extrude(c, d, rng.NextFloat(0f, 6f), rng.NextFloat(1f, 4f), brush, rng.NextFloat(0f, 1f),
                                rng.NextFloat(0f, 1f), 1f, rng.NextInt(0, 2) == 1));
                            break;
                        default:
                            float3 w = new float3(rng.NextFloat(-1f, 1f), rng.NextFloat(-1f, 1f), rng.NextFloat(-1f, 1f));
                            r = _runner.Apply(field, SweptOp.Undercut(c, w, rng.NextFloat(0f, 6f), rng.NextFloat(1f, 4f), brush, rng.NextFloat(0f, 1f),
                                rng.NextFloat(0f, 0.5f), rng.NextFloat(0f, 1f), 1f, new float3(0f, 0f, 1f)));
                            break;
                    }

                    nonFinite += r.NonFiniteCount;
                    flips += r.TopologyFlips;
                }

                Assert.That(nonFinite, Is.Zero);
                Assert.That(flips, Is.GreaterThan(0), "The sharp ops needed the topology guard");
                TestFields.AssertWatertight(field);
            }
        }
    }
}
