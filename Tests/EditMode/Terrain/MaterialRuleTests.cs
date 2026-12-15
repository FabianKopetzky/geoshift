using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Materials;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-40: rule-based material painting (MP-13).</summary>
    public class MaterialRuleTests
    {
        private const byte Grass = 1;
        private const byte Rock = 3;
        private const byte Snow = 4;
        private const byte Cave = 6;

        private WorldAsset _asset;
        private GameObject _parent;
        private AuthoringContext _context;
        private NativeScope _scope;
        private FieldOpRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _asset = ScriptableObject.CreateInstance<WorldAsset>();
            _asset.name = "MaterialRuleTest";
            _asset.TileSize = 64;
            _asset.GroundBrickY = -1;
            _asset.SetTileRect(new int2(0, 0), new int2(2, 0));
            string folder = Path.Combine(Application.temporaryCachePath, "LPW_RuleTest", _asset.DataFolderName);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }

            _scope = new NativeScope("MaterialRuleTests");
            using (var scope = new NativeScope("RuleSetup"))
            using (var storage = new WorldStorage(_asset, new WorldDataStore(folder)))
            {
                TerrainField field = storage.CreateField(scope);
                for (int x = 0; x < 3; x++)
                {
                    TileOperations.FillFlat(field, new int2(x, 0), _asset.TileSizeBricks, 3.5f, 2);
                }

                storage.SaveAll(field);
                field.Dispose();
            }

            _parent = new GameObject("RuleTestRoot");
            _context = new AuthoringContext(_asset, folder, _parent.transform, WorldResources.Load().TerrainShader);
            _runner = new FieldOpRunner(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.Dispose();
            _context.Dispose();
            Object.DestroyImmediate(_parent);
            Object.DestroyImmediate(_asset);
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        private void Stamp(StampShape shape, StampMode mode, float3 center, float3 size, float smooth = 0f) =>
            _runner.Apply(_context.Field, StampOp.Create(shape, mode, center, quaternion.identity, size, smooth, 1f), _context.Extent, FieldOpSettings.Default);

        private void BuildMountain()
        {
            // A cone from the ground (3.5 m) to 34.5 m with a rounded top, on flat ground.
            Stamp(StampShape.Cone, StampMode.Add, new float3(96f, 19f, 32f), new float3(24f, 15.5f, 24f));
            Stamp(StampShape.Sphere, StampMode.SmoothUnion, new float3(96f, 26f, 32f), new float3(7f), 3f);
        }

        private static MaterialRuleSet MountainSet(float snowLine)
        {
            var set = ScriptableObject.CreateInstance<MaterialRuleSet>();
            set.ResetToMountainPreset(Grass, Rock, Snow, Cave, snowLine);
            return set;
        }

        private static byte DominantAt(TerrainField field, int3 v) => MaterialMix.Dominant(field.GetVoxel(v).MaterialBits);

        [Test]
        public void OneCommandAutoPaintsAMountainBySlopeAndHeight()
        {
            BuildMountain();
            MaterialRuleSet set = MountainSet(24f);
            try
            {
                var runner = new RulePaintRunner(_scope);
                FieldOpResult result = runner.Apply(_context.Field, set.ToData(), RuleArea.World, set.Settings, _context.Extent);
                Assert.That(result.BricksWritten, Is.GreaterThan(0));

                // Check every surface voxel against the rule it should get.
                int total = 0, correct = 0;
                int3 min = new int3(0, 0, 0), max = new int3(191, 40, 63);
                var reader = new SamplerReader { Sampler = new FieldSampler(_context.Field.Snapshot) };
                for (int z = min.z; z <= max.z; z++)
                {
                    for (int y = min.y; y <= max.y; y++)
                    {
                        for (int x = min.x; x <= max.x; x++)
                        {
                            var v = new int3(x, y, z);
                            float d = _context.Field.GetVoxel(v).DistanceVoxels;
                            if (d > 0f || d < -1f)
                            {
                                continue; // the solid voxels the mesh shows
                            }

                            SurfaceMetrics m = SurfaceMetrics.Measure(v, 1f, ref reader);
                            byte expected;
                            if (m.Altitude >= 26f && m.Slope <= 35f)
                            {
                                expected = Snow;
                            }
                            else if (m.Slope >= 50f && m.Altitude < 13f)
                            {
                                expected = Rock;
                            }
                            else if (m.Slope <= 30f && m.Altitude < 13f)
                            {
                                expected = Grass;
                            }
                            else
                            {
                                continue; // transition bands blend
                            }

                            total++;
                            correct += DominantAt(_context.Field, v) == expected ? 1 : 0;
                        }
                    }
                }

                float share = correct / (float)total;
                Debug.Log($"[Geoshift] Mountain auto-paint: {correct}/{total} surface voxels match ({share:P1}), {result.BricksWritten} bricks, {result.Milliseconds:F1} ms");
                Assert.That(total, Is.GreaterThan(5000));
                Assert.That(share, Is.GreaterThan(0.97f));

                // Spot checks: flat ground is grass, the flank is rock, the top is snow.
                Assert.That(DominantAt(_context.Field, new int3(20, 3, 32)), Is.EqualTo(Grass));
                Assert.That(DominantAt(_context.Field, FindSurface(new float2(96f, 32f), 34f)), Is.EqualTo(Snow));
            }
            finally
            {
                Object.DestroyImmediate(set);
            }
        }

        private int3 FindSurface(float2 xz, float top)
        {
            for (int y = (int)top + 4; y > -4; y--)
            {
                var v = new int3((int)xz.x, y, (int)xz.y);
                if (_context.Field.GetVoxel(v).DistanceVoxels <= 0f)
                {
                    return v;
                }
            }

            return int3.zero;
        }

        [Test]
        public void EnclosureRuleFindsCaveInteriorsWithNinetyFivePercentAgreement()
        {
            // Hand-labelled test world: a 28 m high block on the ground with a spherical cave (radius 9 m) inside, reached
            // by a 4 × 4 m tunnel from the +x side. Labels: cave = surface within 11 m of the cave centre; open = every
            // surface outside the block's interior. Tunnel surfaces are the transition and are not scored.
            float3 block = new float3(96f, 17.5f, 32f);
            float3 blockHalf = new float3(22f, 14f, 22f);
            float3 caveCenter = new float3(92f, 14f, 32f);
            Stamp(StampShape.Box, StampMode.Add, block, blockHalf);
            Stamp(StampShape.Sphere, StampMode.Subtract, caveCenter, new float3(9f));
            Stamp(StampShape.Box, StampMode.Subtract, new float3(110f, 12f, 32f), new float3(12f, 2f, 2f));

            var rule = MaterialRuleData.Everywhere(Cave);
            rule.Enclosure = RuleRange.Between(0.8f, 1f);
            MaterialRuleData[] rules = { rule };
            RulePaintSettings settings = RulePaintSettings.Default;

            var runner = new RulePaintRunner(_scope);
            runner.Apply(_context.Field, rules, RuleArea.World, settings, _context.Extent);

            int caveTotal = 0, caveHit = 0, openTotal = 0, openHit = 0;
            for (int z = 0; z < 64; z++)
            {
                for (int y = 0; y < 40; y++)
                {
                    for (int x = 40; x < 152; x++)
                    {
                        var v = new int3(x, y, z);
                        float d = _context.Field.GetVoxel(v).DistanceVoxels;
                        if (d > 0f || d < -1f)
                        {
                            continue;
                        }

                        float3 p = v;
                        bool inTunnel = p.x > caveCenter.x + 6f && math.abs(p.z - 32f) < 4f && p.y < 16f && p.y > 8f;
                        if (inTunnel)
                        {
                            continue;
                        }

                        bool painted = DominantAt(_context.Field, v) == Cave;
                        if (math.distance(p, caveCenter) < 11f)
                        {
                            caveTotal++;
                            caveHit += painted ? 1 : 0;
                        }
                        else
                        {
                            openTotal++;
                            openHit += painted ? 0 : 1;
                        }
                    }
                }
            }

            float agreement = (caveHit + openHit) / (float)(caveTotal + openTotal);
            float caveRecall = caveHit / (float)caveTotal;
            Debug.Log($"[Geoshift] Enclosure: cave {caveHit}/{caveTotal}, open {openHit}/{openTotal}, agreement {agreement:P2}, cave recall {caveRecall:P1}");
            Assert.That(caveTotal, Is.GreaterThan(500));
            Assert.That(agreement, Is.GreaterThanOrEqualTo(0.95f));
            Assert.That(caveRecall, Is.GreaterThanOrEqualTo(0.95f), "Cave interiors themselves agree");
        }

        [Test]
        public void WholeWorldApplicationIsOneUndoStepAndRedoMatches()
        {
            BuildMountain();
            MaterialRuleSet set = MountainSet(24f);
            try
            {
                ulong before = _context.Field.ComputeContentHash();
                RulePaintTask task = RulePaintTask.Of(_context);
                Assert.That(task.Start(set, RuleArea.World), Is.True);
                Assert.That(_context.IsBusy, Is.True, "Other tools wait while the rules run");
                task.CompleteNow();
                Assert.That(_context.IsBusy, Is.False);
                ulong after = _context.Field.ComputeContentHash();
                Assert.That(after, Is.Not.EqualTo(before));
                Debug.Log($"[Geoshift] Rule task: {task.Status}");

                Undo.PerformUndo();
                FieldUndoStack.Of(_context).Synchronize();
                Assert.That(_context.Field.ComputeContentHash(), Is.EqualTo(before), "Undo restores the previous materials");

                Undo.PerformRedo();
                FieldUndoStack.Of(_context).Synchronize();
                Assert.That(_context.Field.ComputeContentHash(), Is.EqualTo(after), "Redo applies the rules again");
            }
            finally
            {
                Object.DestroyImmediate(set);
            }
        }

        [Test]
        public void SelectionAndBrushAreasPaintOnlyInside()
        {
            var runner = new RulePaintRunner(_scope);
            MaterialRuleData[] rules = { MaterialRuleData.Everywhere(Rock) };
            var box = new Aabb(new float3(10f, -4f, 10f), new float3(30f, 10f, 30f));
            runner.Apply(_context.Field, rules, RuleArea.InBox(box), RulePaintSettings.Default, _context.Extent);
            Assert.That(DominantAt(_context.Field, new int3(20, 3, 20)), Is.EqualTo(Rock));
            Assert.That(DominantAt(_context.Field, new int3(40, 3, 20)), Is.EqualTo(2), "Outside the selection nothing changes");

            var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = new float3(80f, 3.5f, 30f), Rotation = quaternion.identity, Extents = 6f };
            shape.SetConstantFalloff(1f);
            runner.Apply(_context.Field, rules, RuleArea.InBrush(shape), RulePaintSettings.Default, _context.Extent);
            Assert.That(DominantAt(_context.Field, new int3(80, 3, 30)), Is.EqualTo(Rock));
            Assert.That(DominantAt(_context.Field, new int3(90, 3, 30)), Is.EqualTo(2));
        }

        [Test]
        public void ConditionsAndMasksWeighAsDocumented()
        {
            RuleRange r = RuleRange.Between(10f, 20f, 5f);
            Assert.That(r.Weight(15f), Is.EqualTo(1f));
            Assert.That(r.Weight(22.5f), Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(r.Weight(30f), Is.EqualTo(0f));
            Assert.That(default(RuleRange).Weight(-1000f), Is.EqualTo(1f), "Disabled conditions pass");

            var rule = MaterialRuleData.Everywhere(1);
            rule.Mask = RuleMaskKind.Cylinder;
            rule.MaskCenter = new float3(0f, 0f, 0f);
            rule.MaskExtents = new float3(10f, 5f, 0f);
            Assert.That(rule.MaskWeight(new float3(5f, 0f, 5f)), Is.EqualTo(1f));
            Assert.That(rule.MaskWeight(new float3(20f, 0f, 0f)), Is.EqualTo(0f));
            rule.MaskInvert = true;
            Assert.That(rule.MaskWeight(new float3(20f, 0f, 0f)), Is.EqualTo(1f));

            // Curvature: positive on a bump, negative in a hollow.
            Stamp(StampShape.Sphere, StampMode.Add, new float3(40f, 3.5f, 30f), new float3(5f));
            Stamp(StampShape.Sphere, StampMode.Subtract, new float3(120f, 3.5f, 30f), new float3(5f));
            var reader = new SamplerReader { Sampler = new FieldSampler(_context.Field.Snapshot) };
            Assert.That(SurfaceMetrics.Measure(FindSurface(new float2(40f, 30f), 12f), 1f, ref reader).Curvature, Is.GreaterThan(0.1f));
            Assert.That(SurfaceMetrics.Measure(FindSurface(new float2(120f, 30f), 4f), 1f, ref reader).Curvature, Is.LessThan(-0.1f));
        }

        [Test]
        public void PreviewLeavesTheWorldUnchanged()
        {
            BuildMountain();
            ulong before = _context.Field.ComputeContentHash();
            MaterialRuleSet set = MountainSet(24f);
            try
            {
                RulePreview.Instance.Rebuild(_context, set.ToData(), set.Settings, Aabb.FromCenterExtents(new float3(96f, 20f, 32f), new float3(40f, 24f, 32f)));
                Assert.That(RulePreview.Instance.HasPreview, Is.True);
                Assert.That(_context.Field.ComputeContentHash(), Is.EqualTo(before));
                Debug.Log($"[Geoshift] Rule preview of an 80 m region: {RulePreview.Instance.LastUpdateMs:F1} ms");
            }
            finally
            {
                RulePreview.Instance.Clear();
                Object.DestroyImmediate(set);
            }
        }
    }
}
