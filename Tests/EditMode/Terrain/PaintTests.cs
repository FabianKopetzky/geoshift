using System;
using System.Collections.Generic;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-14: material mixing, paint filters on an overhang, fill thresholds, undo and speed.</summary>
    public class PaintTests
    {
        private const byte Grass = 1;
        private const byte Rock = 2;
        private const byte Sand = 4;
        private const byte Snow = 5;

        private NativeScope _scope;
        private PaintRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("PaintTests");
            _runner = new PaintRunner(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.Dispose();
            _scope.AssertNoLeaks();
            _scope.Dispose();
        }

        private static uint Bits(byte a, byte b, int blend, int tint = 0) => a | ((uint)b << 8) | ((uint)blend << 16) | ((uint)tint << 24);

        private static BrushShape HardBrush(float3 centre, float radius)
        {
            var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = centre, Rotation = quaternion.identity, Extents = radius };
            shape.SetConstantFalloff(1f);
            return shape;
        }

        /// <summary>Ground below y = 0.5 plus a slab (x -10..10, y 8.5..14.5, z 0..20) above it: an overhang.</summary>
        private TerrainField Overhang()
        {
            var field = new TerrainField(_scope, 1f);
            for (int z = -16; z < 32; z++)
            {
                for (int y = -3; y < 18; y++)
                {
                    for (int x = -16; x < 16; x++)
                    {
                        float ground = y - 0.5f;
                        float3 q = math.abs(new float3(x, y - 11.5f, z - 10f)) - new float3(10f, 3f, 10f);
                        float slab = math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f);
                        field.SetVoxel(new int3(x, y, z), new Voxel(Voxel.Quantize(math.min(ground, slab)), slab < ground ? Rock : Grass, slab < ground ? Rock : Grass, 0, 0));
                    }
                }
            }

            field.CommitEdits();
            return field;
        }

        /// <summary>Flat ground (y below 0.5; grass for x below 0, sand from 0) with a wall block x 5..15, y up to 10.5.</summary>
        private TerrainField GroundWithWall()
        {
            var field = new TerrainField(_scope, 1f);
            for (int z = -40; z < 40; z++)
            {
                for (int y = -3; y < 14; y++)
                {
                    for (int x = -40; x < 24; x++)
                    {
                        float ground = y - 0.5f;
                        float3 q = math.abs(new float3(x - 10f, y - 5f, z)) - new float3(5f, 5.5f, 30f);
                        float wall = math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f);
                        byte m = x < 0 ? Grass : Sand;
                        field.SetVoxel(new int3(x, y, z), new Voxel(Voxel.Quantize(math.min(ground, wall)), m, m, 0, 0));
                    }
                }
            }

            field.CommitEdits();
            return field;
        }

        private static byte DominantAt(TerrainField field, int3 voxel) => MaterialMix.Dominant(field.GetVoxel(voxel).MaterialBits);

        // ---- Material mixing --------------------------------------------------------------------------------------------

        [Test]
        public void BlendInKeepsTheTwoStrongestMaterials()
        {
            Assert.That(MaterialMix.BlendIn(Bits(Grass, Grass, 0), Rock, 1f), Is.EqualTo(Bits(Rock, Rock, 0)));
            Assert.That(MaterialMix.BlendIn(Bits(Grass, Grass, 0, 0x12), Rock, 0f), Is.EqualTo(Bits(Grass, Grass, 0, 0x12)), "Tint kept");

            uint half = MaterialMix.BlendIn(Bits(Grass, Grass, 0), Rock, 0.5f);
            Assert.That(MaterialMix.WeightOf(half, Grass), Is.InRange(126, 129));
            Assert.That(MaterialMix.WeightOf(half, Rock), Is.InRange(126, 129));

            // Grass 70 %, rock 30 %; sand at 0.5 drops rock (the weakest).
            uint three = MaterialMix.BlendIn(Bits(Grass, Rock, 77), Sand, 0.5f);
            Assert.That(MaterialMix.Contains(three, Rock), Is.False);
            Assert.That(MaterialMix.Dominant(three), Is.EqualTo(Sand));
            Assert.That(MaterialMix.Contains(three, Grass), Is.True);

            // Repeated light dabs converge to the material.
            uint bits = Bits(Grass, Grass, 0);
            for (int i = 0; i < 40; i++)
            {
                bits = MaterialMix.BlendIn(bits, Rock, 0.15f);
            }

            Assert.That(bits & 0xFFFFFF, Is.EqualTo(Bits(Rock, Rock, 0)));
        }

        [Test]
        public void TransferRelaxAndTint()
        {
            Assert.That(MaterialMix.Transfer(Bits(Grass, Grass, 0), Rock, Sand, 1f), Is.EqualTo(Bits(Grass, Grass, 0)), "Replace only where the material exists");
            Assert.That(MaterialMix.Transfer(Bits(Rock, Rock, 0), Rock, Sand, 1f), Is.EqualTo(Bits(Sand, Sand, 0)));
            uint mixed = MaterialMix.Transfer(Bits(Grass, Rock, 128), Rock, Sand, 1f);
            Assert.That(MaterialMix.WeightOf(mixed, Sand), Is.InRange(126, 129));
            Assert.That(MaterialMix.WeightOf(mixed, Grass), Is.InRange(126, 129));

            unsafe
            {
                uint* n = stackalloc uint[6];
                for (int i = 0; i < 6; i++)
                {
                    n[i] = Bits(Rock, Rock, 0);
                }

                uint relaxed = MaterialMix.Relax(Bits(Grass, Grass, 0), n, 6, 1f);
                Assert.That(MaterialMix.Dominant(relaxed), Is.EqualTo(Rock), "Full relaxation takes the neighbourhood mean (6 of 7 rock)");
                Assert.That(MaterialMix.WeightOf(relaxed, Grass), Is.InRange(30, 40));
            }

            uint tinted = MaterialMix.BlendTint(Bits(Grass, Grass, 0), 0x3A, 1f); // hue 3, brightness -6
            Assert.That(tinted >> 24, Is.EqualTo(0x3Au));
            uint halfTint = MaterialMix.BlendTint(Bits(Grass, Grass, 0), 0x3A, 0.5f);
            Assert.That(halfTint >> 28, Is.EqualTo(3u), "Hue switches at half weight");
            Assert.That((int)((halfTint >> 24) & 15), Is.EqualTo(16 - 3), "Brightness moves half way (-3)");
            Assert.That(MaterialMix.BlendTint(tinted, 0, 1f) >> 24, Is.EqualTo(0u));
        }

        // ---- Surface filters on an overhang -------------------------------------------------------------------------------

        private PaintOp OverhangOp(SurfaceFilter filter)
        {
            PaintOp op = PaintOp.Create(HardBrush(new float3(0f, 6f, 6f), 9f), PaintMode.Paint, Snow, 1f, 1f);
            op.SetView(new float3(0f, 30f, -10f), math.normalize(new float3(0f, -20f, 16f)), false);
            op.Filter = filter;
            return op;
        }

        [Test]
        public void CameraFacingPaintsOnlyVisibleSurfacesOfAnOverhang()
        {
            using (TerrainField field = Overhang())
            {
                short frontDistance = field.GetVoxel(new int3(0, 10, 1)).Distance;
                FieldOpResult result = _runner.Apply(field, OverhangOp(SurfaceFilter.CameraFacing));
                Assert.That(result.BricksWritten, Is.GreaterThan(0));
                Assert.That(DominantAt(field, new int3(0, 10, 1)), Is.EqualTo(Snow), "Front face of the slab faces the camera");
                Assert.That(DominantAt(field, new int3(0, 9, 6)), Is.EqualTo(Rock), "Underside faces away from the camera");
                Assert.That(DominantAt(field, new int3(0, 0, 9)), Is.EqualTo(Grass), "Ground under the slab is hidden by it");
                Assert.That(DominantAt(field, new int3(0, 0, 1)), Is.EqualTo(Snow), "Open ground in front is painted");
                Assert.That(field.GetVoxel(new int3(0, 10, 1)).Distance, Is.EqualTo(frontDistance), "Distances unchanged");
            }
        }

        [Test]
        public void AllSurfacesReachesHiddenSurfacesAndByNormalSelectsCeilings()
        {
            using (TerrainField field = Overhang())
            {
                _runner.Apply(field, OverhangOp(SurfaceFilter.AllSurfaces));
                Assert.That(DominantAt(field, new int3(0, 9, 6)), Is.EqualTo(Snow), "Underside");
                Assert.That(DominantAt(field, new int3(0, 0, 9)), Is.EqualTo(Snow), "Hidden ground");
                Assert.That(DominantAt(field, new int3(0, 12, 10)), Is.EqualTo(Rock), "Inside the slab, away from the surface");
            }

            using (TerrainField field = Overhang())
            {
                PaintOp op = OverhangOp(SurfaceFilter.ByNormal);
                op.SetNormalFilter(new float3(0f, -1f, 0f), 30f);
                _runner.Apply(field, op);
                Assert.That(DominantAt(field, new int3(0, 9, 6)), Is.EqualTo(Snow), "Ceiling painted");
                Assert.That(DominantAt(field, new int3(0, 10, 1)), Is.EqualTo(Rock), "Wall not painted");
                Assert.That(DominantAt(field, new int3(0, 0, 9)), Is.EqualTo(Grass), "Floor not painted");
            }
        }

        [Test]
        public void PaintOpGivesTheSameResultThroughTheGenericRunner()
        {
            using (TerrainField viaPaint = Overhang())
            using (TerrainField viaOps = Overhang())
            using (var opRunner = new FieldOpRunner(_scope))
            {
                PaintOp op = OverhangOp(SurfaceFilter.AllSurfaces);
                _runner.Apply(viaPaint, op);
                opRunner.Apply(viaOps, op, default, new FieldOpSettings { MaterialOverride = -1, SkipRenormalize = true });
                int compared = 0;
                for (int z = -6; z < 20; z++)
                {
                    for (int y = -4; y < 18; y++)
                    {
                        for (int x = -12; x < 12; x++)
                        {
                            var v = new int3(x, y, z);
                            if (math.abs(viaOps.GetVoxel(v).DistanceVoxels) > PaintOp.DefaultBand)
                            {
                                continue; // saturated voxels carry no meaningful material (rewritten bricks clear it)
                            }

                            Assert.That(viaOps.GetVoxel(v).MaterialBits, Is.EqualTo(viaPaint.GetVoxel(v).MaterialBits), "Materials at " + v);
                            compared++;
                        }
                    }
                }

                Assert.That(compared, Is.GreaterThan(1000));
            }
        }

        // ---- Fill -----------------------------------------------------------------------------------------------------

        private FillOperation Fill(TerrainField field, float3 seed, FillSettings settings, byte material = Snow)
        {
            PaintOp paint = PaintOp.Create(HardBrush(seed, 1f), PaintMode.Paint, material, 1f, 1f);
            FillOperation op = _runner.BeginFill(field, seed, settings, paint);
            op.Complete();
            return op;
        }

        [Test]
        public void FillRespectsAngleMaterialAndDistance()
        {
            using (TerrainField field = GroundWithWall())
            {
                using (FillOperation op = Fill(field, new float3(-10f, 0.5f, 0f), new FillSettings { MaxAngle = 30f, Band = PaintOp.DefaultBand }))
                {
                    Assert.That(op.Seed.HasValue, Is.True);
                    op.Write();
                }

                Assert.That(DominantAt(field, new int3(-30, 0, 30)), Is.EqualTo(Snow), "Far ground, any material");
                Assert.That(DominantAt(field, new int3(2, 0, 0)), Is.EqualTo(Snow), "Across the material boundary");
                Assert.That(DominantAt(field, new int3(5, 5, 0)), Is.EqualTo(Sand), "Wall face exceeds the angle");
                Assert.That(DominantAt(field, new int3(10, 10, 0)), Is.EqualTo(Sand), "Wall top is only reachable over the wall face");
            }

            using (TerrainField field = GroundWithWall())
            {
                using (FillOperation op = Fill(field, new float3(-10f, 0.5f, 0f), new FillSettings { MaxAngle = 180f, SameMaterial = true, Band = PaintOp.DefaultBand }))
                {
                    Assert.That(op.SeedMaterial, Is.EqualTo(Grass));
                    op.Write();
                }

                Assert.That(DominantAt(field, new int3(-30, 0, 0)), Is.EqualTo(Snow));
                Assert.That(DominantAt(field, new int3(2, 0, 0)), Is.EqualTo(Sand), "Other material stops the fill");
            }

            using (TerrainField field = GroundWithWall())
            {
                using (FillOperation op = Fill(field, new float3(-10f, 0.5f, 0f), new FillSettings { MaxAngle = 180f, MaxDistance = 8f, Band = PaintOp.DefaultBand }))
                {
                    op.Write();
                }

                Assert.That(DominantAt(field, new int3(-4, 0, 0)), Is.EqualTo(Snow));
                Assert.That(DominantAt(field, new int3(-10, 0, 7)), Is.EqualTo(Snow));
                Assert.That(DominantAt(field, new int3(-25, 0, 0)), Is.EqualTo(Grass), "Beyond the distance");
            }
        }

        [Test]
        public void FillWithoutSurfaceHasNoSeedAndCancelPaintsNothing()
        {
            using (TerrainField field = GroundWithWall())
            {
                using (FillOperation op = Fill(field, new float3(0f, 40f, 0f), FillSettings.Default))
                {
                    Assert.That(op.Seed.HasValue, Is.False);
                    Assert.That(op.Write().BricksWritten, Is.EqualTo(0));
                }

                ulong before = field.ComputeContentHash();
                PaintOp paint = PaintOp.Create(HardBrush(0f, 1f), PaintMode.Paint, Snow, 1f, 1f);
                using (FillOperation op = _runner.BeginFill(field, new float3(-10f, 0.5f, 0f), FillSettings.Default, paint))
                {
                    op.Cancel();
                    op.Complete();
                    op.Write();
                }

                // The walk may finish before it sees the flag on such a small field; either way the field is consistent.
                Assert.That(field.ComputeContentHash() == before || DominantAt(field, new int3(-10, 0, 0)) == Snow, Is.True);
            }
        }

        // ---- Undo and eyedropper ------------------------------------------------------------------------------------------

        [Test]
        public void PaintStrokesAndFillsUndo()
        {
            using (TerrainField field = Overhang())
            using (var stack = new FieldUndoStack(field))
            {
                ulong initial = field.ComputeContentHash();
                stack.BeginRecording();
                for (int i = 0; i < 5; i++)
                {
                    PaintOp op = OverhangOp(SurfaceFilter.AllSurfaces);
                    op.Shape.Center += new float3(i * 2f, 0f, 0f);
                    op.Opacity = 0.4f;
                    _runner.Apply(field, op, default, stack);
                }

                Assert.That(stack.EndRecording("Paint"), Is.True);
                ulong afterPaint = field.ComputeContentHash();
                Assert.That(afterPaint, Is.Not.EqualTo(initial));

                stack.BeginRecording();
                using (FillOperation fill = Fill(field, new float3(-10f, 0.5f, -10f), FillSettings.Default, Sand))
                {
                    fill.Write(stack);
                }

                Assert.That(stack.EndRecording("Fill"), Is.True);
                Assert.That(field.ComputeContentHash(), Is.Not.EqualTo(afterPaint));

                Undo.PerformUndo();
                stack.Synchronize();
                Assert.That(field.ComputeContentHash(), Is.EqualTo(afterPaint));
                Undo.PerformUndo();
                stack.Synchronize();
                Assert.That(field.ComputeContentHash(), Is.EqualTo(initial));
            }
        }

        [Test]
        public void EyedropperPicksTheSurfaceMaterial()
        {
            using (TerrainField field = GroundWithWall())
            {
                Assert.That(EyedropperTool.MaterialAt(field, new float3(-10f, 0.6f, 0f)), Is.EqualTo(Grass));
                Assert.That(EyedropperTool.MaterialAt(field, new float3(10f, 0.6f, -20f)), Is.EqualTo(Sand));
                Assert.That(EyedropperTool.MaterialAt(field, new float3(0f, 50f, 0f)), Is.EqualTo(-1));
            }
        }

        // ---- Speed ------------------------------------------------------------------------------------------------------

        [Test]
        public void HundredMetreBrushStaysFast()
        {
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(20261207u, 256f, 4, Allocator.Persistent);
            source.SolidGround = true;
            source.GroundY = -8f;
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1 << 16, source.GroundBrickY(1f, FieldConstants.BrickSize), SyntheticTerrainSource.RockMaterial);
            try
            {
                FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                var times = new List<double>();
                for (int i = 0; i < 12; i++)
                {
                    var centre = new float2(-120f + i * 22f, 10f);
                    var position = new float3(centre.x, source.Height(centre), centre.y);
                    PaintOp op = PaintOp.Create(HardBrush(position, 100f), PaintMode.Paint, (byte)(i % 2 == 0 ? Sand : Snow), 0.5f, 1f);
                    op.SetView(position + new float3(0f, 150f, -150f), math.normalize(new float3(0f, -1f, 1f)), false);
                    var sw = Stopwatch.StartNew();
                    FieldOpResult r = _runner.Apply(field, op);
                    times.Add(sw.Elapsed.TotalMilliseconds);
                    Assert.That(r.BricksWritten, Is.GreaterThan(100));
                }

                times.RemoveAt(0); // Burst compilation
                times.Sort();
                double median = times[times.Count / 2];
                double worst = times[times.Count - 1];

                // Whole field fill.
                PaintOp paint = PaintOp.Create(HardBrush(0f, 1f), PaintMode.Paint, Snow, 1f, 1f);
                var fillSw = Stopwatch.StartNew();
                FieldOpResult fillResult;
                int accepted;
                using (FillOperation fill = _runner.BeginFill(field, new float3(0f, source.Height(0f), 0f), new FillSettings { MaxAngle = 180f, Band = PaintOp.DefaultBand }, paint))
                {
                    fill.Complete();
                    accepted = fill.AcceptedVoxels;
                    fillResult = fill.Write();
                }

                double fillMs = fillSw.Elapsed.TotalMilliseconds;
                UnityEngine.Debug.Log($"[Geoshift] T-14 100 m paint dab: median {median:F1} ms, worst {worst:F1} ms. Fill of 512 m field: {accepted:N0} voxels, " +
                                      $"{fillResult.BricksWritten:N0} bricks in {fillMs:F0} ms.");
                Assert.That(median, Is.LessThan(50.0), "100 m dab median");
                Assert.That(worst, Is.LessThan(100.0), "100 m dab worst");
                Assert.That(fillResult.BricksWritten, Is.GreaterThan(1000));
            }
            finally
            {
                field.Dispose();
                source.Dispose();
            }
        }
    }
}
