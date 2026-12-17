using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Windows;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-42 gate: symmetric strokes mirror correctly, pen pressure scales the brush, a crash recovers the completed
    /// strokes from the journal, and the icon set parses. (Entering Play Mode loses nothing: WorldSceneTests.UnsavedEditsSurvivePlayMode.)
    /// </summary>
    public class WorkflowPolishTests
    {
        private const string Folder = "Assets/LPWTestTemp42";

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(Folder);
        }

        [TearDown]
        public void TearDown()
        {
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            if (world != null)
            {
                StrokeJournal.Discard(world.Asset);
                world.ReleaseContext();
            }

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void SymmetricDabsMirrorAndRotate()
        {
            var state = new BrushState { SymmetryCenter = new Vector3(2f, 0f, 1f) };
            var dab = new BrushDab { Position = new float3(10f, 4f, 3f), Normal = math.normalize(new float3(0.6f, 0.8f, 0.2f)) };
            var view = new float3(0f, -0.5f, 1f);
            var copies = new List<(BrushDab Dab, float3 View)>();

            state.Symmetry = SymmetryMode.Off;
            state.SymmetricDabs(dab, view, copies);
            Assert.That(copies.Count, Is.EqualTo(1));

            state.Symmetry = SymmetryMode.MirrorX;
            state.SymmetricDabs(dab, view, copies);
            Assert.That(copies.Count, Is.EqualTo(2));
            AssertNear(copies[1].Dab.Position, new float3(-6f, 4f, 3f));
            AssertNear(copies[1].Dab.Normal, new float3(-dab.Normal.x, dab.Normal.y, dab.Normal.z));

            state.Symmetry = SymmetryMode.MirrorZ;
            state.SymmetricDabs(dab, view, copies);
            AssertNear(copies[1].Dab.Position, new float3(10f, 4f, -1f));
            AssertNear(copies[1].View, new float3(0f, -0.5f, -1f));

            state.Symmetry = SymmetryMode.MirrorXZ;
            state.SymmetricDabs(dab, view, copies);
            Assert.That(copies.Count, Is.EqualTo(4));
            AssertNear(copies[3].Dab.Position, new float3(-6f, 4f, -1f));

            state.Symmetry = SymmetryMode.Plane;
            state.SymmetryAngle = 0f;
            state.SymmetricDabs(dab, view, copies);
            AssertNear(copies[1].Dab.Position, new float3(-6f, 4f, 3f)); // angle 0 is the plane x = centre

            state.Symmetry = SymmetryMode.Radial;
            state.RadialCount = 4;
            state.SymmetricDabs(dab, view, copies);
            Assert.That(copies.Count, Is.EqualTo(4));
            var sum = float3.zero;
            foreach ((BrushDab d, float3 _) in copies)
            {
                Assert.That(math.distance(d.Position.xz, new float2(2f, 1f)), Is.EqualTo(math.distance(dab.Position.xz, new float2(2f, 1f))).Within(1e-4f));
                Assert.That(d.Position.y, Is.EqualTo(4f).Within(1e-5f));
                sum += d.Position;
            }

            AssertNear(sum / 4f, new float3(2f, 4f, 1f)); // evenly spread around the axis
        }

        [Test]
        public void PenPressureScalesSizeAndStrength()
        {
            var state = new BrushState { PressureMinimum = 0.2f, PressureSize = true, PressureStrength = false, Pressure = 0.5f };
            Assert.That(state.PressureScale(state.PressureSize), Is.EqualTo(0.6f).Within(1e-5f));
            Assert.That(state.PressureScale(state.PressureStrength), Is.EqualTo(1f));
            state.Pressure = 1f;
            Assert.That(state.PressureScale(true), Is.EqualTo(1f));
            state.Pressure = 0f;
            Assert.That(state.PressureScale(true), Is.EqualTo(0.2f).Within(1e-5f));
        }

        [Test]
        public void SymmetricStrokeMirrorsTheTerrain()
        {
            AuthoringContext context = CreateWorld();
            float size = context.Asset.TileWorldSize;
            int minX = int.MaxValue, maxX = int.MinValue, minZ = int.MaxValue;
            foreach (Vector2Int t in context.Asset.Tiles)
            {
                minX = Mathf.Min(minX, t.x);
                maxX = Mathf.Max(maxX, t.x);
                minZ = Mathf.Min(minZ, t.y);
            }

            float cx = (minX + maxX + 1) * size * 0.5f; // the world's middle: the mirror plane
            float oz = minZ * size;
            var state = new BrushState { Symmetry = SymmetryMode.MirrorX, SymmetryCenter = new Vector3(cx, 0f, 0f) };
            var copies = new List<(BrushDab Dab, float3 View)>();
            var scope = new NativeScope("T42Symmetry");
            var runner = new FieldOpRunner(scope);
            try
            {
                foreach (float3 p in new[] { new float3(cx - 24f, 5f, oz + 30f), new float3(cx - 20f, 5f, oz + 33f), new float3(cx - 16f, 5f, oz + 36f) })
                {
                    state.SymmetricDabs(new BrushDab { Position = p, Normal = new float3(0f, 1f, 0f) }, new float3(0f, -1f, 0f), copies);
                    foreach ((BrushDab d, float3 _) in copies)
                    {
                        var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = d.Position, Rotation = quaternion.identity, Extents = 6f };
                        shape.SetConstantFalloff(1f);
                        runner.Apply(context.Field, BrushOp.Create(shape, BrushOpMode.Raise, 1f, context.Field.VoxelSize));
                    }
                }

                var sampler = new FieldSampler(context.Field.Snapshot);
                Assert.That(sampler.SampleWorld(new float3(cx - 20f, 6.5f, oz + 33f)), Is.LessThan(0f), "the stroke raised the ground");
                float worst = 0f;
                for (float x = cx - 34f; x <= cx - 4f; x += 1.5f)
                {
                    for (float z = oz + 22f; z <= oz + 44f; z += 1.5f)
                    {
                        for (float y = 3f; y <= 12f; y += 1f)
                        {
                            float a = sampler.SampleWorld(new float3(x, y, z));
                            float b = sampler.SampleWorld(new float3(2f * cx - x, y, z));
                            worst = math.max(worst, math.abs(a - b));
                        }
                    }
                }

                Assert.That(worst, Is.LessThan(1e-3f), $"the terrain is mirror-symmetric about x = {cx}");
            }
            finally
            {
                runner.Dispose();
                scope.Dispose();
            }
        }

        [Test]
        public void CrashRecoversCompletedStrokesFromTheJournal()
        {
            AuthoringContext context = CreateWorld();
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            var grass = ScriptableObject.CreateInstance<FoliageType>();
            grass.AddVariant(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/PolyG/Low Poly Nature Pack - Lite/Prefabs/Vegetation/Grass_01.prefab"));
            AssetDatabase.CreateAsset(grass, Folder + "/Grass.asset");
            AssetDatabase.SaveAssets();
            var scope = new NativeScope("T42Journal");
            var runner = new FieldOpRunner(scope);
            try
            {
                string original = context.Field.ComputeContentHash().ToString();

                // Two completed strokes: one terrain, one foliage, each journalled.
                FieldUndoStack undo = FieldUndoStack.Of(context);
                var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = new float3(20f, 5f, 20f), Rotation = quaternion.identity, Extents = 8f };
                shape.SetConstantFalloff(1f);
                undo.BeginRecording();
                runner.Apply(context.Field, BrushOp.Create(shape, BrushOpMode.Raise, 1f, context.Field.VoxelSize), undo);
                Assert.That(undo.EndRecording("Raise"), Is.True);
                Assert.That(StrokeJournal.Write(context), Is.GreaterThan(0));
                int typeId = Editor.Painting.FoliageTool.IdOf(context, grass);
                context.Foliage.Add(new float3(90f, 5f, 90f), typeId, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 5u);
                StrokeJournal.Write(context);
                string edited = context.Field.ComputeContentHash().ToString();
                Assert.That(edited, Is.Not.EqualTo(original));
                Assert.That(StrokeJournal.HasJournal(world.Asset), Is.True);
                JournalManifest manifest = StrokeJournal.Load(world.Asset);
                Assert.That(manifest.Strokes, Is.EqualTo(2));
                Assert.That(manifest.FoliageTiles.Count, Is.EqualTo(1));

                // The "crash": the world goes away unsaved.
                world.ReleaseContext();
                context = MeshCompletely(world);
                Assert.That(context.Field.ComputeContentHash().ToString(), Is.EqualTo(original), "the edits never reached the world data");
                Assert.That(context.Foliage.Count, Is.Zero);

                int recovered = StrokeJournal.Recover(context);
                Assert.That(recovered, Is.EqualTo(manifest.TerrainTiles.Count + 1));
                Assert.That(context.Field.ComputeContentHash().ToString(), Is.EqualTo(edited), "the terrain stroke is back");
                Assert.That(context.Foliage.Count, Is.EqualTo(1), "the foliage stroke is back");
                Assert.That(context.HasUnsavedChanges, Is.True, "recovered tiles are unsaved until the user saves");

                context.Save();
                StrokeJournal.Discard(world.Asset);
                world.ReleaseContext();
                context = MeshCompletely(world);
                Assert.That(context.Field.ComputeContentHash().ToString(), Is.EqualTo(edited), "saved after recovery");
                Assert.That(StrokeJournal.HasJournal(world.Asset), Is.False);
            }
            finally
            {
                runner.Dispose();
                scope.Dispose();
            }
        }

        [Test]
        public void EveryIconParses()
        {
            int n = 0;
            foreach (string id in LpwIcons.Ids)
            {
                Assert.That(LpwIcons.CountCommands(id), Is.GreaterThan(0), id);
                Assert.That(LpwIcons.Image(id), Is.Not.Null, id);
                n++;
            }

            Assert.That(n, Is.GreaterThan(40));
        }

        [Test]
        public void WorldWindowBuildsEveryTab()
        {
            CreateWorld();
            var window = ScriptableObject.CreateInstance<WorldWindow>();
            try
            {
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(WorldWindow).GetMethod("CreateGUI", flags).Invoke(window, null);
                System.Reflection.MethodInfo select = typeof(WorldWindow).GetMethod("Select", flags);
                for (int i = 0; i < 10; i++)
                {
                    select.Invoke(window, new object[] { i });
                }

                select.Invoke(window, new object[] { 1 });
                Assert.That(window.rootVisualElement.Query(className: "lpw-tile").ToList().Count, Is.EqualTo(18), "the Terrain tab lists its 16 tools and 2 commands");
                Assert.That(window.TabOf(typeof(Editor.Tools.RaiseLowerTool)), Is.EqualTo(1));
                Assert.That(window.TabOf(typeof(Editor.Tools.ExpandWorldTool)), Is.EqualTo(2), "World Extent tab after Terrain (X-1)");
                Assert.That(window.TabOf(typeof(Editor.Tools.ShrinkWorldTool)), Is.EqualTo(2));
                Assert.That(window.TabOf(typeof(Editor.Painting.FoliagePaintTool)), Is.EqualTo(4));
            }
            finally
            {
                Object.DestroyImmediate(window);
            }
        }

        private static void AssertNear(float3 actual, float3 expected)
        {
            Assert.That(math.distance(actual, expected), Is.LessThan(1e-4f), $"{actual} vs {expected}");
        }

        private static AuthoringContext CreateWorld()
        {
            WorldCreator.Create(new WorldCreationSettings
            {
                Name = "PolishWorld",
                Folder = Folder,
                TileSize = 64,
                TileCount = new int2(2, 2),
                StartState = WorldStartState.Flat,
                BaseHeight = 5f,
            });
            return MeshCompletely(Object.FindAnyObjectByType<WorldAuthoring>());
        }

        private static AuthoringContext MeshCompletely(WorldAuthoring world)
        {
            Assert.That(world, Is.Not.Null, "world root");
            for (int i = 0; i < 500; i++)
            {
                AuthoringContext context = EditorWorldHost.Refresh(world);
                Assert.That(context, Is.Not.Null);
                if (context.MeshView.PendingCount == 0 && context.MeshView.ActiveSectionCount > 0)
                {
                    return context;
                }
            }

            Assert.Fail("Meshing did not finish.");
            return null;
        }
    }
}
