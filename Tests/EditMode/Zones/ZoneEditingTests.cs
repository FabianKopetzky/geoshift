using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Zones;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Zones;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-34 editor side: zone edits are single undo steps that restore the data exactly, handle drags merge into one step,
    /// zones are saved with the world and reach the bake, nesting refuses loops, and placement reads the terrain height.
    /// </summary>
    public class ZoneEditingTests
    {
        private const string Folder = "Assets/LPWTestTemp34";
        private NativeScope _scope;
        private FieldRaycaster _raycaster;

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(Folder);
            _scope = new NativeScope("T34Test");
            _raycaster = new FieldRaycaster(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _raycaster.Dispose();
            EditorWorldHost.ReleaseAll();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            ZoneSession.instance.Select((ZoneDefinition)null);
            AssetDatabase.DeleteAsset(Folder);
            string full = Path.GetFullPath(Folder);
            if (Directory.Exists(full))
            {
                Directory.Delete(full, true);
            }

            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak: " + _scope.Report());
            _scope.Dispose();
        }

        private static AuthoringContext OpenWorld(out WorldAsset asset)
        {
            WorldCreator.Create(new WorldCreationSettings
            {
                Name = "ZoneWorld", Folder = Folder, TileSize = 64, TileCount = new int2(2, 2), StartState = WorldStartState.Flat, BaseHeight = 5f,
            });
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            Assert.That(world, Is.Not.Null, "world root");
            asset = world.Asset;
            AuthoringContext context = EditorWorldHost.Refresh(world);
            Assert.That(context, Is.Not.Null);
            return context;
        }

        private static ZoneShape Square(float half) => ZoneShape.CreatePolygon(new[] { new float2(-half, -half), new float2(half, -half), new float2(half, half), new float2(-half, half) }, -50f, 250f);

        [Test]
        public void EditsAreOneUndoStepAndRestoreExactly()
        {
            AuthoringContext context = OpenWorld(out _);
            ulong empty = context.Zones.ContentHash();
            Undo.IncrementCurrentGroup();
            ZoneDefinition zone = ZoneEditing.AddZone(context, Square(20f), "Meadow");
            Assert.That(zone.Name, Is.EqualTo("Meadow"));
            Assert.That(context.Zones.Zones.Count, Is.EqualTo(1));
            ulong one = context.Zones.ContentHash();

            ZoneEditing.Modify(context, "Zone Priority", new[] { zone.Id }, z => z.Priority = 7);
            Assert.That(context.Zones.Find(zone.Id).Priority, Is.EqualTo(7));

            Undo.PerformUndo();
            Assert.That(context.Zones.Find(zone.Id).Priority, Is.EqualTo(0), "one undo reverts the priority only");
            Assert.That(context.Zones.ContentHash(), Is.EqualTo(one), "bit-exact");
            Undo.PerformUndo();
            Assert.That(context.Zones.Zones.Count, Is.EqualTo(0));
            Assert.That(context.Zones.ContentHash(), Is.EqualTo(empty));
            Undo.PerformRedo();
            Undo.PerformRedo();
            Assert.That(context.Zones.Find(zone.Id).Priority, Is.EqualTo(7), "redo restores both steps");
        }

        [Test]
        public void HandleDragsMergeIntoOneStep()
        {
            AuthoringContext context = OpenWorld(out _);
            ZoneDefinition zone = ZoneEditing.AddZone(context, Square(20f));
            ulong before = context.Zones.ContentHash();
            ZoneUndoStack stack = ZoneUndoStack.Of(context);
            int steps = stack.Count;
            Undo.IncrementCurrentGroup();
            for (int i = 1; i <= 10; i++)
            {
                float x = 20f + i;
                stack.Edit("Move Zone Vertex", "drag", set => set.Find(zone.Id).Shapes[0].Points[0] = new float2(-x, -20f));
            }

            Assert.That(stack.Count, Is.EqualTo(steps + 1), "ten drag updates are one step");
            Assert.That(context.Zones.Find(zone.Id).Shapes[0].Points[0].x, Is.EqualTo(-30f));
            Undo.PerformUndo();
            Assert.That(context.Zones.ContentHash(), Is.EqualTo(before), "one undo returns to before the drag");
        }

        [Test]
        public void ZonesAreSavedWithTheWorldAndReachTheBake()
        {
            AuthoringContext context = OpenWorld(out WorldAsset asset);
            ZoneSchema schema = ZoneSchema.CreateStarter();
            AssetDatabase.CreateAsset(schema, Folder + "/Schema.asset");
            asset.ZoneSchema = schema;
            context.Zones.SyncSchema(schema);
            ZoneDefinition zone = ZoneEditing.AddZone(context, Square(30f), "Tundra");
            ZoneEditing.SetValue(context, new[] { zone.Id }, "Temperature", ZoneValue.FromFloat(-12f));
            Assert.That(context.HasUnsavedChanges, Is.True);
            ulong hash = context.Zones.ContentHash();
            context.Save();
            Assert.That(context.HasUnsavedChanges, Is.False);
            Assert.That(File.Exists(Path.Combine(context.Store.Folder, ZoneSet.FileName)), Is.True, "zones.lpwz in the data folder");

            ZoneSet reloaded = context.Storage.LoadZones();
            Assert.That(reloaded.ContentHash(), Is.EqualTo(hash));
            Assert.That(new ZoneIndex(reloaded).GetFloat(new float3(0f, 5f, 0f), "Temperature"), Is.EqualTo(-12f));

            using (BakeSource source = BakeSource.Open(asset))
            {
                BakeContext bake = source.CreateContext();
                Assert.That(bake.Zones, Is.Not.Null);
                Assert.That(bake.Zones.ContentHash(), Is.EqualTo(hash), "the bake sees the open world's zones");
                var layers = new System.Collections.Generic.List<int>();
                foreach (IBakeStep step in WorldBaker.DefaultSteps(bake))
                {
                    layers.Add(step.LayerId);
                    (step as System.IDisposable)?.Dispose();
                }

                CollectionAssert.Contains(layers, LowPolyWorldbuilder.Baking.BakeLayers.Zones);
            }

            // Deleting every zone removes the file at the next save.
            ZoneEditing.Delete(context, new[] { zone.Id });
            context.Save();
            Assert.That(File.Exists(Path.Combine(context.Store.Folder, ZoneSet.FileName)), Is.False);
        }

        [Test]
        public void NestingRefusesLoopsAndDuplicateAndDeleteWork()
        {
            AuthoringContext context = OpenWorld(out _);
            ZoneDefinition a = ZoneEditing.AddZone(context, Square(30f), "A");
            ZoneDefinition b = ZoneEditing.AddZone(context, Square(20f), "B");
            ZoneDefinition c = ZoneEditing.AddZone(context, Square(10f), "C");
            Assert.That(ZoneEditing.SetParent(context, b.Id, a.Id), Is.True);
            Assert.That(ZoneEditing.SetParent(context, c.Id, b.Id), Is.True);
            Assert.That(ZoneEditing.SetParent(context, a.Id, c.Id), Is.False, "A inside its own grandchild");
            Assert.That(ZoneEditing.SetParent(context, a.Id, a.Id), Is.False, "inside itself");
            Assert.That(context.Zones.Find(a.Id).ParentId, Is.Empty);

            var copies = ZoneEditing.Duplicate(context, new[] { b.Id });
            Assert.That(copies.Count, Is.EqualTo(1));
            ZoneDefinition copy = context.Zones.Find(copies[0]);
            Assert.That(copy.Name, Is.EqualTo("B Copy"));
            Assert.That(copy.Id, Is.Not.EqualTo(b.Id));
            Assert.That(copy.Shapes[0], Is.Not.SameAs(context.Zones.Find(b.Id).Shapes[0]), "deep copy");

            ZoneEditing.Delete(context, new[] { b.Id });
            Assert.That(context.Zones.Find(c.Id).ParentId, Is.Empty, "children lose a deleted parent");
            Assert.That(ZoneEditing.UniqueName(context.Zones, "A"), Is.EqualTo("A 2"));
        }

        [Test]
        public void DrawnPolygonTakesItsHeightRangeFromTheTerrain()
        {
            AuthoringContext context = OpenWorld(out _);
            float? h = ZoneEditing.SurfaceHeight(context, _raycaster, 10f, 10f);
            Assert.That(h, Is.Not.Null);
            Assert.That(h.Value, Is.EqualTo(5f).Within(0.6f), "flat start height");
            ZoneShape shape = ZoneEditing.CreatePolygon(new[] { new float3(0f, 4f, 0f), new float3(20f, 6f, 0f), new float3(20f, 5f, 20f) }, 50f, 200f);
            Assert.That(shape.MinY, Is.EqualTo(-46f));
            Assert.That(shape.MaxY, Is.EqualTo(206f));
            Assert.That(ZoneEditing.SurfaceHeight(context, _raycaster, 5000f, 5000f), Is.Null, "no terrain outside the extent");
        }

        [Test]
        public void FilterMatchesNameTagAndTextValues()
        {
            var zone = new ZoneDefinition { Name = "Pine Forest" };
            zone.Tags.Add("hostile");
            zone.Values["Ambient Audio"] = ZoneValue.FromString("crows");
            Assert.That(ZoneSession.Matches(zone, ""), Is.True);
            Assert.That(ZoneSession.Matches(zone, "pine"), Is.True);
            Assert.That(ZoneSession.Matches(zone, "HOST"), Is.True);
            Assert.That(ZoneSession.Matches(zone, "crow"), Is.True);
            Assert.That(ZoneSession.Matches(zone, "desert"), Is.False);
        }
    }
}
