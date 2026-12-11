using System;
using System.Collections.Generic;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Streaming.Instancing;
using LowPolyWorldbuilder.Terrain.Fields;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-25: foliage painting (density top-up, any surface, filters), the other foliage tools, undo and speed.</summary>
    public class FoliagePaintTests
    {
        private NativeScope _scope;
        private FoliagePainter _painter;
        private readonly List<UnityEngine.Object> _destroy = new List<UnityEngine.Object>();
        private readonly List<IDisposable> _dispose = new List<IDisposable>();

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("T25Test");
            _painter = new FoliagePainter { WorldSeed = 0xC0FFEEu };
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _dispose.Count - 1; i >= 0; i--)
            {
                _dispose[i].Dispose();
            }

            _dispose.Clear();
            _painter.Dispose();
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
        public void StrokeAtTwoSpeedsAndThreePassesGivesTheTargetDensity()
        {
            TerrainField field = Flat(50, 0.3f);
            FoliageType[] types = Types(1);
            types[0].Density = 3f;
            int[] counts = new int[2];
            for (int speed = 0; speed < 2; speed++)
            {
                FoliageGrid grid = Grid(types);
                var perPass = new List<int>();
                for (int pass = 0; pass < 3; pass++)
                {
                    // Slow: a mouse event every 0.1 m. Fast: every 7 m.
                    perPass.Add(Stroke(field, grid, types[0], new float3(-20f, 0.3f, 0f), new float3(20f, 0.3f, 0f), speed == 0 ? 0.1f : 7f, 4f, hard: true));
                }

                Assert.That(perPass[0], Is.GreaterThan(0));
                Assert.That(perPass[1], Is.Zero, "second pass adds nothing");
                Assert.That(perPass[2], Is.Zero, "third pass adds nothing");
                counts[speed] = CountIn(grid, new float3(-15f, -5f, -2f), new float3(15f, 5f, 2f), -1);
            }

            float target = 3f * 30f * 4f;
            Debug.Log($"T-25 stroke density: slow {counts[0]}, fast {counts[1]}, target {target} (x3 passes each)");
            Assert.That(counts[0], Is.EqualTo(counts[1]), "the result does not depend on mouse speed");
            Assert.That(counts[0], Is.InRange(target * 0.9f, target * 1.1f), "within ±10 % of the target density");
        }

        [Test]
        public void DensityHoldsOnFloorsWallsAndCeilings()
        {
            var centre = new float3(0f, 0f, 0f);
            TerrainField field = TestFields.FromSdf(_scope, p => math.length(p - centre) - 10f, new int3(-14), new int3(14));
            _dispose.Add(field);
            FoliageType[] types = Types(1);
            types[0].Density = 2f;
            types[0].SlopeRange = new Vector2(0f, 180f);
            FoliageGrid grid = Grid(types);
            BrushShape brush = Hard(centre, 13f);
            int added = _painter.Paint(field, grid, brush, 1f, new[] { FoliageBrushType.Of(types[0], 0) });
            float target = 2f * 4f * math.PI * 100f;
            int up = 0, down = 0, side = 0;
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    float3 n = math.normalize(tile.GetPosition(i) - centre);
                    Assert.That(math.length(tile.GetPosition(i) - centre), Is.EqualTo(10f).Within(0.15f), "on the surface");
                    Assert.That(math.dot(tile[i].GetNormal(), n), Is.GreaterThan(0.97f), "stored normal");
                    if (n.y > 0.5f)
                    {
                        up++;
                    }
                    else if (n.y < -0.5f)
                    {
                        down++;
                    }
                    else
                    {
                        side++;
                    }
                }
            }

            Debug.Log($"T-25 sphere: {added} instances (target {target:F0}); up {up}, down {down}, side {side}");
            Assert.That(added, Is.InRange(target * 0.9f, target * 1.1f), "density per surface area at any orientation");

            // Caps above and below 30° latitude each hold a quarter of the sphere's area; the band between holds half.
            Assert.That(up, Is.InRange(added * 0.25f * 0.88f, added * 0.25f * 1.12f));
            Assert.That(down, Is.InRange(added * 0.25f * 0.88f, added * 0.25f * 1.12f));
            Assert.That(_painter.Paint(field, grid, brush, 1f, new[] { FoliageBrushType.Of(types[0], 0) }), Is.Zero, "a second dab adds nothing");
        }

        [Test]
        public void GrassHangsFromACaveCeilingWhenAligned()
        {
            // Rock up to y = 20 with a hollow 24 × 8 × 24 m chamber: floor at y = 4, ceiling at y = 12.
            TerrainField field = TestFields.FromSdf(_scope, p =>
            {
                float3 q = math.abs(p - new float3(0f, 8f, 0f)) - new float3(12f, 4f, 12f);
                float box = math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f);
                return math.max(p.y - 20f, -box);
            }, new int3(-16, -2, -16), new int3(16, 24, 16), -1);
            _dispose.Add(field);
            FoliageType[] types = Types(1);
            types[0].Density = 4f;
            FoliageGrid grid = Grid(types);
            BrushShape brush = Hard(new float3(0f, 12f, 0f), 3f);

            types[0].SlopeRange = new Vector2(0f, 45f);
            Assert.That(_painter.Paint(field, grid, brush, 1f, new[] { FoliageBrushType.Of(types[0], 0) }), Is.Zero, "the slope filter keeps floor-only grass off the ceiling");

            types[0].SlopeRange = new Vector2(0f, 180f);
            FoliageBrushType aligned = FoliageBrushType.Of(types[0], 0);
            aligned.AlignToSurface = 1f;
            int added = _painter.Paint(field, grid, brush, 1f, new[] { aligned });
            Assert.That(added, Is.GreaterThan(50));
            FoliageTile tile = grid.GetTile(new int2(0, 0)) ?? grid.GetTile(new int2(-1, -1));
            int checkedCount = 0;
            foreach (int2 t in grid.SortedTiles())
            {
                tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    Assert.That(tile.GetPosition(i).y, Is.EqualTo(12f).Within(0.2f), "on the ceiling");
                    Assert.That(tile[i].GetNormal().y, Is.LessThan(-0.95f), "ceiling normal");
                    float3 up = math.mul(tile[i].GetRotation(), new float3(0f, 1f, 0f));
                    Assert.That(up.y, Is.LessThan(-0.95f), "grass grows downwards at 100 % alignment");
                    checkedCount++;
                }
            }

            Debug.Log($"T-25 cave ceiling: {checkedCount} grass instances hang from the ceiling (density 4/m², brush r 3 m).");
        }

        [Test]
        public void FiltersAltitudeAndMaterial()
        {
            TerrainField field = Flat(30, 0.3f);
            FoliageType[] types = Types(1);
            types[0].Density = 2f;
            FoliageGrid grid = Grid(types);
            BrushShape brush = Hard(new float3(0f, 0.3f, 0f), 6f);
            types[0].AltitudeRange = new Vector2(1f, 100f);
            Assert.That(_painter.Paint(field, grid, brush, 1f, new[] { FoliageBrushType.Of(types[0], 0) }), Is.Zero, "below the altitude range");
            types[0].AltitudeRange = new Vector2(-100f, 100f);
            types[0].AllowedMaterials = ~(1u << 1);
            Assert.That(_painter.Paint(field, grid, brush, 1f, new[] { FoliageBrushType.Of(types[0], 0) }), Is.Zero, "material 1 not allowed");
            types[0].AllowedMaterials = 1u << 1;
            int added = _painter.Paint(field, grid, brush, 1f, new[] { FoliageBrushType.Of(types[0], 0) });
            Assert.That(added, Is.GreaterThan(100));
            Assert.That(grid.GetTile(new int2(0, 0))[0].GroundMaterial, Is.EqualTo(1), "ground material stored");

            // Half strength fills about half the density; full strength then tops up to the rest.
            FoliageGrid half = Grid(types);
            int a = _painter.Paint(field, half, brush, 0.5f, new[] { FoliageBrushType.Of(types[0], 0) });
            int b = _painter.Paint(field, half, brush, 1f, new[] { FoliageBrushType.Of(types[0], 0) });
            Assert.That(a, Is.InRange(added * 0.42f, added * 0.58f));
            Assert.That(a + b, Is.EqualTo(added), "topping up reaches the same set");
        }

        [Test]
        public void EraseAffectsOnlySelectedTypes()
        {
            TerrainField field = Flat(30, 0.3f);
            FoliageType[] types = Types(2);
            FoliageGrid grid = Grid(types);
            BrushShape brush = Hard(new float3(0f, 0.3f, 0f), 8f);
            _painter.Paint(field, grid, brush, 1f, new[] { FoliageBrushType.Of(types[0], 0), FoliageBrushType.Of(types[1], 1) });
            int a = CountIn(grid, -10f, 10f, 0), b = CountIn(grid, -10f, 10f, 1);
            Assert.That(a, Is.GreaterThan(50));
            Assert.That(b, Is.GreaterThan(50));

            int removed = _painter.Erase(grid, Hard(new float3(0f, 0.3f, 0f), 4f), 1f, new HashSet<int> { 0 });
            Assert.That(CountIn(grid, -10f, 10f, 1), Is.EqualTo(b), "type 1 untouched");
            Assert.That(CountIn(grid, -10f, 10f, 0), Is.EqualTo(a - removed));
            Assert.That(CountWithin(grid, new float3(0f, 0.3f, 0f), 3.9f, 0), Is.Zero, "type 0 gone inside the brush");

            _painter.Erase(grid, Hard(new float3(0f, 0.3f, 0f), 4f), 1f, null);
            Assert.That(CountWithin(grid, new float3(0f, 0.3f, 0f), 3.9f, 1), Is.Zero, "erase all types");

            int before = CountIn(grid, -10f, 10f, -1);
            int thinned = _painter.Erase(grid, Hard(new float3(0f, 0.3f, 0f), 9f), 0.5f, null, 1u);
            Assert.That(thinned, Is.InRange(before * 0.4f, before * 0.6f), "half strength thins about half");
            Assert.That(_painter.Erase(grid, Hard(new float3(0f, 0.3f, 0f), 9f), 0.5f, null, 1u), Is.Zero, "the same salt repeats the same choice");

            // Every tool dab has its own salt: dabbing over the same spot keeps thinning until nothing is left.
            int rest = before - thinned;
            int second = _painter.Erase(grid, Hard(new float3(0f, 0.3f, 0f), 9f), 0.5f, null, 2u);
            Assert.That(second, Is.InRange(rest * 0.35f, rest * 0.65f), "a new dab thins the rest by about half again");
            for (uint dab = 3; dab < 40; dab++)
            {
                _painter.Erase(grid, Hard(new float3(0f, 0.3f, 0f), 9f), 0.5f, null, dab);
            }

            Assert.That(CountWithin(grid, new float3(0f, 0.3f, 0f), 8.9f, -1), Is.Zero, "repeated weak dabs empty the area");
        }

        [Test]
        public void ModifyAddsUpWeakDabsAndStopsAtTheLimit()
        {
            TerrainField field = Flat(30, 0.3f);
            FoliageType[] types = Types(1);
            types[0].Variation.ScaleRange = new Vector2(1f, 1f);
            FoliageGrid grid = Grid(types);
            BrushShape brush = Hard(new float3(0f, 0.3f, 0f), 5f);
            _painter.Paint(field, grid, brush, 1f, new[] { FoliageBrushType.Of(types[0], 0) });

            // 0.5 % per dab is below the 2.2 % storage step; 100 dabs must still grow by about 1.005^100 = 1.65.
            for (uint dab = 0; dab < 100; dab++)
            {
                _painter.Modify(grid, brush, 0.05f, FoliageModifyMode.Scale, null, dab);
            }

            float mean = MeanScale(grid);
            Assert.That(mean, Is.InRange(1.45f, 1.85f), "weak dabs add up");

            for (uint dab = 100; dab < 400; dab++)
            {
                _painter.Modify(grid, brush, 1f, FoliageModifyMode.Scale, null, dab);
            }

            Assert.That(MeanScale(grid), Is.EqualTo(FoliagePainter.MaxScale).Within(FoliagePainter.MaxScale * 0.03f), "grows to the limit");
            Assert.That(_painter.LastScaleLimitHits, Is.GreaterThan(0), "and reports it");
            for (uint dab = 400; dab < 800; dab++)
            {
                _painter.Modify(grid, brush, -1f, FoliageModifyMode.Scale, null, dab);
            }

            Assert.That(MeanScale(grid), Is.EqualTo(FoliagePainter.MinScale).Within(FoliagePainter.MinScale * 0.05f), "shrinks to the lower limit");
        }

        private static float MeanScale(FoliageGrid grid)
        {
            double sum = 0;
            int n = 0;
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++, n++)
                {
                    sum += tile[i].GetScale().x;
                }
            }

            return n == 0 ? 0f : (float)(sum / n);
        }

        [Test]
        public void ReplaceModifyRerandomiseSelectAndMove()
        {
            TerrainField field = Flat(40, 0.3f);
            var offset = new float3(-25f, 0f, 3f);
            FoliageType[] types = Types(2);
            types[1].Variation.ScaleRange = new Vector2(2f, 2f);
            FoliageGrid grid = Grid(types);
            _painter.Paint(field, grid, Hard(new float3(0f, 0.3f, 0f), 6f), 1f, new[] { FoliageBrushType.Of(types[0], 0) });
            int total = CountIn(grid, -10f, 10f, 0);
            var seeds = Seeds(grid);

            int replaced = _painter.Replace(grid, Hard(new float3(0f, 0.3f, 0f), 3f), 1f, new HashSet<int> { 0 }, 1, types[1]);
            Assert.That(replaced, Is.GreaterThan(10));
            Assert.That(CountIn(grid, -10f, 10f, 1), Is.EqualTo(replaced));
            Assert.That(CountIn(grid, -10f, 10f, 0), Is.EqualTo(total - replaced));
            CollectionAssert.AreEquivalent(seeds, Seeds(grid), "replace keeps the instances (seeds)");
            Assert.That(First(grid, 1).GetScale().x, Is.EqualTo(2f).Within(0.05f), "scale from the new type");

            float before = First(grid, 0).GetScale().x;
            Assert.That(_painter.Modify(grid, Hard(new float3(0f, 0.3f, 0f), 7f), 1f, FoliageModifyMode.Scale, new HashSet<int> { 0 }), Is.EqualTo(total - replaced));
            Assert.That(First(grid, 0).GetScale().x, Is.EqualTo(before * 1.1f).Within(before * 0.03f), "10 % per full dab");
            quaternion r0 = First(grid, 0).GetRotation();
            _painter.Modify(grid, Hard(new float3(0f, 0.3f, 0f), 7f), 1f, FoliageModifyMode.Rotate, new HashSet<int> { 0 });
            Assert.That(math.degrees(AngleBetween(r0, First(grid, 0).GetRotation())), Is.EqualTo(15f).Within(1f));

            quaternion r1 = First(grid, 0).GetRotation();
            Assert.That(_painter.Rerandomize(grid, Hard(new float3(0f, 0.3f, 0f), 7f), 1f, new HashSet<int> { 0 }, 77u), Is.EqualTo(total - replaced));
            Assert.That(AngleBetween(r1, First(grid, 0).GetRotation()), Is.GreaterThan(1e-3f), "new rotation");
            CollectionAssert.AreEquivalent(seeds, Seeds(grid), "positions and IDs stay");

            var selection = new HashSet<FoliageSelectionItem>();
            int selected = _painter.SelectInBrush(grid, Hard(new float3(0f, 0.3f, 0f), 2f), new HashSet<int> { 1 }, selection);
            Assert.That(selected, Is.GreaterThan(0));
            var positions = new List<float3>();
            _painter.Resolve(grid, selection, positions, null);
            var items = new List<FoliageSelectionItem>(selection);
            Assert.That(_painter.Transform(grid, items, float3.zero, offset, quaternion.identity), Is.EqualTo(selected));
            var moved = new List<float3>();
            _painter.Resolve(grid, items, moved, null);
            Assert.That(moved.Count, Is.EqualTo(selected), "moved into another tile and still selected");
            for (int i = 0; i < moved.Count; i++)
            {
                Assert.That(math.distance(moved[i], positions[i] + offset), Is.LessThan(0.02f));
            }

            // Snap: moved 2 m up, the instances come back onto the ground.
            _painter.Transform(grid, items, float3.zero, new float3(0f, 2f, 0f), quaternion.identity, field);
            moved.Clear();
            _painter.Resolve(grid, items, moved, null);
            Assert.That(moved[0].y, Is.EqualTo(0.3f).Within(0.1f), "snapped to the surface");
            Assert.That(_painter.Delete(grid, items), Is.EqualTo(selected));
            Assert.That(CountIn(grid, -200f, 200f, 1), Is.EqualTo(replaced - selected));
        }

        [Test]
        public void EveryFoliageEditUndoesAndRedoes()
        {
            TerrainField field = Flat(40, 0.3f);
            const float X = 20f;
            FoliageType[] types = Types(2);
            FoliageGrid grid = Grid(types);
            var undo = new FoliageUndoStack(grid);
            _dispose.Add(undo);
            _painter.Recorder = undo;
            var states = new List<string> { Snapshot(grid) };
            var all = new HashSet<int> { 0, 1 };
            var steps = new (string Name, Action Run)[]
            {
                ("Paint", () => _painter.Paint(field, grid, Hard(new float3(X, 0.3f, 0f), 8f), 1f, new[] { FoliageBrushType.Of(types[0], 0), FoliageBrushType.Of(types[1], 1) })),
                ("Erase", () => _painter.Erase(grid, Hard(new float3(X, 0.3f, 0f), 3f), 1f, new HashSet<int> { 0 })),
                ("Replace", () => _painter.Replace(grid, Hard(new float3(X + 2f, 0.3f, 2f), 3f), 1f, new HashSet<int> { 1 }, 0, types[0])),
                ("Modify", () => _painter.Modify(grid, Hard(new float3(X - 2f, 0.3f, 0f), 4f), -1f, FoliageModifyMode.Scale, all)),
                ("Rerandomise", () => _painter.Rerandomize(grid, Hard(new float3(X, 0.3f, -3f), 4f), 1f, all, 5u)),
                ("Move", () =>
                {
                    var sel = new HashSet<FoliageSelectionItem>();
                    _painter.SelectInBrush(grid, Hard(new float3(X + 2f, 0.3f, 0f), 4f), all, sel);
                    _painter.Transform(grid, new List<FoliageSelectionItem>(sel), new float3(X + 2f, 0.3f, 0f), new float3(-30f, 0f, 0f), quaternion.RotateY(1f));
                }),
                ("Delete", () =>
                {
                    var sel = new HashSet<FoliageSelectionItem>();
                    _painter.SelectInBrush(grid, Hard(new float3(X - 5f, 0.3f, 0f), 2f), all, sel);
                    _painter.Delete(grid, sel);
                }),
            };

            foreach ((string name, Action run) in steps)
            {
                undo.BeginRecording();
                run();
                Assert.That(undo.EndRecording(name), Is.True, name + " changed something");
                states.Add(Snapshot(grid));
                Assert.That(states[states.Count - 1], Is.Not.EqualTo(states[states.Count - 2]), name);
            }

            for (int i = steps.Length - 1; i >= 0; i--)
            {
                Undo.PerformUndo();
                undo.Synchronize();
                Assert.That(Snapshot(grid), Is.EqualTo(states[i]), "undo " + steps[i].Name);
            }

            for (int i = 0; i < steps.Length; i++)
            {
                Undo.PerformRedo();
                undo.Synchronize();
                Assert.That(Snapshot(grid), Is.EqualTo(states[i + 1]), "redo " + steps[i].Name);
            }

            Assert.That(grid.DirtyTiles.Count, Is.GreaterThan(0), "restored tiles are saved");
        }

        [Test]
        public void TwentyMetreDabOnA100kArea()
        {
            TerrainField field = Flat(90, 0.3f);
            FoliageType[] types = Types(2);
            types[0].Density = 10f;
            types[1].Density = 3f;
            FoliageGrid grid = Grid(types);
            var dense = new[] { FoliageBrushType.Of(types[0], 0) };
            for (int z = -40; z <= 40; z += 20)
            {
                for (int x = -40; x <= 40; x += 20)
                {
                    _painter.Paint(field, grid, Hard(new float3(x, 0.3f, z), 13f), 1f, dense);
                }
            }

            int total = CountIn(grid, -60f, 60f, -1);
            Assert.That(total, Is.GreaterThan(100000), "100k instances in the area");

            var undo = new FoliageUndoStack(grid);
            _dispose.Add(undo);
            _painter.Recorder = undo;
            var renderer = new InstanceBatchRenderer(1 << 17, _scope);
            _dispose.Add(renderer);
            var set = new FoliageRenderSet(renderer, WorldResources.Load().FoliageShader);
            _dispose.Add(set);
            set.Build(types);
            var uploads = new Dictionary<int2, int>();
            Upload(grid, renderer, set, uploads);

            // Warm-up: the first use of each job includes its (synchronous) Burst compile.
            using (var warm = new FoliageGrid(_scope, 128f, new FoliageTypeTable(types)))
            {
                var warmUndo = new FoliageUndoStack(warm);
                _painter.Recorder = warmUndo;
                warmUndo.BeginRecording();
                _painter.Paint(field, warm, Hard(new float3(-80f, 0.3f, -80f), 4f), 1f, dense);
                _painter.Paint(field, warm, Hard(new float3(-80f, 0.3f, -80f), 4f), 1f, dense);
                _painter.Erase(warm, Hard(new float3(-80f, 0.3f, -80f), 4f), 0.5f, null);
                warmUndo.EndRecording("Warm-up");
                warmUndo.Dispose();
                _painter.Recorder = undo;
            }

            var rows = new List<string>();
            double worst = 0;
            var clock = new Stopwatch();
            for (int k = 0; k < 6; k++)
            {
                var centre = new float3(-20f + 8f * k, 0.3f, 6f - 3f * k);
                BrushShape dab = Hard(centre, 20f);
                string kind = k % 3 == 0 ? "paint new type" : k % 3 == 1 ? "top up full type" : "erase half";
                clock.Restart();
                undo.BeginRecording();
                int changed = k % 3 == 0 ? _painter.Paint(field, grid, dab, 1f, new[] { FoliageBrushType.Of(types[1], 1) })
                    : k % 3 == 1 ? _painter.Paint(field, grid, dab, 1f, dense)
                    : _painter.Erase(grid, dab, 0.5f, null);
                double edit = clock.Elapsed.TotalMilliseconds;
                float3 parts = k % 3 == 2 ? float3.zero : _painter.LastPaintMilliseconds;
                Upload(grid, renderer, set, uploads);
                double upload = clock.Elapsed.TotalMilliseconds - edit;
                undo.EndRecording("Dab");
                double total2 = clock.Elapsed.TotalMilliseconds;
                worst = math.max(worst, total2);
                rows.Add($"{kind}: {changed} changed, edit {edit:F1} ms (scatter {parts.x:F1}, occupancy {parts.y:F1}, place {parts.z:F1}), upload {upload:F1} ms, total with undo {total2:F1} ms");
            }

            Debug.Log($"T-25 20 m dab (radius 20 m) on {total:N0} instances:\n  " + string.Join("\n  ", rows));
            Assert.That(worst, Is.LessThan(50.0), "a dab responds within 50 ms");
        }

        private void Upload(FoliageGrid grid, InstanceBatchRenderer renderer, FoliageRenderSet set, Dictionary<int2, int> uploads)
        {
            // What EditorFoliageView does for changed tiles: convert, resize the tile's allocation, write changed pages.
            var cull = new NativeList<InstanceCullData>(1024, Allocator.TempJob);
            var matrices = new NativeList<PackedMatrix>(1024, Allocator.TempJob);
            var tints = new NativeList<float4>(1024, Allocator.TempJob);
            var range = new NativeArray<float>(2, Allocator.TempJob);
            try
            {
                foreach (int2 t in grid.DirtyTiles)
                {
                    FoliageTile tile = grid.GetTile(t);
                    if (tile == null || tile.Count == 0)
                    {
                        if (uploads.TryGetValue(t, out int gone))
                        {
                            renderer.Free(gone);
                            uploads.Remove(t);
                        }

                        continue;
                    }

                    new FoliageConvertJob
                    {
                        Instances = tile.Instances, Quantizer = tile.Quantizer, GroupOf = set.GroupOf, Info = set.Info, GroupDistance = set.GroupDrawDistance,
                        Cutoff = -1f, Cull = cull, Matrices = matrices, Tints = tints, Range = range,
                    }.Run();
                    if (uploads.TryGetValue(t, out int alloc))
                    {
                        renderer.Resize(alloc, cull.Length);
                    }
                    else
                    {
                        alloc = renderer.Allocate(cull.Length);
                    }

                    renderer.Write(alloc, cull.AsArray(), matrices.AsArray(), tints.AsArray());
                    uploads[t] = alloc;
                }

                grid.ClearDirty();
            }
            finally
            {
                cull.Dispose();
                matrices.Dispose();
                tints.Dispose();
                range.Dispose();
            }
        }

        private int Stroke(TerrainField field, FoliageGrid grid, FoliageType type, float3 from, float3 to, float mouseStep, float radius, bool hard)
        {
            var sampler = new BrushStrokeSampler();
            var dabs = new List<BrushDab>();
            var up = new float3(0f, 1f, 0f);
            sampler.Begin(from, up, radius * 0.25f, dabs);
            float length = math.distance(from, to);
            for (float d = mouseStep; d < length + mouseStep; d += mouseStep)
            {
                sampler.MoveTo(math.lerp(from, to, math.min(1f, d / length)), up, dabs);
            }

            sampler.End();
            int added = 0;
            foreach (BrushDab dab in dabs)
            {
                BrushShape shape = hard ? Hard(dab.Position, radius) : TestFields.Brush(dab.Position, radius);
                added += _painter.Paint(field, grid, shape, 1f, new[] { FoliageBrushType.Of(type, 0) });
            }

            return added;
        }

        private static BrushShape Hard(float3 centre, float radius)
        {
            var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = centre, Rotation = quaternion.identity, Extents = radius };
            shape.SetConstantFalloff(1f);
            return shape;
        }

        private TerrainField Flat(int half, float height)
        {
            // Solid from the ground bricks (below voxel y = -8) up to the surface: no hidden air layer under the ground.
            TerrainField field = TestFields.FromSdf(_scope, p => p.y - height, new int3(-half, -9, -half), new int3(half, 6, half), -1);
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
                types[i].name = "T25 Type " + i;
                types[i].AddVariant(cube);
                types[i].Density = 2f;
                types[i].MinSpacing = 0.05f;
                types[i].SlopeRange = new Vector2(0f, 60f);
                types[i].Variation = TransformVariation.Default;
                types[i].Variation.ScaleRange = new Vector2(0.8f, 1.2f);
            }

            return types;
        }

        private static int CountIn(FoliageGrid grid, float min, float max, int type) => CountIn(grid, new float3(min, -1000f, min), new float3(max, 1000f, max), type);

        private static int CountIn(FoliageGrid grid, float3 min, float3 max, int type)
        {
            int n = 0;
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    float3 p = tile.GetPosition(i);
                    n += math.all(p >= min & p <= max) && (type < 0 || tile[i].TypeId == type) ? 1 : 0;
                }
            }

            return n;
        }

        private static int CountWithin(FoliageGrid grid, float3 centre, float radius, int type)
        {
            int n = 0;
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    n += math.distance(tile.GetPosition(i), centre) <= radius && tile[i].TypeId == type ? 1 : 0;
                }
            }

            return n;
        }

        private static List<uint> Seeds(FoliageGrid grid)
        {
            var seeds = new List<uint>();
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    seeds.Add(tile[i].Seed);
                }
            }

            return seeds;
        }

        private static FoliageInstance First(FoliageGrid grid, int type)
        {
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    if (tile[i].TypeId == type)
                    {
                        return tile[i];
                    }
                }
            }

            Assert.Fail("no instance of type " + type);
            return default;
        }

        private static float AngleBetween(quaternion a, quaternion b) => 2f * math.acos(math.min(1f, math.abs(math.dot(a.value, b.value))));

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
                    sb.Append(f.Seed).Append(',').Append(f.QuantizedPosition).Append(',').Append(f.Rotation).Append(',').Append(f.TypeVariant).Append(',')
                        .Append(f.ScaleX).Append(';');
                }

                sb.Append('\n');
            }

            return sb.ToString();
        }
    }
}
