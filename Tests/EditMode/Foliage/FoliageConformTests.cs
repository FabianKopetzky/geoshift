using System;
using System.Collections.Generic;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-26: terrain following (FO-13): random sculpting, caves, undo with the sculpt stroke, speed, toggles.</summary>
    public class FoliageConformTests
    {
        private NativeScope _scope;
        private FoliageConformer _conformer;
        private FieldOpRunner _runner;
        private readonly List<UnityEngine.Object> _destroy = new List<UnityEngine.Object>();
        private readonly List<IDisposable> _dispose = new List<IDisposable>();

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("T26Test");
            _conformer = new FoliageConformer();
            _runner = new FieldOpRunner(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _dispose.Count - 1; i >= 0; i--)
            {
                _dispose[i].Dispose();
            }

            _dispose.Clear();
            _conformer.Dispose();
            _runner.Dispose();
            foreach (UnityEngine.Object o in _destroy)
            {
                if (o != null)
                {
                    UnityEngine.Object.DestroyImmediate(o);
                }
            }

            _destroy.Clear();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak: " + _scope.Report());
            _scope.Dispose();
        }

        [Test]
        public void TwoHundredRandomSculptsKeepEveryInstanceOnTheSurface()
        {
            TerrainField field = Hills(80);
            FoliageType[] types = Types(2);
            types[1].Variation.AlignToNormal = 0f; // upright type: turns only as far as its alignment
            FoliageGrid grid = Grid(types);
            var rng = new Unity.Mathematics.Random(26u);
            Scatter(field, grid, 50000, 76f, ref rng, 2);
            Assert.That(grid.Count, Is.EqualTo(50000));

            // The editor path: each op is a recorded stroke; its StrokeRecorded bounds drive the conformer.
            var undo = new FieldUndoStack(field);
            _dispose.Add(undo);
            var total = new FoliageConformStats();
            undo.StrokeRecorded += (bounds, name) =>
            {
                _conformer.Conform(field, grid, bounds);
                FoliageConformStats s = _conformer.LastStats;
                total.Checked += s.Checked;
                total.Moved += s.Moved;
                total.Removed += s.Removed;
                total.Milliseconds += s.Milliseconds;
            };

            var sampler = new FieldSampler(field.Snapshot);
            for (int op = 0; op < 200; op++)
            {
                float2 xz = rng.NextFloat2(-60f, 60f);
                float3 at = new float3(xz.x, SurfaceY(ref sampler, xz), xz.y);
                undo.BeginRecording();
                if (op % 10 == 9)
                {
                    // A cave bite into the surface.
                    var shape = new CaveShapeSettings { Blend = 0.5f, Seed = (uint)op };
                    _runner.Apply(field, EllipsoidOp.Create(at - new float3(0f, 2f, 0f), rng.NextFloat3(3f, 7f), quaternion.identity, shape, CaveOpMode.Subtract, 1f), undo);
                }
                else
                {
                    var mode = (BrushOpMode)rng.NextInt(0, 3);
                    _runner.Apply(field, BrushOp.Create(Soft(at, rng.NextFloat(3f, 10f)), mode, rng.NextFloat(0.3f, 1f), field.VoxelSize), undo);
                }

                undo.EndRecording("Sculpt " + op);
                sampler = new FieldSampler(field.Snapshot);
            }

            Debug.Log($"T-26 random sculpting: 200 ops, {total.Checked} checks, {total.Moved} moved, {total.Removed} removed, {total.Milliseconds:0.0} ms in total; {grid.Count} instances left");
            Assert.That(total.Moved, Is.GreaterThan(1000), "the ops moved the surface under many instances");
            float worst = 0f;
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    float d = sampler.SampleWorld(tile.GetPosition(i));
                    worst = math.max(worst, math.abs(d));
                    Assert.That(math.abs(d), Is.LessThanOrEqualTo(0.25f * field.VoxelSize), $"instance {tile[i].Seed:X8} at {tile.GetPosition(i)}: {d:0.000} m off the surface");
                }
            }

            Debug.Log($"T-26 worst distance to the surface: {worst:0.0000} m (limit {0.25f * field.VoxelSize} m)");
        }

        [Test]
        public void CarvingACaveThroughAGrassHillsideLeavesNoFloatingGrassAndUndoesWithTheStroke()
        {
            TerrainField field = Hills(48);
            FoliageType[] types = Types(1);
            FoliageGrid grid = Grid(types);
            var rng = new Unity.Mathematics.Random(7u);
            Scatter(field, grid, 12000, 44f, ref rng, 1);

            var fieldUndo = new FieldUndoStack(field);
            var foliageUndo = new FoliageUndoStack(grid);
            _dispose.Add(fieldUndo);
            _dispose.Add(foliageUndo);
            fieldUndo.StrokeRecorded += (bounds, name) =>
            {
                // As FoliageConformService does: the conformance joins the stroke's undo group.
                foliageUndo.BeginRecording();
                _conformer.Conform(field, grid, bounds, foliageUndo.BeforeTileWrite);
                foliageUndo.EndRecording(name, true);
            };

            string foliageBefore = Snapshot(grid);
            string fieldBefore = FieldHash(field);
            var sampler = new FieldSampler(field.Snapshot);
            var nodes = new[] { new float3(-40f, 0f, 3f), new float3(-10f, 0f, -2f), new float3(15f, 0f, 4f), new float3(40f, 0f, 0f) };
            for (int i = 0; i < nodes.Length; i++)
            {
                nodes[i].y = SurfaceY(ref sampler, nodes[i].xz) - 1.5f; // just under the grass: the tunnel breaks the surface
            }

            fieldUndo.BeginRecording();
            _runner.Apply(field, CapsuleSweepOp.Create(nodes, new[] { 4f, 4f, 4f, 4f }, new CaveShapeSettings { Blend = 0.5f, Seed = 3u }, CaveOpMode.Subtract, 1f), fieldUndo);
            Assert.That(fieldUndo.EndRecording("Carve Cave"), Is.True);
            FoliageConformStats stats = _conformer.LastStats;
            Debug.Log($"T-26 cave: {stats}");
            Assert.That(stats.Moved + stats.Removed, Is.GreaterThan(100), "the cave opened the hillside under the grass");

            sampler = new FieldSampler(field.Snapshot);
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    Assert.That(math.abs(sampler.SampleWorld(tile.GetPosition(i))), Is.LessThanOrEqualTo(0.25f), "no floating or buried grass");
                }
            }

            string foliageAfter = Snapshot(grid);
            string fieldAfter = FieldHash(field);
            Undo.PerformUndo();
            fieldUndo.Synchronize();
            foliageUndo.Synchronize();
            Assert.That(FieldHash(field), Is.EqualTo(fieldBefore), "one undo restores the terrain");
            Assert.That(Snapshot(grid), Is.EqualTo(foliageBefore), "and the foliage");
            Undo.PerformRedo();
            fieldUndo.Synchronize();
            foliageUndo.Synchronize();
            Assert.That(FieldHash(field), Is.EqualTo(fieldAfter), "redo: terrain");
            Assert.That(Snapshot(grid), Is.EqualTo(foliageAfter), "redo: foliage");
        }

        [Test]
        public void TenThousandAffectedInstancesConformWithinTwentyMilliseconds()
        {
            TerrainField before = Flat(0.3f);
            TerrainField after = Flat(-0.4f);
            FoliageType[] types = Types(1);
            FoliageGrid grid = Grid(types);
            var rng = new Unity.Mathematics.Random(99u);
            Scatter(before, grid, 10000, 45f, ref rng, 1);

            // Warm-up on another grid: the first run includes the (synchronous) Burst compile.
            FoliageGrid warm = Grid(types);
            Scatter(before, warm, 200, 10f, ref rng, 1);
            _conformer.Conform(after, warm, new Aabb(new float3(-50f, -5f, -50f), new float3(50f, 5f, 50f)));

            var clock = Stopwatch.StartNew();
            int changed = _conformer.Conform(after, grid, new Aabb(new float3(-50f, -5f, -50f), new float3(50f, 5f, 50f)));
            double ms = clock.Elapsed.TotalMilliseconds;
            Debug.Log($"T-26 speed: {changed} of 10,000 instances conformed in {ms:0.00} ms ({_conformer.LastStats})");
            Assert.That(changed, Is.EqualTo(10000));
            Assert.That(ms, Is.LessThan(20.0), "10,000 affected instances conform within 20 ms");
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    Assert.That(tile.GetPosition(i).y, Is.EqualTo(-0.4f).Within(0.02f), "snapped down along the normal");
                }
            }
        }

        [Test]
        public void RepaintedGroundRefreshesTheMaterialAndKeepsTheInstances()
        {
            TerrainField grass = Flat(0.3f, 1);
            TerrainField rock = Flat(0.3f, 4);
            FoliageType[] types = Types(1);
            types[0].AllowedMaterials = 1u << 1; // grass only: repainting must still not remove it (product owner)
            FoliageGrid grid = Grid(types);
            var rng = new Unity.Mathematics.Random(5u);
            Scatter(grass, grid, 500, 20f, ref rng, 1);
            Assert.That(First(grid).GroundMaterial, Is.EqualTo(1));

            _conformer.Conform(rock, grid, new Aabb(new float3(-30f, -5f, -30f), new float3(30f, 5f, 30f)));
            Assert.That(grid.Count, Is.EqualTo(500), "nothing removed");
            Assert.That(_conformer.LastStats.Moved, Is.Zero, "nothing moved");
            Assert.That(First(grid).GroundMaterial, Is.EqualTo(4), "ground material refreshed");
        }

        [Test]
        public void TypesThatDoNotFollowTheTerrainStayAndHopelessInstancesAreRemoved()
        {
            TerrainField before = Flat(0.3f);
            TerrainField deep = Flat(-9.7f); // 10 m lower: beyond the snap distance and the search radius
            FoliageType[] types = Types(2);
            types[1].FollowTerrain = false;
            FoliageGrid grid = Grid(types);
            var rng = new Unity.Mathematics.Random(11u);
            Scatter(before, grid, 2000, 20f, ref rng, 2);
            int fixedType = Count(grid, 1);

            _conformer.Conform(deep, grid, new Aabb(new float3(-30f, -15f, -30f), new float3(30f, 5f, 30f)));
            Assert.That(Count(grid, 0), Is.Zero, "no surface near: removed");
            Assert.That(Count(grid, 1), Is.EqualTo(fixedType), "FollowTerrain off: left where it was");
            Assert.That(_conformer.LastStats.Removed, Is.EqualTo(2000 - fixedType));

            // Within the search radius but off the attachment line: the nearest surface is found.
            FoliageGrid tilted = Grid(types);
            tilted.Add(new float3(0f, 2.5f, 0f), 0, 0, quaternion.identity, new float3(1f), math.normalize(new float3(1f, 0.05f, 0f)), 1u);
            _conformer.Conform(before, tilted, new Aabb(new float3(-5f, -5f, -5f), new float3(5f, 5f, 5f)));
            Assert.That(tilted.Count, Is.EqualTo(1));
            FoliageTile tile = tilted.GetTile(tilted.WorldToTile(float3.zero));
            Assert.That(tile.GetPosition(0).y, Is.EqualTo(0.3f).Within(0.02f), "snapped onto the ground below");
            Assert.That(tile[0].GetNormal().y, Is.GreaterThan(0.99f), "with the ground's normal");
        }

        // Rolling hills on 1 m voxels: x and z in [-half, half).
        private TerrainField Hills(int half)
        {
            TerrainField field = TestFields.FromSdf(_scope, p => (p.y - Height(p.xz)) * 0.8f, new int3(-half - 2, -9, -half - 2), new int3(half + 2, 22, half + 2), -1);
            _dispose.Add(field);
            return field;
        }

        private static float Height(float2 xz) => 6f + 4f * math.sin(xz.x / 17f) * math.cos(xz.y / 13f) + 1.5f * math.sin((xz.x + xz.y) / 7f);

        private TerrainField Flat(float height, byte material = 1)
        {
            TerrainField field = TestFields.FromSdf(_scope, p => p.y - height, new int3(-52, -17, -52), new int3(52, 6, 52), -2, material);
            _dispose.Add(field);
            return field;
        }

        private FoliageGrid Grid(FoliageType[] types)
        {
            var grid = new FoliageGrid(_scope, 128f, new FoliageTypeTable(types));
            _dispose.Add(grid);
            return grid;
        }

        private FoliageType[] Types(int count)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _destroy.Add(cube);
            var types = new FoliageType[count];
            for (int i = 0; i < count; i++)
            {
                types[i] = ScriptableObject.CreateInstance<FoliageType>();
                _destroy.Add(types[i]);
                types[i].name = "T26 Type " + i;
                types[i].AddVariant(cube);
                types[i].SlopeRange = new Vector2(0f, 180f);
                types[i].Variation = TransformVariation.Default;
                types[i].Variation.AlignToNormal = 1f;
            }

            return types;
        }

        // Instances exactly on the surface at random XZ, cycling through `typeCount` types.
        private static void Scatter(TerrainField field, FoliageGrid grid, int count, float extent, ref Unity.Mathematics.Random rng, int typeCount)
        {
            var sampler = new FieldSampler(field.Snapshot);
            for (int i = 0; i < count; i++)
            {
                float2 xz = rng.NextFloat2(-extent, extent);
                var p = new float3(xz.x, SurfaceY(ref sampler, xz), xz.y);
                float3 n = sampler.SampleNormalWorld(p);
                grid.Add(p, i % typeCount, 0, quaternion.RotateY(rng.NextFloat(6.28f)), new float3(1f), n, (uint)i * 2654435761u + 1u,
                    sampler.GetVoxel((int3)math.floor(p - n * 0.5f)).MatA);
            }
        }

        // The topmost surface at xz, by bisection from 30 m above.
        private static float SurfaceY(ref FieldSampler sampler, float2 xz)
        {
            float lo = -12f, hi = 30f;
            for (float y = hi; y > lo; y -= 0.5f)
            {
                if (sampler.SampleWorld(new float3(xz.x, y, xz.y)) <= 0f)
                {
                    lo = y;
                    hi = y + 0.5f;
                    break;
                }
            }

            for (int i = 0; i < 24; i++)
            {
                float m = (lo + hi) * 0.5f;
                if (sampler.SampleWorld(new float3(xz.x, m, xz.y)) <= 0f)
                {
                    lo = m;
                }
                else
                {
                    hi = m;
                }
            }

            return (lo + hi) * 0.5f;
        }

        private static BrushShape Soft(float3 centre, float radius)
        {
            var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = centre, Rotation = quaternion.identity, Extents = radius };
            var falloff = new float[BrushShape.FalloffResolution];
            for (int i = 0; i < falloff.Length; i++)
            {
                falloff[i] = 1f - (float)i / (falloff.Length - 1);
            }

            shape.SetFalloff(falloff);
            return shape;
        }

        private static FoliageInstance First(FoliageGrid grid)
        {
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                if (tile.Count > 0)
                {
                    return tile[0];
                }
            }

            throw new InvalidOperationException("empty grid");
        }

        private static int Count(FoliageGrid grid, int type)
        {
            int n = 0;
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    n += tile[i].TypeId == type ? 1 : 0;
                }
            }

            return n;
        }

        private static string FieldHash(TerrainField field)
        {
            var sampler = new FieldSampler(field.Snapshot);
            uint h = 17u;
            for (int z = -50; z < 50; z++)
            {
                for (int y = -9; y < 22; y++)
                {
                    for (int x = -50; x < 50; x++)
                    {
                        h = Hash.Combine(h, (uint)sampler.GetVoxel(new int3(x, y, z)).GetHashCode());
                    }
                }
            }

            return h.ToString("X8");
        }

        private static string Snapshot(FoliageGrid grid)
        {
            var sb = new System.Text.StringBuilder();
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                sb.Append(t).Append(':').Append(tile.BaseHeight).Append(':');
                for (int i = 0; i < tile.Count; i++)
                {
                    FoliageInstance f = tile[i];
                    sb.Append(f.Seed).Append(',').Append(f.QuantizedPosition).Append(',').Append(f.Rotation).Append(',').Append(f.PackedNormal).Append(';');
                }

                sb.Append('\n');
            }

            return sb.ToString();
        }
    }
}
