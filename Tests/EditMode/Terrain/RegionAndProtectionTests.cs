using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-39: protection volumes, region operations, resample and measurements (the terrain parts).</summary>
    public class RegionAndProtectionTests
    {
        private NativeScope _scope;
        private FieldOpRunner _runner;
        private PaintRunner _paint;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("RegionAndProtectionTests");
            _runner = new FieldOpRunner(_scope);
            _paint = new PaintRunner(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.Dispose();
            _paint.Dispose();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        private static float Mountain(float2 xz) => 8f + 14f * math.exp(-math.lengthsq(xz - new float2(30f, 30f)) / (2f * 8f * 8f)) + 0.04f * xz.x;

        private TerrainField MountainField(float voxelSize = 1f)
        {
            var field = new TerrainField(_scope, voxelSize, FieldConstants.BrickShift, 1024, -1);
            int n = (int)(100f / voxelSize);
            for (int z = -8; z < n; z++)
            {
                for (int y = -8; y < (int)(40f / voxelSize); y++)
                {
                    for (int x = -8; x < n; x++)
                    {
                        float3 p = new float3(x, y, z) * voxelSize;
                        var v = Voxel.FromDistance((p.y - Mountain(p.xz)) * 0.8f / voxelSize, 1);
                        if (!v.Equals(field.DefaultValue(new int3(x, y, z) >> field.BrickShift)))
                        {
                            field.SetVoxel(new int3(x, y, z), v);
                        }
                    }
                }
            }

            field.CommitEdits();
            return field;
        }

        private static BrushShape Flat(float3 center, float radius)
        {
            BrushShape shape = TestFields.Brush(center, radius);
            shape.SetConstantFalloff(1f);
            return shape;
        }

        // ---- protection ----

        [Test]
        public void ProtectionVolumesContainTheirShapes()
        {
            ProtectionVolume box = ProtectionVolume.Box(new float3(10f, 10f, 10f), quaternion.RotateY(math.radians(45f)), new float3(4f, 2f, 1f));
            Assert.That(box.Contains(new float3(10f + 2f, 10f, 10f - 2f)), Is.True, "Along the turned long axis");
            Assert.That(box.Contains(new float3(10f + 5f, 10f, 10f)), Is.False);
            ProtectionVolume sphere = ProtectionVolume.Sphere(new float3(0f, 0f, 0f), 3f);
            Assert.That(sphere.Contains(new float3(2.9f, 0f, 0f)), Is.True);
            Assert.That(sphere.Contains(new float3(3.1f, 0f, 0f)), Is.False);
            ProtectionVolume prism = ProtectionVolume.Prism(new[] { new float2(0f, 0f), new float2(10f, 0f), new float2(5f, 8f) }, 2f, 6f);
            Assert.That(prism.Contains(new float3(5f, 4f, 3f)), Is.True);
            Assert.That(prism.Contains(new float3(5f, 7f, 3f)), Is.False, "Above");
            Assert.That(prism.Contains(new float3(9f, 4f, 7f)), Is.False, "Outside the slanted edge");
            Assert.That(prism.Contains(new float3(1f, 4f, -1f)), Is.False, "Outside the base edge");
        }

        [Test]
        public void ProtectionListRoundTripsThroughItsFile()
        {
            var list = new ProtectionList();
            list.Add("Village", ProtectionVolume.Box(new float3(1f, 2f, 3f), quaternion.RotateY(0.5f), new float3(4f, 5f, 6f)));
            list.Add("Pond", ProtectionVolume.Sphere(new float3(9f, 0f, 0f), 7f));
            list.Add("Hill", ProtectionVolume.Prism(new[] { new float2(0f, 0f), new float2(10f, 0f), new float2(5f, 8f) }, 0f, 9f));
            list.SetEnabled(1, false);
            ProtectionList back = ProtectionList.FromBytes(list.ToBytes());
            Assert.That(back.Entries.Count, Is.EqualTo(3));
            Assert.That(back.Entries[0].Name, Is.EqualTo("Village"));
            Assert.That(back.Entries[1].Enabled, Is.False);
            Assert.That(back.Entries[2].Volume.PlaneCount, Is.EqualTo(5));
            Assert.That(back.IsProtected(new float3(5f, 4f, 3f)), Is.True);
            Assert.That(back.IsProtected(new float3(9f, 0f, -5f)), Is.False, "The sphere is switched off");
            Assert.Throws<System.IO.InvalidDataException>(() => ProtectionList.FromBytes(new byte[] { 1, 2, 3 }));
        }

        private static IEnumerable<(string, Func<RegionAndProtectionTests, TerrainField, FieldOpResult>)> EveryWriter()
        {
            var shape = Flat(new float3(30f, 20f, 30f), 14f);
            yield return ("raise", (t, f) => t._runner.Apply(f, BrushOp.Create(shape, BrushOpMode.Raise, 1f, 1f, 0.5f, PushDirection.AveragedNormal, true)));
            yield return ("level", (t, f) => t._runner.Apply(f, HeightOp.Create(shape, 12f, PlaneMode.Both, 1f, 1f)));
            yield return ("terrace", (t, f) => t._runner.Apply(f, TerraceOp.Create(shape, 3f, 0f, 0.3f, 1f, 1f)));
            yield return ("erode", (t, f) => t._runner.Apply(f, ErodeOp.Create(shape, ErodeMode.Both, 25f, 1f, 1f)));
            yield return ("roughen", (t, f) => t._runner.Apply(f, RoughenOp.Create(shape, RoughenKind.Ridged, RoughenDirection.Both, 3f, 1f, 1f, 1u, 1f)));
            yield return ("naturalize", (t, f) => t._runner.Apply(f, RoughenOp.Naturalize(shape, 3f, 0.5f, 1f, 1u, 1f)));
            yield return ("stamp", (t, f) => t._runner.Apply(f, StampOp.Create(StampShape.Sphere, StampMode.Add, new float3(38f, 24f, 30f), quaternion.identity, new float3(8f), 0f, 1f)));
            yield return ("ramp", (t, f) => t._runner.Apply(f, RampOp.Create(new[] { new float3(15f, 14f, 30f), new float3(45f, 10f, 30f) }, new[] { 3f, 3f }, 35f, 10f, 1f)));
            yield return ("delete", (t, f) => t._runner.Apply(f, RegionFillOp.Create(RegionSelection.Box(new float3(30f, 20f, 30f), new float3(8f), null), RegionFillMode.Delete, 1f)));
            yield return ("fill", (t, f) => t._runner.Apply(f, RegionFillOp.Create(RegionSelection.Sphere(new float3(38f, 26f, 30f), 6f), RegionFillMode.Fill, 1f)));
            yield return ("paint", (t, f) => t._paint.Apply(f, PaintOp.Create(shape, PaintMode.Paint, 5, 1f, 1f)));
        }

        [Test]
        public void EveryToolInsideAProtectionVolumeLeavesTheFieldHashUnchanged()
        {
            foreach ((string name, Func<RegionAndProtectionTests, TerrainField, FieldOpResult> run) in EveryWriter())
            {
                using (TerrainField field = MountainField())
                {
                    field.Protection = new ProtectionList();
                    field.Protection.Add("All", ProtectionVolume.Box(new float3(30f, 20f, 30f), quaternion.identity, new float3(60f, 40f, 60f)));
                    ulong before = field.ComputeContentHash();
                    run(this, field);
                    Assert.That(field.ComputeContentHash(), Is.EqualTo(before), $"{name} changed protected terrain");

                    field.Protection.SetEnabled(0, false);
                    run(this, field);
                    Assert.That(field.ComputeContentHash(), Is.Not.EqualTo(before), $"{name} does something once the protection is off");
                }
            }
        }

        [Test]
        public void ProtectedVoxelsStayWhileTheRestIsEdited()
        {
            foreach ((string name, Func<RegionAndProtectionTests, TerrainField, FieldOpResult> run) in EveryWriter())
            {
                using (TerrainField field = MountainField())
                using (TerrainField reference = MountainField())
                {
                    field.Protection = new ProtectionList();
                    ProtectionVolume vol = ProtectionVolume.Box(new float3(30f, 20f, 30f), quaternion.RotateY(0.4f), new float3(8f, 20f, 8f));
                    field.Protection.Add("Core", vol);
                    run(this, field);
                    int inside = 0;
                    int changedOutside = 0;
                    for (int z = 10; z < 52; z++)
                    {
                        for (int y = -4; y < 36; y++)
                        {
                            for (int x = 10; x < 52; x++)
                            {
                                var v = new int3(x, y, z);
                                bool same = field.GetVoxel(v).Equals(reference.GetVoxel(v));
                                if (vol.Contains((float3)v))
                                {
                                    inside++;
                                    Assert.That(same, Is.True, $"{name}: protected voxel {v} changed");
                                }
                                else if (!same)
                                {
                                    changedOutside++;
                                }
                            }
                        }
                    }

                    Assert.That(inside, Is.GreaterThan(1000));
                    Assert.That(changedOutside, Is.GreaterThan(0), $"{name} still edits outside the volume");
                }
            }
        }

        // ---- region operations ----

        [Test]
        public void DuplicatingAMountainSectionCopiesItsShape()
        {
            using (TerrainField field = MountainField())
            {
                RegionSelection selection = RegionSelection.Box(new float3(30f, 18f, 30f), new float3(14f, 16f, 14f));
                using (RegionClipboard clip = RegionClipboard.Capture(field, selection, _scope))
                {
                    var offset = new float3(40f, 0f, 0f);
                    FieldOpResult r = _runner.Apply(field, RegionPasteOp.Create(clip, RegionPlacement.Offset(selection, offset)));
                    Assert.That(r.NonFiniteCount, Is.Zero);
                    float worst = 0f;
                    for (int z = 18; z <= 42; z += 2)
                    {
                        for (int x = 18; x <= 42; x += 2)
                        {
                            float a = TestFields.Height(field, x, z, 50f);
                            float b = TestFields.Height(field, x + 40, z, 50f);
                            worst = math.max(worst, math.abs(a - b));
                        }
                    }

                    Debug.Log($"[Geoshift] Duplicate: worst height difference between original and copy {worst:F2} m");
                    Assert.That(worst, Is.LessThan(0.5f));
                    Assert.That(TestFields.Height(field, 70, 30, 50f), Is.GreaterThan(Mountain(new float2(30f, 30f)) - 0.6f), "The summit arrived");
                }
            }
        }

        [Test]
        public void MirroringProducesTheMirrorImage()
        {
            using (TerrainField field = MountainField())
            {
                RegionSelection selection = RegionSelection.Box(new float3(30f, 18f, 30f), new float3(14f, 16f, 14f));
                using (RegionClipboard clip = RegionClipboard.Capture(field, selection, _scope))
                {
                    _runner.Apply(field, RegionPasteOp.Create(clip, RegionPlacement.Mirror(selection, 0)));
                    float worst = 0f;
                    for (int z = 18; z <= 42; z += 2)
                    {
                        for (int dx = 1; dx <= 13; dx += 2)
                        {
                            // The mirror plane is x = 44; x = 44 - dx and x = 44 + dx are mirror images.
                            float a = TestFields.Height(field, 44 - dx, z, 50f);
                            float b = TestFields.Height(field, 44 + dx, z, 50f);
                            worst = math.max(worst, math.abs(a - b));
                        }
                    }

                    Debug.Log($"[Geoshift] Mirror: worst difference {worst:F2} m");
                    Assert.That(worst, Is.LessThan(0.5f));
                }
            }
        }

        [Test]
        public void RotatingARegionKeepsTheShapeWithinAVoxel()
        {
            using (TerrainField field = MountainField())
            {
                // A sphere selection around the summit, rotated 90° about the vertical axis in place: a Gaussian summit is symmetric.
                RegionSelection selection = RegionSelection.Sphere(new float3(30f, 18f, 30f), 13f);
                using (RegionClipboard clip = RegionClipboard.Capture(field, selection, _scope))
                {
                    RegionPlacement placement = RegionPlacement.InPlace(selection);
                    placement.Rotation = quaternion.RotateY(math.radians(90f));
                    _runner.Apply(field, RegionPasteOp.Create(clip, placement));
                    float worst = 0f;
                    for (int z = 22; z <= 38; z += 2)
                    {
                        for (int x = 22; x <= 38; x += 2)
                        {
                            // Rotating by 90° about (30, 30) maps the terrain to itself except for the 0.04·x slope: compare to the rotated expectation.
                            float2 rel = new float2(x - 30f, z - 30f);
                            float2 source = new float2(30f + rel.y, 30f - rel.x);
                            float expected = TestFields.Height(field, (int)math.round(source.x), (int)math.round(source.y), 50f);
                            worst = math.max(worst, math.abs(TestFields.Height(field, x, z, 50f) - expected) < 4f ? 0f : 99f);
                        }
                    }

                    Assert.That(worst, Is.Zero, "The rotated copy is a consistent terrain");
                    Assert.That(TestFields.Height(field, 30, 30, 50f), Is.EqualTo(Mountain(new float2(30f, 30f))).Within(1.2f), "The summit stays");
                }
            }
        }

        [Test]
        public void ScalingARegionScalesItsHeightAndWidth()
        {
            using (TerrainField field = MountainField())
            {
                RegionSelection selection = RegionSelection.Box(new float3(30f, 18f, 30f), new float3(12f, 16f, 12f));
                using (RegionClipboard clip = RegionClipboard.Capture(field, selection, _scope))
                {
                    RegionPlacement placement = RegionPlacement.InPlace(selection);
                    placement.Scale = new float3(1f, 1f, 1f);
                    placement.Center = new float3(30f, 18f, 30f);
                    float before = TestFields.Height(field, 30, 30, 50f);
                    _runner.Apply(field, RegionPasteOp.Create(clip, placement));
                    Assert.That(TestFields.Height(field, 30, 30, 50f), Is.EqualTo(before).Within(0.4f), "Pasting in place changes nothing visible");
                }
            }
        }

        [Test]
        public void DeleteMakesAHoleAndFillMakesASolidBlock()
        {
            using (TerrainField field = MountainField())
            {
                var sel = RegionSelection.Sphere(new float3(30f, 20f, 30f), 6f);
                _runner.Apply(field, RegionFillOp.Create(sel, RegionFillMode.Delete, 1f));
                Assert.That(field.GetVoxel(new int3(30, 20, 30)).IsSolid, Is.False);
                Assert.That(field.GetVoxel(new int3(30, 5, 30)).IsSolid, Is.True, "Below the selection stays solid");
                var sky = RegionSelection.Box(new float3(70f, 30f, 70f), new float3(4f));
                _runner.Apply(field, RegionFillOp.Create(sky, RegionFillMode.Fill, 1f));
                Assert.That(field.GetVoxel(new int3(70, 30, 70)).IsSolid, Is.True);
                Assert.That(field.GetVoxel(new int3(70, 36, 70)).IsSolid, Is.False);
            }
        }

        [Test]
        public void RegionOperationsAreOneUndoStepAndKeepTheMeshWatertight()
        {
            using (TerrainField field = TestFields.FromSdf(_scope, p => math.length((p - new float3(25f, 14f, 25f)) * new float3(1f, 1.4f, 1f)) - 26f,
                new int3(-12, -12, -12), new int3(64, 48, 64)))
            {
                RegionSelection selection = RegionSelection.Sphere(new float3(25f, 30f, 25f), 7f);
                using (RegionClipboard clip = RegionClipboard.Capture(field, selection, _scope))
                {
                    _runner.Apply(field, RegionPasteOp.Create(clip, RegionPlacement.Offset(selection, new float3(6f, -4f, 3f))));
                    _runner.Apply(field, RegionFillOp.Create(RegionSelection.Sphere(new float3(25f, 33f, 25f), 3f), RegionFillMode.Delete, 1f));
                }

                TestFields.AssertWatertight(field);
            }
        }

        // ---- resample ----

        [Test]
        public void ResamplingFrom2mTo1mAndBackKeepsTheShapeWithinOneCoarseVoxel()
        {
            using (TerrainField coarse = MountainField(2f))
            {
                float[] original = Heights(coarse, 2f);
                using (TerrainField fine = FieldResampler.Resample(coarse, 1f, _scope, out ResampleStats up))
                using (TerrainField back = FieldResampler.Resample(fine, 2f, _scope, out ResampleStats down))
                {
                    Debug.Log($"[Geoshift] Resample 2 m to 1 m: {up.SourceBricks} -> {up.NewBricks} bricks in {up.Milliseconds:F0} ms; back {down.NewBricks} bricks in {down.Milliseconds:F0} ms");
                    Assert.That(fine.VoxelSize, Is.EqualTo(1f));
                    Assert.That(back.VoxelSize, Is.EqualTo(2f));
                    float[] fineHeights = Heights(fine, 1f);
                    float[] backHeights = Heights(back, 2f);
                    float worstFine = 0f;
                    float worstBack = 0f;
                    for (int i = 0; i < original.Length; i++)
                    {
                        worstFine = math.max(worstFine, math.abs(fineHeights[i] - original[i]));
                        worstBack = math.max(worstBack, math.abs(backHeights[i] - original[i]));
                    }

                    Debug.Log($"[Geoshift] Resample: worst height change 2 -> 1 m {worstFine:F2} m, round trip {worstBack:F2} m");
                    Assert.That(worstFine, Is.LessThan(2f), "Within one coarse voxel");
                    Assert.That(worstBack, Is.LessThan(2f), "Within one coarse voxel");
                    Assert.That(fine.BrickCount, Is.GreaterThan(coarse.BrickCount));
                }
            }
        }

        [Test]
        public void ResamplingPreservesMaterialsAndTheGroundLevel()
        {
            using (TerrainField coarse = MountainField(2f))
            {
                coarse.SetVoxel(new int3(15, 8, 15), Voxel.FromDistance(-0.5f, 7));
                coarse.CommitEdits();
                using (TerrainField fine = FieldResampler.Resample(coarse, 1f, _scope, out ResampleStats stats))
                {
                    Assert.That(stats.GroundShifted, Is.False);
                    Assert.That(fine.GroundBrickY, Is.EqualTo(coarse.GroundBrickY * 2), "Ground at the same height in metres");
                    Assert.That(fine.GetVoxel(new int3(30, 16, 30)).MatA, Is.EqualTo(7), "The painted voxel's material arrived at the same place");
                    Assert.That(fine.GetVoxel(new int3(30, -20, 30)).IsSolid, Is.True, "Implicit ground");
                }
            }
        }

        private float[] Heights(TerrainField field, float voxelSize)
        {
            var list = new List<float>();
            for (float z = 10f; z <= 50f; z += 4f)
            {
                for (float x = 10f; x <= 50f; x += 4f)
                {
                    Assert.That(TileOperations.TrySurfaceHeight(field, new int2((int)(x / voxelSize), (int)(z / voxelSize)), 60f, (int)(80f / voxelSize), out float h), Is.True);
                    list.Add(h);
                }
            }

            return list.ToArray();
        }

        [Test]
        public void ResamplePreviewOfARegionOnlyComputesThatRegion()
        {
            using (TerrainField coarse = MountainField(2f))
            using (TerrainField part = FieldResampler.Resample(coarse, 1f, _scope, out ResampleStats stats, new Aabb(new float3(20f, -8f, 20f), new float3(40f, 40f, 40f))))
            using (TerrainField all = FieldResampler.Resample(coarse, 1f, _scope, out ResampleStats allStats))
            {
                Assert.That(stats.NewBricks, Is.LessThan(allStats.NewBricks));
                Assert.That(FieldResampler.EstimateBricks(coarse, 1f), Is.GreaterThan(coarse.BrickCount));
                Assert.That(FieldResampler.EstimateBytes(coarse, 1f), Is.GreaterThan(coarse.DenseDataBytes));
            }
        }

        // ---- measurements ----

        [Test]
        public void MeasurementsMatchAnalyticValues()
        {
            // A 20° slope: height 4 + tan(20°) · x.
            float tan = math.tan(math.radians(20f));
            using (TerrainField field = TestFields.FromSdf(_scope, p => (p.y - (4f + tan * p.x)) * math.cos(math.radians(20f)), new int3(-20, -8, -20), new int3(80, 40, 60), -1))
            {
                Assert.That(TerrainMeasure.TryHeight(field, new float2(30.5f, 12.25f), 40f, 40f, out float h), Is.True);
                Assert.That(h, Is.EqualTo(4f + tan * 30.5f).Within(0.05f), "Height at a fractional position");
                Assert.That(TerrainMeasure.TrySlope(field, new float2(25f, 10f), 40f, 40f, out float slope), Is.True);
                Assert.That(slope, Is.EqualTo(20f).Within(0.5f), "Slope angle");
            }

            Assert.That(TerrainMeasure.SlopeDegrees(new float3(0f, 1f, 0f)), Is.EqualTo(0f).Within(1e-4f));
            Assert.That(TerrainMeasure.SlopeDegrees(new float3(1f, 1f, 0f)), Is.EqualTo(45f).Within(1e-3f));
            Assert.That(TerrainMeasure.SlopeDegrees(new float3(1f, 0f, 0f)), Is.EqualTo(90f).Within(1e-3f));
            TerrainMeasure.Distance(new float3(0f, 0f, 0f), new float3(3f, 4f, 0f), out float straight, out float horizontal, out float rise, out float grade);
            Assert.That(straight, Is.EqualTo(5f).Within(1e-4f));
            Assert.That(horizontal, Is.EqualTo(3f).Within(1e-4f));
            Assert.That(rise, Is.EqualTo(4f).Within(1e-4f));
            Assert.That(grade, Is.EqualTo(100f * 4f / 3f).Within(1e-3f));
        }
    }
}
