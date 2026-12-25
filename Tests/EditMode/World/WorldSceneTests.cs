using System.Collections;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-07 gate: wizard creation, scene contents, reload, Play Mode.</summary>
    public class WorldSceneTests
    {
        private const string Folder = "Assets/LPWTestTemp7";
        private const string ScenePath = Folder + "/SceneWorld.unity";

        private bool _playModeOptionsEnabled;
        private EnterPlayModeOptions _playModeOptions;

        [SetUp]
        public void SetUp()
        {
            // The Play Mode tests keep state in locals, so they need Play Mode without a domain reload in any project.
            _playModeOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            _playModeOptions = EditorSettings.enterPlayModeOptions;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(Folder);
        }

        [TearDown]
        public void TearDown()
        {
            EditorSettings.enterPlayModeOptionsEnabled = _playModeOptionsEnabled;
            EditorSettings.enterPlayModeOptions = _playModeOptions;
            EditorWorldHost.ReleaseAll();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(Folder);
            string full = Path.GetFullPath(Folder);
            if (Directory.Exists(full))
            {
                Directory.Delete(full, true);
            }
        }

        [Test]
        public void CreatedWorldShowsFlatGroundAndReloadsWithTheScene()
        {
            WorldAsset asset = CreateWorld();
            Assert.That(asset.Tiles.Count, Is.EqualTo(4));
            Assert.That(File.Exists(Folder + "/SceneWorld.asset"), Is.True, "asset file on disk");
            var loaded = AssetDatabase.LoadAssetAtPath<WorldAsset>(Folder + "/SceneWorld.asset");
            Assert.That(loaded != null, Is.True, "asset loads from its path");
            Assert.That(AssetDatabase.GetAssetPath(asset), Is.EqualTo(Folder + "/SceneWorld.asset"), "asset path after create");
            Assert.That(AssetDatabase.GetAssetPath(Object.FindAnyObjectByType<WorldAuthoring>().Asset), Is.EqualTo(Folder + "/SceneWorld.asset"), "path of referenced asset");
            Assert.That(File.Exists(ScenePath), Is.True);

            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            Assert.That(world, Is.Not.Null);
            Assert.That(world.name, Is.EqualTo(WorldCreator.RootName));
            AuthoringContext context = MeshCompletely(world);
            Assert.That(context.MeshView.TriangleCount, Is.GreaterThan(1000));
            foreach (TerrainSectionRenderer r in context.MeshView.Renderers)
            {
                Assert.That(r.GameObject.hideFlags, Is.EqualTo(HideFlags.HideAndDontSave));
            }

            // Saving the scene with the terrain shown stores no mesh data.
            EditorSceneManager.SaveScene(world.gameObject.scene);
            AssertSceneFileIsLean();

            // Close and reopen: the ground reloads at the chosen height, clipped to the 128 × 128 m extent.
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            world = Object.FindAnyObjectByType<WorldAuthoring>();
            context = MeshCompletely(world);
            Assert.That(TileOperations.TrySurfaceHeight(context.Field, new int2(10, -20), 50f, 100, out float h), Is.True);
            Assert.That(h, Is.EqualTo(5f).Within(0.05f));
            Assert.That(context.HasUnsavedChanges, Is.False);
            foreach (TerrainSectionRenderer r in context.MeshView.Renderers)
            {
                Bounds b = r.Renderer.bounds;
                Assert.That(b.min.x, Is.GreaterThanOrEqualTo(-65f));
                Assert.That(b.max.x, Is.LessThanOrEqualTo(65f));
                Assert.That(b.min.y, Is.GreaterThan(3f), "no side walls or underside");
            }
        }

        [Test]
        public void AddingATileMarksItDirtyAndSavesIt()
        {
            WorldAsset asset = CreateWorld();
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            AuthoringContext context = MeshCompletely(world);
            Assert.That(context.AddTile(new int2(1, 0)), Is.True);
            Assert.That(asset.ContainsTile(new int2(1, 0)));
            Assert.That(context.HasUnsavedChanges, Is.True);
            Assert.That(context.Save(), Is.GreaterThanOrEqualTo(1));
            Assert.That(context.Store.HasTile(new int2(1, 0)), Is.True);
            Assert.That(context.HasUnsavedChanges, Is.False);
        }

        [UnityTest]
        public IEnumerator TerrainStaysVisibleInPlayMode()
        {
            // T-22: with "Stream World Scenes" on (the default), Play Mode bakes the world and streams the bake; the
            // authoring view steps aside so the terrain is not drawn twice.
            WorldEditorSettings settings = WorldEditorSettings.instance;
            bool stream = settings.StreamWorldScenes, bake = settings.BakeBeforePlayMode;
            WorldAsset asset = CreateWorld();
            try
            {
                settings.StreamWorldScenes = true;
                settings.BakeBeforePlayMode = true;
                yield return new EnterPlayMode();
                WorldInstance streamed = null;
                for (int i = 0; i < 600 && (streamed == null || streamed.TerrainLayer.TriangleCount <= 1000); i++)
                {
                    streamed = WorldManager.Instances.Count > 0 ? WorldManager.Instances[0] : null;
                    yield return null;
                }

                Assert.That(streamed, Is.Not.Null, "the bridge added a World Bootstrap");
                Assert.That(streamed.TerrainLayer.TriangleCount, Is.GreaterThan(1000));
                Assert.That(Object.FindAnyObjectByType<WorldAuthoring>().Context, Is.Null, "authoring view released");
                yield return new ExitPlayMode();

                // Off: the authoring view as before (T-17).
                settings.StreamWorldScenes = false;
                yield return new EnterPlayMode();
                for (int i = 0; i < 30; i++)
                {
                    yield return null;
                }

                WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
                Assert.That(world, Is.Not.Null);
                Assert.That(world.Context, Is.Not.Null);
                Assert.That(world.Context.MeshView.TriangleCount, Is.GreaterThan(1000));
                Assert.That(WorldManager.Instances.Count, Is.EqualTo(0));
                yield return new ExitPlayMode();
            }
            finally
            {
                settings.StreamWorldScenes = stream;
                settings.BakeBeforePlayMode = bake;
                if (asset != null)
                {
                    Editor.Baking.BakeService.Clean(asset);
                }
            }
        }

        [UnityTest]
        public IEnumerator UnsavedEditsSurvivePlayMode()
        {
            // Regression: with domain reload disabled (Enter Play Mode Options), no reload saved the
            // world, and Play Mode released the editor copy of a streamed world, so unsaved foliage was lost.
            WorldEditorSettings settings = WorldEditorSettings.instance;
            bool stream = settings.StreamWorldScenes, bake = settings.BakeBeforePlayMode;
            WorldAsset asset = CreateWorld();
            try
            {
                settings.StreamWorldScenes = true;
                settings.BakeBeforePlayMode = true;
                AuthoringContext context = MeshCompletely(Object.FindAnyObjectByType<WorldAuthoring>());
                var grass = ScriptableObject.CreateInstance<FoliageType>();
                grass.AddVariant(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/PolyG/Low Poly Nature Pack - Lite/Prefabs/Vegetation/Grass_01.prefab"));
                AssetDatabase.CreateAsset(grass, Folder + "/Grass.asset");
                int typeId = Editor.Painting.FoliageTool.IdOf(context, grass);
                AssetDatabase.SaveAssets();
                context.Foliage.Add(new float3(3f, 5f, 4f), typeId, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 77u);
                Assert.That(context.HasUnsavedChanges, Is.True);

                yield return new EnterPlayMode();
                for (int i = 0; i < 10; i++)
                {
                    yield return null;
                }

                yield return new ExitPlayMode();
                context = MeshCompletely(Object.FindAnyObjectByType<WorldAuthoring>());
                Assert.That(context.Foliage.Count, Is.EqualTo(1), "painted foliage is still there after Play Mode");
                Assert.That(context.HasUnsavedChanges, Is.False);
            }
            finally
            {
                settings.StreamWorldScenes = stream;
                settings.BakeBeforePlayMode = bake;
                if (asset != null)
                {
                    Editor.Baking.BakeService.Clean(asset);
                }
            }
        }

        [Test]
        public void SculptStrokesMoveFoliageAndOneUndoRestoresBoth()
        {
            // T-26: the editor wiring. FieldUndoStack.Of attaches the world's FoliageConformService; a terrain stroke
            // conforms the foliage in the same undo group; the session switch turns it off.
            CreateWorld();
            AuthoringContext context = MeshCompletely(Object.FindAnyObjectByType<WorldAuthoring>());
            var grass = ScriptableObject.CreateInstance<FoliageType>();
            grass.AddVariant(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/PolyG/Low Poly Nature Pack - Lite/Prefabs/Vegetation/Grass_01.prefab"));
            int typeId = context.Foliage.Types.GetOrAdd(grass);
            context.Foliage.Add(new float3(10f, 5f, 10f), typeId, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 7u);
            FoliagePaintSettings settings = BrushSession.instance.Foliage;
            bool follow = settings.UpdateOnSculpt;
            var scope = new NativeScope("T26World");
            var runner = new FieldOpRunner(scope);
            try
            {
                settings.UpdateOnSculpt = true;
                FieldUndoStack undo = FieldUndoStack.Of(context);
                Assert.That(undo, Is.SameAs(Editor.Tools.SculptTool.UndoStackOf(context)), "one stack per world");
                string before = Position(context);
                Lower(context, runner, undo);
                FoliageConformStats stats = FoliageConformService.Of(context).LastStats;
                Assert.That(stats.Moved, Is.EqualTo(1), "the stroke conformed the instance: " + stats);
                var sampler = new FieldSampler(context.Field.Snapshot);
                float3 p = Only(context);
                Assert.That(p.y, Is.LessThan(4.8f), "moved down with the ground");
                Assert.That(math.abs(sampler.SampleWorld(p)), Is.LessThan(0.25f), "on the new surface");

                Undo.PerformUndo();
                undo.Synchronize();
                FoliageUndoStack.Of(context).Synchronize();
                Assert.That(Position(context), Is.EqualTo(before), "one undo restores the foliage");
                Assert.That(new FieldSampler(context.Field.Snapshot).SampleWorld(new float3(10f, 5f, 10f)), Is.EqualTo(0f).Within(0.05f), "and the terrain");

                settings.UpdateOnSculpt = false;
                Lower(context, runner, undo);
                Assert.That(Position(context), Is.EqualTo(before), "Update foliage on sculpt off: the instance stays");
            }
            finally
            {
                settings.UpdateOnSculpt = follow;
                runner.Dispose();
                scope.Dispose();
                Object.DestroyImmediate(grass);
            }
        }

        private static void Lower(AuthoringContext context, FieldOpRunner runner, FieldUndoStack undo)
        {
            var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = new float3(10f, 5f, 10f), Rotation = quaternion.identity, Extents = 8f };
            shape.SetConstantFalloff(1f);
            undo.BeginRecording();
            for (int i = 0; i < 4; i++)
            {
                runner.Apply(context.Field, BrushOp.Create(shape, BrushOpMode.Lower, 1f, context.Field.VoxelSize), undo);
            }

            Assert.That(undo.EndRecording("Lower"), Is.True);
        }

        private static float3 Only(AuthoringContext context)
        {
            foreach (int2 t in context.Foliage.SortedTiles())
            {
                FoliageTile tile = context.Foliage.GetTile(t);
                if (tile.Count > 0)
                {
                    return tile.GetPosition(0);
                }
            }

            Assert.Fail("the instance is gone");
            return float3.zero;
        }

        private static string Position(AuthoringContext context) => ((Vector3)Only(context)).ToString("F3");

        private static WorldAsset CreateWorld()
        {
            return WorldCreator.Create(new WorldCreationSettings
            {
                Name = "SceneWorld",
                Folder = Folder,
                TileSize = 64,
                TileCount = new int2(2, 2),
                StartState = WorldStartState.Flat,
                BaseHeight = 5f,
            });
        }

        private static AuthoringContext MeshCompletely(WorldAuthoring world)
        {
            Assert.That(world, Is.Not.Null, "world root");
            Assert.That(world.Asset != null, Is.True, "asset reference");
            Assert.That(world.isActiveAndEnabled, Is.True, "enabled");
            Assert.That(world.Asset.GetDataFolderPath(), Is.Not.Null, "data folder");
            AuthoringContext context = null;
            for (int i = 0; i < 500; i++)
            {
                context = EditorWorldHost.Refresh(world);
                Assert.That(context, Is.Not.Null);
                if (context.MeshView.PendingCount == 0 && context.MeshView.ActiveSectionCount > 0)
                {
                    return context;
                }
            }

            Assert.Fail("Meshing did not finish.");
            return context;
        }

        private static void AssertSceneFileIsLean()
        {
            var info = new FileInfo(ScenePath);
            Assert.That(info.Length, Is.LessThan(50 * 1024));
            string text = File.ReadAllText(ScenePath);
            Assert.That(text, Does.Not.Contain("MeshFilter"));
            Assert.That(text, Does.Not.Contain("m_Mesh"));
            Assert.That(text, Does.Contain("_asset"));
        }
    }
}
