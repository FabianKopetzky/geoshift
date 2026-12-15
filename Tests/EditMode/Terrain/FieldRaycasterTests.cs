using System;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Tests
{
    public class FieldRaycasterTests
    {
        private NativeScope _scope;
        private FieldRaycaster _raycaster;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("FieldRaycasterTests");
            _raycaster = new FieldRaycaster(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _raycaster.Dispose();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        [TestCase(1f)]
        [TestCase(0.5f)]
        [TestCase(2f)]
        public void HitsMatchAnAnalyticSphereWithinOneVoxel(float voxelSize)
        {
            var center = new float3(3.3f, 2.7f, -1.2f);
            const float radius = 20f;
            var field = new TerrainField(_scope, voxelSize);
            var source = new SphereFieldSource { Center = center, Radius = radius, Material = 1 };
            FieldGenerator.Generate(field, source, source.BrickBounds(voxelSize, field.BrickSize));
            try
            {
                var rng = new Rng(1234u, 1);
                int hits = 0;
                int misses = 0;
                for (int i = 0; i < 300; i++)
                {
                    float3 origin = center + rng.NextDirection() * 60f;
                    float3 target = center + rng.NextInsideUnitSphere() * 28f;
                    float3 dir = math.normalize(target - origin);

                    // Analytic ray-sphere intersection.
                    float3 oc = origin - center;
                    float b = math.dot(oc, dir);
                    float closest = math.length(oc - b * dir);
                    bool found = _raycaster.Raycast(field, origin, dir, 1000f, out FieldHit hit);
                    if (closest < radius - 1.5f * voxelSize)
                    {
                        float tEnter = -b - math.sqrt(radius * radius - closest * closest);
                        Assert.That(found, Is.True, $"Ray {i} should hit");
                        Assert.That(hit.Distance, Is.EqualTo(tEnter).Within(voxelSize), $"Ray {i} distance");
                        Assert.That(math.distance(hit.Position, origin + dir * hit.Distance), Is.LessThan(1e-3f));
                        float3 analyticNormal = math.normalize(origin + dir * tEnter - center);
                        Assert.That(math.dot(hit.Normal, analyticNormal), Is.GreaterThan(0.97f), $"Ray {i} normal");
                        hits++;
                    }
                    else if (closest > radius + 1.5f * voxelSize)
                    {
                        Assert.That(found, Is.False, $"Ray {i} should miss");
                        misses++;
                    }
                }

                Assert.That(hits, Is.GreaterThan(100));
                Assert.That(misses, Is.GreaterThan(20));
            }
            finally
            {
                field.Dispose();
            }
        }

        [Test]
        public void FindsTheWallsAndCeilingOfACave()
        {
            // Solid ground below y = 0 with a spherical cave of radius 8 centred 16 m down.
            var cave = new float3(0f, -16f, 0f);
            TerrainField field = FieldFromSdf(p => math.max(p.y, -(math.distance(p, cave) - 8f)), new int3(-24, -40, -24), new int3(24, 8, 24), -5);
            try
            {
                // From the cave centre: every direction hits the cave wall about 8 m away.
                var rng = new Rng(77u, 2);
                for (int i = 0; i < 50; i++)
                {
                    float3 dir = rng.NextDirection();
                    Assert.That(_raycaster.Raycast(field, cave, dir, 100f, out FieldHit hit), Is.True);
                    Assert.That(hit.Distance, Is.EqualTo(8f).Within(1f));
                    Assert.That(math.dot(hit.Normal, -dir), Is.GreaterThan(0.9f), "Normal points into the cave");
                }

                // From the sky looking down: the ground, not the cave below it.
                Assert.That(_raycaster.Raycast(field, new float3(0.3f, 30f, 0.2f), new float3(0f, -1f, 0f), 100f, out FieldHit ground), Is.True);
                Assert.That(ground.Position.y, Is.EqualTo(0f).Within(0.5f));
                Assert.That(ground.Normal.y, Is.GreaterThan(0.95f));

                // Starting inside the rock under the cave: march out into the cave, then hit its ceiling.
                Assert.That(_raycaster.Raycast(field, new float3(0.2f, -30f, 0.1f), new float3(0f, 1f, 0f), 100f, out FieldHit ceiling), Is.True);
                Assert.That(ceiling.Position.y, Is.EqualTo(-8f).Within(1f));
                Assert.That(ceiling.Normal.y, Is.LessThan(-0.9f));
            }
            finally
            {
                field.Dispose();
            }
        }

        [Test]
        public void HitsTheUndersideOfAnOverhang()
        {
            // Ground plus a shelf from y = 8 to 12.
            TerrainField field = FieldFromSdf(p => math.min(p.y, BoxSdf(p - new float3(0f, 10f, 0f), new float3(12f, 2f, 12f))),
                new int3(-24, -16, -24), new int3(24, 24, 24), -2);
            try
            {
                Assert.That(_raycaster.Raycast(field, new float3(0.4f, 3f, 0.3f), new float3(0f, 1f, 0f), 100f, out FieldHit under), Is.True);
                Assert.That(under.Position.y, Is.EqualTo(8f).Within(1f));
                Assert.That(under.Normal.y, Is.LessThan(-0.9f));

                // A ray under the shelf passes it and lands on the ground beyond.
                Assert.That(_raycaster.Raycast(field, new float3(-20f, 4f, 0.3f), math.normalize(new float3(1f, -0.12f, 0f)), 100f, out FieldHit beyond), Is.True);
                Assert.That(beyond.Position.y, Is.EqualTo(0f).Within(0.5f));
                Assert.That(beyond.Position.x, Is.GreaterThan(10f));
            }
            finally
            {
                field.Dispose();
            }
        }

        [Test]
        public void ColumnsOutsideTheExtentAreIgnored()
        {
            const int tileBricks = 4;
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 256, -1);
            TileOperations.FillFlat(field, new int2(0, 0), tileBricks, 4.3f, 1);
            TileOperations.FillFlat(field, new int2(1, 0), tileBricks, 4.3f, 1);
            TileExtent extent = TileExtent.Create(tileBricks, Allocator.Persistent);
            extent.Tiles.Add(new int2(0, 0));
            try
            {
                var down = new float3(0f, -1f, 0f);
                Assert.That(_raycaster.Raycast(field, new float3(16f, 50f, 16f), down, 200f, extent, out FieldHit inside), Is.True);
                Assert.That(inside.Position.y, Is.EqualTo(4.3f).Within(0.05f));
                Assert.That(_raycaster.Raycast(field, new float3(48f, 50f, 16f), down, 200f, extent, out _), Is.False, "Outside the extent");
                Assert.That(_raycaster.Raycast(field, new float3(48f, 50f, 16f), down, 200f, out _), Is.True, "Whole field");

                // From outside into the extent: the hit is where the ray meets the ground inside.
                float3 dir = math.normalize(new float3(-1f, -0.2f, 0f));
                Assert.That(_raycaster.Raycast(field, new float3(48f, 10f, 16f), dir, 200f, extent, out FieldHit entering), Is.True);
                Assert.That(entering.Position.x, Is.EqualTo(19.5f).Within(0.5f));
            }
            finally
            {
                extent.Dispose();
                field.Dispose();
            }
        }

        [Test]
        public void EmptyFieldsAndShortRaysMiss()
        {
            var empty = new TerrainField(_scope);
            var field = new TerrainField(_scope);
            var source = new SphereFieldSource { Center = float3.zero, Radius = 10f, Material = 1 };
            FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
            try
            {
                Assert.That(_raycaster.Raycast(empty, new float3(0f, 0f, -50f), new float3(0f, 0f, 1f), 100f, out _), Is.False);
                Assert.That(_raycaster.Raycast(field, new float3(0f, 0f, -50f), new float3(0f, 0f, 1f), 30f, out _), Is.False, "Max distance");
                Assert.That(_raycaster.Raycast(field, new float3(0f, 0f, -50f), new float3(0f, 0f, 1f), 45f, out FieldHit hit), Is.True);
                Assert.That(hit.Distance, Is.EqualTo(40f).Within(1f));
                Assert.That(_raycaster.Raycast(field, new float3(0f, 0f, -50f), new float3(0f, 0f, -1f), 100f, out _), Is.False, "Pointing away");
                Assert.That(_raycaster.Raycast(field, new float3(0f, 0f, -50f), float3.zero, 100f, out _), Is.False, "Zero direction");
            }
            finally
            {
                empty.Dispose();
                field.Dispose();
            }
        }

        [Test]
        public void ManagedAndBurstResultsAgree()
        {
            var field = new TerrainField(_scope);
            var source = new SphereFieldSource { Center = new float3(1f, 2f, 3f), Radius = 12f, Material = 1 };
            FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
            try
            {
                var rng = new Rng(9u, 4);
                for (int i = 0; i < 20; i++)
                {
                    float3 origin = rng.NextDirection() * 40f;
                    float3 dir = math.normalize(rng.NextInsideUnitSphere() * 8f - origin);
                    bool burst = _raycaster.Raycast(field, origin, dir, 100f, out FieldHit a);
                    bool managed = FieldRaycast.Cast(field.Snapshot, field.DenseBrickBounds, default, 1, false, origin, dir, 100f, out FieldHit b);
                    Assert.That(burst, Is.EqualTo(managed));
                    if (burst)
                    {
                        Assert.That(math.distance(a.Position, b.Position), Is.LessThan(1e-3f));
                    }
                }
            }
            finally
            {
                field.Dispose();
            }
        }

        [Test]
        public void RaycastOnSyntheticTerrainIsFast()
        {
            // A 512 m slice of the benchmark terrain (the full 4 × 4 km measurement is Editor/Benchmarks/RaycastBenchmark).
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(20261207u, 256f, 4, Allocator.Persistent);
            source.SolidGround = true;
            source.GroundY = -8f;
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1 << 14, source.GroundBrickY(1f, FieldConstants.BrickSize), SyntheticTerrainSource.RockMaterial);
            try
            {
                FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                var rng = new Rng(5u, 5);
                const int rays = 400;
                var origins = new float3[rays];
                var directions = new float3[rays];
                for (int i = 0; i < rays; i++)
                {
                    float2 xz = rng.NextFloat2() * 400f - 200f;
                    origins[i] = new float3(xz.x, source.Height(xz) + rng.NextFloat(2f, 120f), xz.y);
                    float pitch = math.radians(rng.NextFloat(-60f, -3f));
                    float yaw = rng.NextFloat(0f, 2f * math.PI);
                    directions[i] = new float3(math.cos(pitch) * math.sin(yaw), math.sin(pitch), math.cos(pitch) * math.cos(yaw));
                }

                _raycaster.Raycast(field, origins[0], directions[0], 4000f, out _); // compile
                int hits = 0;
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < rays; i++)
                {
                    hits += _raycaster.Raycast(field, origins[i], directions[i], 4000f, out _) ? 1 : 0;
                }

                double ms = sw.Elapsed.TotalMilliseconds / rays;
                UnityEngine.Debug.Log($"[Geoshift] Raycast on 512 m synthetic terrain: {ms:F4} ms per ray, {hits}/{rays} hits");
                Assert.That(hits, Is.GreaterThan(rays / 2));
                Assert.That(ms, Is.LessThan(0.2), "T-08 gate: under 0.2 ms per raycast");
            }
            finally
            {
                field.Dispose();
                source.Dispose();
            }
        }

        private static float BoxSdf(float3 p, float3 half)
        {
            float3 q = math.abs(p) - half;
            return math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f);
        }

        private TerrainField FieldFromSdf(Func<float3, float> sdf, int3 minVoxel, int3 maxVoxel, int groundBrickY)
        {
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1024, groundBrickY, 1);
            for (int z = minVoxel.z; z < maxVoxel.z; z++)
            {
                for (int y = minVoxel.y; y < maxVoxel.y; y++)
                {
                    for (int x = minVoxel.x; x < maxVoxel.x; x++)
                    {
                        var v = new int3(x, y, z);
                        Voxel value = Voxel.FromDistance(sdf(v), 1);
                        if (!value.Equals(field.DefaultValue(v >> field.BrickShift)))
                        {
                            field.SetVoxel(v, value);
                        }
                    }
                }
            }

            field.CommitEdits();
            return field;
        }
    }
}
