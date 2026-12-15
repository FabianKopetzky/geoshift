using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Tests
{
    public class FieldOpTests
    {
        private const int TileBricks = 4; // 32 m tiles
        private NativeScope _scope;
        private FieldOpRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("FieldOpTests");
            _runner = new FieldOpRunner(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.Dispose();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        private TerrainField Flat(float height, byte material = 1, int tilesX = 1)
        {
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1024, -1, material);
            for (int t = 0; t < tilesX; t++)
            {
                TileOperations.FillFlat(field, new int2(t, 0), TileBricks, height, material);
            }

            return field;
        }

        private FieldOpResult Apply(TerrainField field, BrushOp op, FieldOpSettings? settings = null)
        {
            FieldOpResult r = _runner.Apply(field, op, default, settings ?? FieldOpSettings.Default);
            Assert.That(r.NonFiniteCount, Is.Zero);
            return r;
        }

        [Test]
        public void SmoothCombinationsMatchTheHardOnesFarApart()
        {
            Assert.That(SdfCombine.SmoothMin(1f, 3f, 1f), Is.EqualTo(1f));
            Assert.That(SdfCombine.SmoothMin(1f, 1.2f, 0f), Is.EqualTo(1f));
            Assert.That(SdfCombine.SmoothMin(1f, 1.2f, 1f), Is.LessThan(1f));
            Assert.That(SdfCombine.SmoothMax(1f, 1.2f, 1f), Is.GreaterThan(1.2f));
            Assert.That(SdfCombine.SmoothDifference(-1f, -2f, 0f), Is.EqualTo(2f), "Removing a solid makes air");
            for (float a = -2f; a <= 2f; a += 0.25f)
            {
                for (float b = -2f; b <= 2f; b += 0.25f)
                {
                    Assert.That(SdfCombine.SmoothUnion(a, b, 0.7f), Is.LessThanOrEqualTo(math.min(a, b)));
                }
            }
        }

        [Test]
        public void RaiseLiftsGroundUnderTheBrushOnly()
        {
            TerrainField field = Flat(4.3f);
            try
            {
                var shape = TestFields.Brush(new float3(16f, 4.3f, 16f), 6f);
                BrushOp op = BrushOp.Create(shape, BrushOpMode.Raise, 1f, 1f, 0f);
                FieldOpResult r = default;
                for (int i = 0; i < 5; i++)
                {
                    r = Apply(field, op);
                }

                Assert.That(r.BricksWritten, Is.GreaterThan(0));
                float centre = TestFields.Height(field, 16, 16);
                Assert.That(centre, Is.InRange(4.3f + 4f * op.StepVoxels, 4.3f + 6f * op.StepVoxels), "Five dabs of about one step");
                Assert.That(TestFields.Height(field, 16, 19), Is.GreaterThan(4.4f).And.LessThan(centre));
                Assert.That(TestFields.Height(field, 16, 24), Is.EqualTo(4.3f).Within(0.01f), "Outside the brush");
                Assert.That(TestFields.Height(field, 3, 3), Is.EqualTo(4.3f).Within(0.01f));
            }
            finally
            {
                field.Dispose();
            }
        }

        [Test]
        public void LowerAndCraterRemoveTerrain()
        {
            TerrainField field = Flat(8.5f);
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    Apply(field, BrushOp.Create(TestFields.Brush(new float3(10f, 8.5f, 10f), 5f), BrushOpMode.Lower, 1f, 1f));
                }

                Assert.That(TestFields.Height(field, 10, 10), Is.LessThan(8.5f - 1f));

                for (int i = 0; i < 4; i++)
                {
                    Apply(field, BrushOp.Create(TestFields.Brush(new float3(22f, 8.5f, 20f), 6f, crater: true), BrushOpMode.Raise, 1f, 1f));
                }

                Assert.That(TestFields.Height(field, 22, 20), Is.LessThan(8.3f), "Crater centre goes down");
                Assert.That(TestFields.Height(field, 22, 25), Is.GreaterThan(8.6f), "Crater rim goes up");
            }
            finally
            {
                field.Dispose();
            }
        }

        [Test]
        public void AveragedNormalPushesWallsSidewaysWorldUpDoesNot()
        {
            // Solid for x < 0.5: a vertical wall facing +X.
            TerrainField field = TestFields.FromSdf(_scope, p => p.x - 0.5f, new int3(-16, -16, -16), new int3(16, 16, 16));
            try
            {
                var shape = TestFields.Brush(new float3(0.5f, 0f, 0f), 5f);
                for (int i = 0; i < 3; i++)
                {
                    Apply(field, BrushOp.Create(shape, BrushOpMode.Raise, 1f, 1f, 0f, PushDirection.WorldUp));
                }

                Assert.That(field.GetVoxel(new int3(1, 0, 0)).DistanceVoxels, Is.EqualTo(0.5f).Within(0.05f), "World up leaves a wall alone");

                for (int i = 0; i < 3; i++)
                {
                    Apply(field, BrushOp.Create(shape, BrushOpMode.Raise, 1f, 1f, 0f, PushDirection.AveragedNormal));
                }

                Assert.That(field.GetVoxel(new int3(1, 0, 0)).IsSolid, Is.True, "The wall grew towards +X");
                Assert.That(field.GetVoxel(new int3(1, 0, 8)).DistanceVoxels, Is.EqualTo(0.5f).Within(0.05f), "Outside the brush");
            }
            finally
            {
                field.Dispose();
            }
        }

        /// <summary>Solid volume in voxels, with a linear partial cell at the surface.</summary>
        private static float Volume(TerrainField field, int extent)
        {
            float count = 0f;
            for (int z = -extent; z <= extent; z++)
            {
                for (int y = -extent; y <= extent; y++)
                {
                    for (int x = -extent; x <= extent; x++)
                    {
                        count += math.saturate(0.5f - field.GetVoxel(new int3(x, y, z)).DistanceVoxels);
                    }
                }
            }

            return count;
        }

        [Test]
        public void SmoothShrinksBumpsUnlessVolumeIsPreserved()
        {
            float Cube(float3 p) => math.cmax(math.abs(p)) - 6.3f;
            TerrainField plain = TestFields.FromSdf(_scope, Cube, new int3(-16), new int3(16));
            TerrainField preserved = TestFields.FromSdf(_scope, Cube, new int3(-16), new int3(16));
            try
            {
                float before = Volume(plain, 12);
                for (int i = 0; i < 12; i++)
                {
                    var shape = TestFields.Brush(float3.zero, 12f);
                    Apply(plain, BrushOp.Create(shape, BrushOpMode.Smooth, 1f, 1f, 0f, PushDirection.AveragedNormal, false));
                    Apply(preserved, BrushOp.Create(shape, BrushOpMode.Smooth, 1f, 1f, 0f, PushDirection.AveragedNormal, true));
                }

                float shrunk = before - Volume(plain, 12);
                float kept = before - Volume(preserved, 12);
                UnityEngine.Debug.Log($"[Geoshift] Smooth volume: before {before:F0}, plain lost {shrunk:F0}, preserving lost {kept:F0}");
                Assert.That(shrunk, Is.GreaterThan(before / 50f), "Plain smoothing rounds the cube off");
                Assert.That(math.abs(kept), Is.LessThan(shrunk / 2), "Volume preserving smoothing keeps most of it");

                // Corners are rounded in both.
                Assert.That(plain.GetVoxel(new int3(6, 6, 6)).IsSolid, Is.False);
                Assert.That(preserved.GetVoxel(new int3(6, 6, 6)).IsSolid, Is.False);
                TestFields.AssertWatertight(preserved);
            }
            finally
            {
                plain.Dispose();
                preserved.Dispose();
            }
        }

        [Test]
        public void NewSolidInheritsTheSurfaceMaterialOrTheOverride()
        {
            TerrainField field = Flat(4.3f, 2);
            try
            {
                var shape = TestFields.Brush(new float3(16f, 4.3f, 16f), 6f);
                for (int i = 0; i < 4; i++)
                {
                    Apply(field, BrushOp.Create(shape, BrushOpMode.Raise, 1f, 1f));
                }

                for (int y = 5; y < 8; y++)
                {
                    Voxel v = field.GetVoxel(new int3(16, y, 16));
                    if (v.IsSolid)
                    {
                        Assert.That(v.MatA, Is.EqualTo(2), "Raised rock stays rock");
                    }
                }

                var forced = new FieldOpSettings { MaterialOverride = 7 };
                var other = TestFields.Brush(new float3(8f, 4.3f, 8f), 5f);
                for (int i = 0; i < 4; i++)
                {
                    Apply(field, BrushOp.Create(other, BrushOpMode.Raise, 1f, 1f), forced);
                }

                Assert.That(field.GetVoxel(new int3(8, 5, 8)).IsSolid, Is.True);
                Assert.That(field.GetVoxel(new int3(8, 5, 8)).MatA, Is.EqualTo(7), "Active material override");
                Assert.That(field.GetVoxel(new int3(8, 3, 8)).MatA, Is.EqualTo(2), "Existing solid keeps its material");
            }
            finally
            {
                field.Dispose();
            }
        }

        [Test]
        public void EditsStayInsideTheExtent()
        {
            TerrainField field = Flat(4.3f, 1, 2);
            TileExtent extent = TileExtent.Create(TileBricks, Allocator.Persistent);
            extent.Tiles.Add(new int2(0, 0));
            try
            {
                var shape = TestFields.Brush(new float3(32f, 4.3f, 16f), 8f);
                for (int i = 0; i < 4; i++)
                {
                    _runner.Apply(field, BrushOp.Create(shape, BrushOpMode.Raise, 1f, 1f), extent, FieldOpSettings.Default);
                }

                Assert.That(TestFields.Height(field, 30, 16), Is.GreaterThan(5f), "Inside the extent");
                Assert.That(TestFields.Height(field, 33, 16), Is.EqualTo(4.3f).Within(0.01f), "Tile (1, 0) is outside");
            }
            finally
            {
                extent.Dispose();
                field.Dispose();
            }
        }

        [Test]
        public void RenormalisationKeepsDistancesTrueAfterLargeRaises()
        {
            TerrainField field = Flat(4.3f);
            try
            {
                var shape = TestFields.Brush(new float3(16f, 4.3f, 16f), 12f, BrushShapeKind.Cylinder);
                shape.SetConstantFalloff(1f);
                for (int i = 0; i < 6; i++)
                {
                    Apply(field, BrushOp.Create(shape, BrushOpMode.Raise, 1f, 1f, 0f, PushDirection.WorldUp));
                }

                float h = TestFields.Height(field, 16, 16);
                Assert.That(h, Is.EqualTo(4.3f + 6f * 0.96f).Within(0.3f));
                for (int y = (int)math.floor(h) - 1; y <= (int)math.ceil(h) + 1; y++)
                {
                    Assert.That(field.GetVoxel(new int3(16, y, 16)).DistanceVoxels, Is.EqualTo(math.clamp(y - h, -2f, 2f)).Within(0.15f), $"Distance at y = {y}");
                }

                Assert.That(field.GetVoxel(new int3(16, (int)h + 4, 16)).DistanceVoxels, Is.EqualTo(2f), "Far air stays saturated");
            }
            finally
            {
                field.Dispose();
            }
        }

        [Test]
        public void FuzzedOpsStayFiniteAndWatertight()
        {
            TerrainField field = TestFields.FromSdf(_scope, p => math.length(p) - 10f, new int3(-16), new int3(16), FieldConstants.NoGround, 2);
            try
            {
                var rng = new Rng(20261208u, 9);
                for (int i = 0; i < 1000; i++)
                {
                    var kind = (BrushShapeKind)rng.NextInt(0, 3);
                    float radius = rng.NextFloat(1.5f, 8f);
                    BrushShape shape = TestFields.Brush(rng.NextInsideUnitSphere() * 14f, radius, kind, rng.NextFloat() < 0.15f);
                    shape.Rotation = quaternion.Euler(rng.NextFloat3() * 6f);
                    shape.Extents = radius * rng.NextFloat3(new float3(0.4f), new float3(1.2f));
                    var op = BrushOp.Create(shape, (BrushOpMode)rng.NextInt(0, 3), rng.NextFloat(), 1f, rng.NextFloat(),
                        (PushDirection)rng.NextInt(0, 2), rng.NextBool());
                    FieldOpResult r = _runner.Apply(field, op);
                    Assert.That(r.NonFiniteCount, Is.Zero, $"Op {i}");
                }

                TestFields.AssertWatertight(field);
            }
            finally
            {
                field.Dispose();
            }
        }
    }
}
