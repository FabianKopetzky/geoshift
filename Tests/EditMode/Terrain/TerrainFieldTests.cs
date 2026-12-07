using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Tests
{
    public class TerrainFieldTests
    {
        private NativeScope _scope;
        private TerrainField _field;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("TerrainFieldTests");
            _field = new TerrainField(_scope, 1f);
        }

        [TearDown]
        public void TearDown()
        {
            _field.Dispose();
            _scope.AssertNoLeaks();
            _scope.Dispose();
        }

        private static Voxel V(float distance, byte material = 1) => Voxel.FromDistance(distance, material);

        [Test]
        public void VoxelIsSixBytesAndQuantizes()
        {
            Assert.That(Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<Voxel>(), Is.EqualTo(6));
            Assert.That(V(0.5f).DistanceVoxels, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(V(10f).DistanceVoxels, Is.EqualTo(FieldConstants.MaxDistance).Within(1e-4f));
            Assert.That(V(-10f).DistanceVoxels, Is.EqualTo(-FieldConstants.MaxDistance).Within(1e-4f));
            Assert.That(V(10f, 7), Is.EqualTo(FieldConstants.Air), "Saturated air is canonical air.");
            Assert.That(V(-10f, 7).MatA, Is.EqualTo(7), "Saturated solid keeps its material.");
        }

        [Test]
        public void GetSetAcrossBrickBordersInAllOctants()
        {
            int s = _field.BrickSize;
            int[] offsets = { -s - 1, -s, -1, 0, 1, s - 1, s, 2 * s };
            var expected = new System.Collections.Generic.Dictionary<int3, Voxel>();
            byte material = 1;
            foreach (int x in offsets)
            {
                foreach (int y in offsets)
                {
                    foreach (int z in offsets)
                    {
                        var p = new int3(x, y, z);
                        Voxel v = new Voxel((short)(-100 - material), material, (byte)(material + 1), 128, 3);
                        _field.SetVoxel(p, v);
                        expected[p] = v;
                        material = (byte)(material % 250 + 1);
                    }
                }
            }

            _field.CommitEdits();
            foreach (var pair in expected)
            {
                Assert.That(_field.GetVoxel(pair.Key), Is.EqualTo(pair.Value), "At " + pair.Key);
            }

            // Neighbours that were never written stay air.
            Assert.That(_field.GetVoxel(new int3(-s - 2, 0, 0)), Is.EqualTo(FieldConstants.Air));
            Assert.That(_field.GetVoxel(new int3(2, 3, 4)), Is.EqualTo(FieldConstants.Air));

            // All eight octants created bricks with negative and positive coordinates.
            Assert.That(_field.GetBrickState(new int3(-1, -1, -1)), Is.EqualTo(BrickState.Dense));
            Assert.That(_field.GetBrickState(new int3(-2, 1, -2)), Is.EqualTo(BrickState.Dense));
            Assert.That(_field.GetBrickState(new int3(2, 2, 2)), Is.EqualTo(BrickState.Dense));
        }

        [Test]
        public void UniformCollapseAndExpansion()
        {
            int s = _field.BrickSize;
            var brick = new int3(-1, 2, 0);
            int3 origin = brick * s;
            Voxel solid = FieldConstants.Solid(5);

            for (int z = 0; z < s; z++)
            {
                for (int y = 0; y < s; y++)
                {
                    for (int x = 0; x < s; x++)
                    {
                        _field.SetVoxel(origin + new int3(x, y, z), solid);
                    }
                }
            }

            Assert.That(_field.GetBrickState(brick), Is.EqualTo(BrickState.Dense));
            _field.CommitEdits();
            Assert.That(_field.GetBrickState(brick), Is.EqualTo(BrickState.Uniform), "Fully solid brick collapses.");
            Assert.That(_field.DenseBrickCount, Is.EqualTo(0));

            // Writing one different voxel expands it again and keeps the rest.
            _field.SetVoxel(origin + new int3(3, 4, 5), V(0.25f));
            Assert.That(_field.GetBrickState(brick), Is.EqualTo(BrickState.Dense));
            Assert.That(_field.GetVoxel(origin + new int3(3, 4, 5)).DistanceVoxels, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(_field.GetVoxel(origin), Is.EqualTo(solid));

            // Back to all air: the brick disappears.
            var air = new NativeArray<Voxel>(_field.BrickVolume, Allocator.Temp);
            for (int i = 0; i < air.Length; i++)
            {
                air[i] = FieldConstants.Air;
            }

            _field.WriteBrick(brick, air);
            air.Dispose();
            Assert.That(_field.GetBrickState(brick), Is.EqualTo(BrickState.Absent));
            Assert.That(_field.BrickCount, Is.EqualTo(0));
        }

        [Test]
        public void WritingAirIntoEmptySpaceCreatesNothing()
        {
            _field.SetVoxel(new int3(100, -100, 5), FieldConstants.Air);
            _field.SetBrickUniform(new int3(1, 1, 1), FieldConstants.Air);
            Assert.That(_field.BrickCount, Is.EqualTo(0));
        }

        [Test]
        public void ReadWriteBrickRoundTrip()
        {
            var data = new NativeArray<Voxel>(_field.BrickVolume * 2, Allocator.Temp);
            var rng = new Rng(9);
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = new Voxel((short)rng.NextInt(-30000, 30000), (byte)rng.NextInt(0, 255), 0, 0, 0);
            }

            _field.WriteBrick(new int3(3, -4, 5), data, _field.BrickVolume);
            var back = new NativeArray<Voxel>(_field.BrickVolume, Allocator.Temp);
            _field.ReadBrick(new int3(3, -4, 5), back);
            for (int i = 0; i < back.Length; i++)
            {
                Assert.That(back[i], Is.EqualTo(data[_field.BrickVolume + i]));
            }

            Assert.Throws<ArgumentOutOfRangeException>(() => _field.ReadBrick(int3.zero, back, 1));
            data.Dispose();
            back.Dispose();
        }

        [Test]
        public void GradientAndDistanceMatchAnalyticSphere()
        {
            // Centered near the origin so the surface crosses bricks in all octants.
            var sphere = new SphereFieldSource { Center = new float3(0.3f, -0.4f, 0.2f), Radius = 12f, Material = 2 };
            FieldGenerator.Generate(_field, sphere, sphere.BrickBounds(_field.VoxelSize, _field.BrickSize));

            var sampler = new FieldSampler(_field.Snapshot);
            var rng = new Rng(4);
            float maxDistanceError = 0f;
            float minDot = 1f;
            for (int i = 0; i < 2000; i++)
            {
                float3 n = rng.NextDirection();
                // Near the surface, where meshing and picking evaluate normals. Farther out the one-voxel stencil
                // reaches the saturated edge of the ±2 voxel band and the gradient degrades by design.
                float t = rng.NextFloat(-0.5f, 0.5f);
                float3 p = sphere.Center + n * (sphere.Radius + t);
                maxDistanceError = math.max(maxDistanceError, math.abs(sampler.Sample(p) - t));
                minDot = math.min(minDot, math.dot(math.normalize(sampler.SampleGradient(p)), n));
            }

            Assert.That(maxDistanceError, Is.LessThan(0.05f), "Trilinear distance vs analytic sphere (voxels).");
            Assert.That(math.degrees(math.acos(math.min(minDot, 1f))), Is.LessThan(2f), "Gradient direction error (degrees).");
            Assert.That(_field.GetVoxel(int3.zero).IsSolid);
            Assert.That(_field.GetVoxel(new int3(0, 20, 0)).IsSolid, Is.False);
        }

        [Test]
        public void BoundsTrackDenseBricks()
        {
            Assert.That(_field.DenseBrickBounds.IsValid, Is.False);
            _field.SetVoxel(new int3(-40, 0, 0), V(0.5f));
            _field.SetVoxel(new int3(40, 20, -5), V(0.5f));
            _field.SetBrickUniform(new int3(100, 100, 100), FieldConstants.Solid(1)); // uniform: not part of bounds
            int s = _field.BrickSize;
            Assert.That(_field.DenseBrickBounds, Is.EqualTo(new IntAabb(CoordMath.VoxelToBrick(new int3(-40, 0, -5), s), CoordMath.VoxelToBrick(new int3(40, 20, 0), s))));

            _field.RemoveBrick(CoordMath.VoxelToBrick(new int3(40, 20, -5), s));
            Assert.That(_field.DenseBrickBounds, Is.EqualTo(new IntAabb(CoordMath.VoxelToBrick(new int3(-40, 0, 0), s), CoordMath.VoxelToBrick(new int3(-40, 0, 0), s))));
        }

        [Test]
        public void ContentHashIsOrderIndependentAndContentSensitive()
        {
            using (var otherScope = new NativeScope("Other"))
            {
                var other = new TerrainField(otherScope, 1f);
                try
                {
                    var rng = new Rng(1);
                    var coords = new int3[300];
                    for (int i = 0; i < coords.Length; i++)
                    {
                        coords[i] = new int3(rng.NextInt(-50, 50), rng.NextInt(-50, 50), rng.NextInt(-50, 50));
                    }

                    for (int i = 0; i < coords.Length; i++)
                    {
                        _field.SetVoxel(coords[i], V(-0.5f, (byte)(i % 7)));
                    }

                    for (int i = coords.Length - 1; i >= 0; i--)
                    {
                        // Reverse order; later writes to the same voxel must win in both fields.
                        if (Array.IndexOf(coords, coords[i], i + 1) < 0)
                        {
                            other.SetVoxel(coords[i], V(-0.5f, (byte)(Array.LastIndexOf(coords, coords[i]) % 7)));
                        }
                    }

                    _field.CommitEdits();
                    other.CommitEdits();
                    Assert.That(other.ComputeContentHash(), Is.EqualTo(_field.ComputeContentHash()));

                    other.SetVoxel(coords[0], V(0.25f));
                    other.CommitEdits();
                    Assert.That(other.ComputeContentHash(), Is.Not.EqualTo(_field.ComputeContentHash()));
                }
                finally
                {
                    other.Dispose();
                }
            }
        }

        [Test]
        public void DirtyChannelsReceiveChangesIndependently()
        {
            DirtyChannel remesh = _field.Dirty.CreateChannel("Remesh");
            DirtyChannel save = _field.Dirty.CreateChannel("Save");
            _field.SetVoxel(new int3(1, 1, 1), V(0.1f));
            _field.SetVoxel(new int3(-1, 1, 1), V(0.1f));
            Assert.That(remesh.Count, Is.EqualTo(0), "Nothing is delivered before a flush.");
            _field.CommitEdits();
            Assert.That(remesh.Count, Is.EqualTo(2));
            Assert.That(save.Count, Is.EqualTo(2));

            var drained = new NativeList<int3>(Allocator.Temp);
            remesh.Drain(drained);
            Assert.That(drained.Length, Is.EqualTo(2));
            Assert.That(remesh.Count, Is.EqualTo(0));
            Assert.That(save.Count, Is.EqualTo(2), "Draining one channel leaves the others untouched.");
            Assert.That(_field.Dirty.Revision, Is.EqualTo(1));
            drained.Dispose();
            save.Dispose();
            remesh.Dispose();
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct ReadJob : IJob
        {
            public FieldSnapshot Snapshot;
            [ReadOnly] public NativeArray<int3> Points;
            public NativeArray<Voxel> Results;

            public void Execute()
            {
                var sampler = new FieldSampler(Snapshot);
                for (int i = 0; i < Points.Length; i++)
                {
                    Results[i] = sampler.GetVoxel(Points[i]);
                }
            }
        }

        [Test]
        public void SnapshotReadsMatchInBurstJob()
        {
            var sphere = new SphereFieldSource { Center = float3.zero, Radius = 20f, Material = 4 };
            FieldGenerator.Generate(_field, sphere, sphere.BrickBounds(_field.VoxelSize, _field.BrickSize));
            var points = new NativeArray<int3>(5000, Allocator.TempJob);
            var results = new NativeArray<Voxel>(points.Length, Allocator.TempJob);
            var rng = new Rng(8);
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = new int3(rng.NextInt(-30, 30), rng.NextInt(-30, 30), rng.NextInt(-30, 30));
            }

            new ReadJob { Snapshot = _field.Snapshot, Points = points, Results = results }.Run();
            for (int i = 0; i < points.Length; i++)
            {
                Assert.That(results[i], Is.EqualTo(_field.GetVoxel(points[i])));
            }

            points.Dispose();
            results.Dispose();
        }

        [Test]
        public void SyntheticTerrainIsDeterministicAndPlausible()
        {
            using (var scopeB = new NativeScope("B"))
            {
                SyntheticTerrainSource source = SyntheticTerrainSource.Create(3, 256f, 4, Allocator.Persistent);
                var fieldA = new TerrainField(_scope, 2f);
                var fieldB = new TerrainField(scopeB, 2f);
                try
                {
                    IntAabb bounds = source.BrickBounds(2f, fieldA.BrickSize);
                    FieldGenerationStats stats = FieldGenerator.Generate(fieldA, source, bounds);
                    FieldGenerator.Generate(fieldB, source, bounds);
                    Assert.That(fieldA.ComputeContentHash(), Is.EqualTo(fieldB.ComputeContentHash()));
                    Assert.That(stats.DenseBricks, Is.GreaterThan(0));
                    Assert.That(stats.SolidBricks, Is.GreaterThan(0));

                    var sampler = new FieldSampler(fieldA.Snapshot);
                    var rng = new Rng(2);
                    for (int i = 0; i < 500; i++)
                    {
                        float2 xz = rng.NextFloat2() * 400f - 200f;
                        if (NearCave(source, xz))
                        {
                            continue; // caves may open to the surface as entrances
                        }

                        float h = source.Height(xz);
                        Assert.That(sampler.SampleWorld(new float3(xz.x, h + 8f, xz.y)), Is.GreaterThan(0f), "Air above ground");
                        Assert.That(sampler.SampleWorld(new float3(xz.x, h + 0.5f, xz.y)), Is.GreaterThan(-0.6f).And.LessThan(1.0f), "Surface near height");
                    }
                }
                finally
                {
                    fieldA.Dispose();
                    fieldB.Dispose();
                    source.Dispose();
                }

                scopeB.AssertNoLeaks();
            }
        }

        private static bool NearCave(SyntheticTerrainSource source, float2 xz)
        {
            foreach (float4 cave in source.Caves)
            {
                if (math.distance(cave.xz, xz) < cave.w + 6f)
                {
                    return true;
                }
            }

            return false;
        }

        [Test]
        public void SyntheticWorldMemoryExtrapolatesBelowBudget()
        {
            // 1 × 1 km sample of the benchmark world at the 1 m target resolution (half flat, half hills) with the
            // implicit solid ground, extrapolated to 4 × 4 km (TR-02, DECISIONS.md T02-1).
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(20261207u, 500f, 3, Allocator.Persistent);
            source.SolidGround = true;
            source.GroundY = -8f;
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1 << 14,
                source.GroundBrickY(1f, FieldConstants.BrickSize), SyntheticTerrainSource.RockMaterial);
            try
            {
                FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                long extrapolated = field.EstimateMemoryBytes() * 16;
                Assert.That(extrapolated, Is.LessThan(1024L * 1024 * 1024), "Extrapolated bytes: " + extrapolated);
            }
            finally
            {
                field.Dispose();
                source.Dispose();
            }
        }

        [Test]
        public void AbsentSpaceBelowGroundLevelIsSolid()
        {
            using (var scope = new NativeScope("Ground"))
            {
                var field = new TerrainField(scope, 1f, FieldConstants.BrickShift, 64, groundBrickY: 0, groundMaterial: 4);
                try
                {
                    int s = field.BrickSize;
                    Assert.That(field.GetVoxel(new int3(5, -1, -7)), Is.EqualTo(FieldConstants.Solid(4)));
                    Assert.That(field.GetVoxel(new int3(5, 0, -7)), Is.EqualTo(FieldConstants.Air));
                    var sampler = new FieldSampler(field.Snapshot);
                    Assert.That(sampler.GetVoxel(new int3(-100, -3 * s, 9)).IsSolid);

                    // Writing the default creates nothing; carving air below ground creates a brick.
                    field.SetVoxel(new int3(1, -2, 1), FieldConstants.Solid(4));
                    field.SetBrickUniform(new int3(3, -1, 3), FieldConstants.Solid(4));
                    Assert.That(field.BrickCount, Is.EqualTo(0));
                    field.SetVoxel(new int3(1, -2, 1), FieldConstants.Air);
                    Assert.That(field.GetVoxel(new int3(1, -2, 1)), Is.EqualTo(FieldConstants.Air));
                    Assert.That(field.GetVoxel(new int3(2, -2, 1)), Is.EqualTo(FieldConstants.Solid(4)), "The rest of the brick stays ground.");

                    // Filling the hole again collapses the brick back to the default and removes it.
                    field.SetVoxel(new int3(1, -2, 1), FieldConstants.Solid(4));
                    field.CommitEdits();
                    Assert.That(field.BrickCount, Is.EqualTo(0));

                    // A whole air brick below ground is stored; a whole ground brick above ground is stored.
                    field.SetBrickUniform(new int3(0, -1, 0), FieldConstants.Air);
                    field.SetBrickUniform(new int3(0, 2, 0), FieldConstants.Solid(4));
                    Assert.That(field.GetBrickState(new int3(0, -1, 0)), Is.EqualTo(BrickState.Uniform));
                    Assert.That(field.GetBrickState(new int3(0, 2, 0)), Is.EqualTo(BrickState.Uniform));
                }
                finally
                {
                    field.Dispose();
                }

                scope.AssertNoLeaks();
            }
        }

        [Test]
        public void MaterialChannelMovesBetweenUniformPaletteAndRaw()
        {
            int s = _field.BrickSize;
            var brick = new int3(2, -3, 1);
            int3 origin = brick * s;
            Voxel solid = FieldConstants.Solid(1);
            _field.SetBrickUniform(brick, solid);

            // One different material: palette with two entries, distance stays uniform.
            _field.SetVoxel(origin, FieldConstants.Solid(2));
            Assert.That(_field.GetMaterialEncoding(brick), Is.EqualTo(MaterialEncoding.Palette));
            Assert.That(_field.DistanceBlockCount, Is.EqualTo(0));

            // Twenty materials: more than the palette holds, so the channel becomes raw.
            for (int i = 0; i < 20; i++)
            {
                _field.SetVoxel(origin + new int3(i % s, i / s, 1), new Voxel(-500, (byte)(10 + i), 3, (byte)i, 0));
            }

            Assert.That(_field.GetMaterialEncoding(brick), Is.EqualTo(MaterialEncoding.Raw));
            for (int i = 0; i < 20; i++)
            {
                Assert.That(_field.GetVoxel(origin + new int3(i % s, i / s, 1)), Is.EqualTo(new Voxel(-500, (byte)(10 + i), 3, (byte)i, 0)));
            }

            Assert.That(_field.GetVoxel(origin), Is.EqualTo(FieldConstants.Solid(2)));
            Assert.That(_field.GetVoxel(origin + new int3(s - 1, s - 1, s - 1)), Is.EqualTo(solid));

            // Overwrite most of them again: commit re-encodes raw as palette, and finally as uniform.
            for (int i = 0; i < 20; i++)
            {
                _field.SetVoxel(origin + new int3(i % s, i / s, 1), i < 3 ? FieldConstants.Solid(7) : solid);
            }

            _field.CommitEdits();
            Assert.That(_field.GetMaterialEncoding(brick), Is.EqualTo(MaterialEncoding.Palette));
            Assert.That(_field.RawBlockCount, Is.EqualTo(0));

            _field.SetVoxel(origin, solid);
            for (int i = 0; i < 3; i++)
            {
                _field.SetVoxel(origin + new int3(i, 0, 1), solid);
            }

            _field.CommitEdits();
            Assert.That(_field.GetBrickState(brick), Is.EqualTo(BrickState.Uniform));
            Assert.That(_field.PaletteBlockCount, Is.EqualTo(0));
            Assert.That(_field.GetVoxel(origin), Is.EqualTo(solid));
        }

        [Test]
        public void FullPaletteIsCompactedBeforeGoingRaw()
        {
            int s = _field.BrickSize;
            var brick = new int3(0, 0, 0);
            Voxel solid = FieldConstants.Solid(1);
            _field.SetBrickUniform(brick, solid);

            // Write 15 new materials to one voxel in turn: only two values are ever in use.
            for (int m = 2; m < 40; m++)
            {
                _field.SetVoxel(new int3(3, 3, 3), FieldConstants.Solid((byte)m));
            }

            Assert.That(_field.GetMaterialEncoding(brick), Is.EqualTo(MaterialEncoding.Palette), "Unused entries are reclaimed.");
            Assert.That(_field.GetVoxel(new int3(3, 3, 3)), Is.EqualTo(FieldConstants.Solid(39)));
            Assert.That(_field.GetVoxel(new int3(s - 1, 0, 0)), Is.EqualTo(solid));
        }
    }
}
