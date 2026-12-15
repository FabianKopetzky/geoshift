using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Windows;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-41: world validator, bake report and chunk cost heatmap (UX-08, UX-09, BK-07).</summary>
    public class WorldValidatorTests
    {
        private const string TempFolder = "Assets/LPW_T41_Temp";
        private WorldAsset _asset;
        private GameObject _parent;
        private AuthoringContext _context;
        private NativeScope _scope;
        private FoliageType _grass;
        private string _cache;
        private readonly List<Object> _objects = new List<Object>();

        [SetUp]
        public void SetUp()
        {
            _asset = ScriptableObject.CreateInstance<WorldAsset>();
            _asset.name = "ValidatorTest";
            _asset.TileSize = 64;
            _asset.GroundBrickY = -1;
            _asset.SetTileRect(new int2(0, 0), new int2(2, 0));
            string folder = Path.Combine(Application.temporaryCachePath, "LPW_ValidatorTest", _asset.DataFolderName);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }

            _scope = new NativeScope("WorldValidatorTests");
            using (var scope = new NativeScope("ValidatorSetup"))
            using (var storage = new WorldStorage(_asset, new WorldDataStore(folder)))
            {
                TerrainField field = storage.CreateField(scope);
                for (int x = 0; x < 3; x++)
                {
                    TileOperations.FillFlat(field, new int2(x, 0), _asset.TileSizeBricks, 3.5f, 1);
                }

                storage.SaveAll(field);
                field.Dispose();
            }

            _parent = new GameObject("ValidatorTestRoot");
            _context = new AuthoringContext(_asset, folder, _parent.transform, WorldResources.Load().TerrainShader);
            _grass = ScriptableObject.CreateInstance<FoliageType>();
            _grass.name = "Grass";
            _cache = Path.Combine(Application.temporaryCachePath, "LPW_ValidatorBake");
            if (Directory.Exists(_cache))
            {
                Directory.Delete(_cache, true);
            }
        }

        [TearDown]
        public void TearDown()
        {
            foreach (Object o in _objects)
            {
                if (o != null)
                {
                    Object.DestroyImmediate(o);
                }
            }

            _objects.Clear();
            AssetDatabase.DeleteAsset(TempFolder);
            _context.Dispose();
            Object.DestroyImmediate(_parent);
            Object.DestroyImmediate(_asset);
            Object.DestroyImmediate(_grass);
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        private WorldObject Rock(string name, Vector3 position)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.position = position;
            go.transform.localScale = Vector3.one * 2f;
            _objects.Add(go);
            var obj = go.AddComponent<WorldObject>();
            obj.EnsureGuid();
            obj.Grounded = true;
            return obj;
        }

        private GameObject MissingPrefabInstance()
        {
            if (!AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.CreateFolder("Assets", "LPW_T41_Temp");
            }

            GameObject source = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            source.AddComponent<WorldObject>();
            string path = TempFolder + "/MissingRock.prefab";
            PrefabUtility.SaveAsPrefabAsset(source, path);
            Object.DestroyImmediate(source);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            instance.transform.position = new Vector3(60f, 4.5f, 30f);
            instance.GetComponent<WorldObject>().EnsureGuid();
            _objects.Add(instance);
            AssetDatabase.DeleteAsset(path);
            return instance;
        }

        private void HotSpot(int count, float2 min, float size)
        {
            int type = _context.Foliage.Types.GetOrAdd(_grass);
            var rng = new Unity.Mathematics.Random(41u);
            for (int i = 0; i < count; i++)
            {
                float2 xz = min + rng.NextFloat2() * size;
                _context.Foliage.Add(new float3(xz.x, 3.5f, xz.y), type, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), (uint)i);
            }
        }

        private static int CountOf(List<ValidationIssue> issues, string check) => issues.FindAll(i => i.Check == check).Count;

        private static int FoliageIn(FoliageGrid grid, float2 min, float size)
        {
            var found = new List<FoliageRef>();
            grid.QueryBox(new float3(min.x, -100f, min.y), new float3(min.x + size, 100f, min.y + size), found);
            return found.Count;
        }

        [Test]
        public void SeededProblemsAreDetectedAndTheFixesWork()
        {
            GameObject missing = MissingPrefabInstance();
            WorldObject buried = Rock("Buried rock", new Vector3(30f, -3f, 30f));
            WorldObject floating = Rock("Floating rock", new Vector3(90f, 12f, 30f));
            WorldObject fine = Rock("Good rock", new Vector3(140f, 4.5f, 30f));
            WorldObject far = Rock("Lost rock", new Vector3(900f, 4.5f, 30f));
            HotSpot(50000, new float2(160f, 16f), 15.9f);

            List<ValidationIssue> issues = WorldValidator.Run(WorldValidator.CreateContext(_context));
            foreach (ValidationIssue i in issues)
            {
                Debug.Log($"[Geoshift] Validator: {i.Severity} [{i.Check}] {i.Message}");
            }

            Assert.That(issues.Exists(i => i.Check == "Missing prefabs" && i.Target == missing && i.Severity == ValidationSeverity.Error), "missing prefab");
            Assert.That(issues.Exists(i => i.Target == buried.gameObject && i.Message.Contains("buried")), "buried rock");
            Assert.That(issues.Exists(i => i.Target == floating.gameObject && i.Message.Contains("floats")), "floating rock");
            Assert.That(issues.Exists(i => i.Target == fine.gameObject), Is.False, "a rock on the ground is fine");
            Assert.That(issues.Exists(i => i.Target == far.gameObject && i.Check == "Objects outside the world"), "far outside");
            ValidationIssue hot = issues.Find(i => i.Check == "Foliage hot spots");
            Assert.That(hot, Is.Not.Null, "50,000 instances in one cell");
            Assert.That(hot.Message, Does.Contain(50000.ToString("N0")));
            Assert.That(issues[0].Severity, Is.EqualTo(ValidationSeverity.Error), "errors first");

            // Fixes: snap the rocks to the ground, thin the hot spot, delete the lost rock.
            Assert.That(issues.Find(i => i.Target == buried.gameObject).Fix(), Is.True);
            Assert.That(issues.Find(i => i.Target == floating.gameObject).Fix(), Is.True);
            Assert.That(issues.Find(i => i.Target == far.gameObject).Fix(), Is.True);
            Assert.That(hot.Fix(), Is.True);
            Assert.That(GroundingCheck.TryBounds(buried.gameObject, out Bounds b), Is.True);
            Assert.That(b.min.y, Is.EqualTo(3.5f).Within(0.1f), "the buried rock rests on the ground");
            Assert.That(GroundingCheck.TryBounds(floating.gameObject, out b), Is.True);
            Assert.That(b.min.y, Is.EqualTo(3.5f).Within(0.1f), "the floating rock rests on the ground");
            Assert.That(FoliageIn(_context.Foliage, new float2(160f, 16f), 16f), Is.EqualTo(new ValidationContext().HotSpotLimit));
            Assert.That(far == null, Is.True, "the lost rock was deleted");

            List<ValidationIssue> after = WorldValidator.Run(WorldValidator.CreateContext(_context));
            Assert.That(CountOf(after, "Floating or buried objects"), Is.Zero);
            Assert.That(CountOf(after, "Foliage hot spots"), Is.Zero);
            Assert.That(CountOf(after, "Objects outside the world"), Is.Zero);
            Assert.That(CountOf(after, "Missing prefabs"), Is.EqualTo(1), "a missing prefab has no automatic fix");

            // The foliage fix is one undo step.
            Undo.PerformUndo();
            FoliageUndoStack.Of(_context).Synchronize();
            Assert.That(FoliageIn(_context.Foliage, new float2(160f, 16f), 16f), Is.EqualTo(50000));
        }

        [Test]
        public void BakeReportAndHeatmapPointAtTheDenseChunk()
        {
            HotSpot(50000, new float2(160f, 16f), 15.9f);
            HotSpot(300, new float2(10f, 10f), 40f);
            var context = new BakeContext
            {
                Name = "ValidatorTest", Field = _context.Field, Extent = _context.Extent, Grid = _asset.CreateChunkGrid(), Foliage = _context.Foliage,
                FoliageTypes = new[] { _grass },
            };
            using (var baker = new WorldBaker(context, _cache))
            {
                baker.RunToCompletion();
            }

            BakeReport report = BakeReport.Load(BakeReport.PathIn(_cache));
            Assert.That(report, Is.Not.Null, "BakeReport.json is written after every bake");
            Debug.Log($"[Geoshift] Bake report: {report.ChunkCount} chunks, {report.Triangles:N0} triangles, {report.FoliageInstances:N0} instances, " +
                      $"{report.DrawCalls:N0} draw calls, {report.MemoryBytes / 1048576.0:N2} MB, {report.Warnings.Count} warnings");
            int dense = (int)math.floor(168f / report.ChunkSize);
            ChunkCost top = report.TopChunks[0];
            Assert.That((top.X, top.Z), Is.EqualTo((dense, (int)math.floor(24f / report.ChunkSize))), "the report lists the dense chunk first");
            Assert.That(top.FoliageInstances, Is.EqualTo(50000));
            Assert.That(report.FoliageInstances, Is.EqualTo(50300));
            Assert.That(report.Warnings.Exists(w => w.Contains("50,000 instances")), "budget warning");
            Assert.That(report.TopChunks.Count, Is.LessThanOrEqualTo(10));
            Assert.That(report.Triangles, Is.GreaterThan(0));

            foreach (ChunkMetric metric in new[] { ChunkMetric.Instances, ChunkMetric.Cost, ChunkMetric.DrawCalls })
            {
                ChunkCost? hottest = ChunkCostHeatmap.Hottest(report, metric);
                Assert.That(hottest.HasValue && hottest.Value.X == top.X && hottest.Value.Z == top.Z, $"the heatmap highlights the dense chunk by {metric}");
                Assert.That(ChunkCostHeatmap.Ramp((float)(hottest.Value.Value(metric) / report.MaxOf(metric))).r, Is.GreaterThan(0.9f), "red at the top");
            }

            // The validator's budget check reads the same report.
            var validation = WorldValidator.CreateContext(_context);
            validation.Report = report;
            var issues = new List<ValidationIssue>();
            new ChunkBudgetCheck().Run(validation, issues);
            Assert.That(issues.Exists(i => i.Message.Contains($"Chunk ({top.X}, {top.Z})")));
        }

        [Test]
        public void ProjectChecksArePickedUpThroughTheTypeCache()
        {
            Assert.That(WorldValidator.CreateChecks().Exists(c => c is TestProjectCheck));
        }

        /// <summary>A project-defined check (UX-08: pluggable).</summary>
        public sealed class TestProjectCheck : IValidationCheck
        {
            /// <inheritdoc/>
            public string Name => "Test project check";

            /// <inheritdoc/>
            public void Run(ValidationContext context, List<ValidationIssue> issues)
            {
            }
        }
    }
}
