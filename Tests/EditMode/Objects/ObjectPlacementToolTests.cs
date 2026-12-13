using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Objects;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-31: the object placement tool. A brush stroke places 50 varied rocks as configured (weights, yaw, tilt, scale,
    /// spacing) in one undo step; a terrain edit under a grounded rock lists it as floating and Snap to ground fixes it;
    /// Clear foliage under removes the foliage in an object's footprint and keeps painting out of it.
    /// </summary>
    public class ObjectPlacementToolTests
    {
        private const string Folder = "Assets/LPWTestTemp31";

        private NativeScope _scope;
        private FieldRaycaster _raycaster;
        private string _savedSettings;

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(Folder);
            _scope = new NativeScope("T31Test");
            _raycaster = new FieldRaycaster(_scope);
            _savedSettings = EditorJsonUtility.ToJson(ObjectPlacementSettings.instance);
            ObjectAdoption.Enabled = false;
        }

        [TearDown]
        public void TearDown()
        {
            EditorJsonUtility.FromJsonOverwrite(_savedSettings, ObjectPlacementSettings.instance);
            ObjectAdoption.Enabled = true;
            _raycaster.Dispose();
            EditorWorldHost.ReleaseAll();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(Folder);
            string full = Path.GetFullPath(Folder);
            if (Directory.Exists(full))
            {
                Directory.Delete(full, true);
            }

            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak: " + _scope.Report());
            _scope.Dispose();
        }

        [Test]
        public void OneStrokePlacesFiftyVariedRocksAsConfigured()
        {
            AuthoringContext context = OpenWorld(out WorldAuthoring world);
            GameObject big = Rock("Boulder"), small = Rock("Pebble");
            var set = ScriptableObject.CreateInstance<ObjectSet>();
            set.Add(big, 3f);
            set.Add(small, 1f);
            set.Variation = new TransformVariation
            {
                RandomYaw = true, MaxTilt = 10f, ScaleRange = new Vector2(0.5f, 2f), AxisScaleMin = Vector3.one, AxisScaleMax = Vector3.one,
            };
            AssetDatabase.CreateAsset(set, Folder + "/Rocks.asset");
            ObjectPlacementSettings settings = ObjectPlacementSettings.instance;
            settings.Set = set;
            settings.Mode = ObjectPlacementMode.Brush;
            settings.Density = 12f;
            settings.Spacing = 1.5f;
            settings.OnObjects = false;
            settings.Grounded = true;
            settings.ClearFoliageUnder = false;
            settings.Seed = 1234;

            // One stroke: dabs along a line until 50 rocks stand, as the tool does, collapsed into one undo group.
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            var placed = new List<GameObject>();
            for (int dab = 0; dab < 200 && placed.Count < 50; dab++)
            {
                var center = new Vector3(20f + dab * 1.5f, 5f, 40f);
                ObjectPlacement.ScatterDab(context, _raycaster, world, settings, center, 8f, 1f, (uint)(dab * 7919 + 1), placed);
            }

            Undo.CollapseUndoOperations(group);
            Assert.That(placed.Count, Is.GreaterThanOrEqualTo(50), "fifty rocks in one stroke");
            int boulders = 0;
            var yaws = new HashSet<int>();
            float minScale = float.MaxValue, maxScale = 0f;
            for (int i = 0; i < placed.Count; i++)
            {
                Transform t = placed[i].transform;
                Assert.That(t.parent.name, Is.EqualTo(ObjectAdoption.ObjectsRootName), "placed under World/Objects");
                var obj = placed[i].GetComponent<WorldObject>();
                Assert.That(obj.Grounded && obj.TryGetGroundReference(out _, out _), "grounded, with a ground reference");
                Assert.That(t.position.y, Is.EqualTo(5f).Within(0.1f), "on the ground");
                Assert.That(Vector3.Angle(t.up, Vector3.up), Is.LessThanOrEqualTo(10.01f), "tilt within 10°");
                Vector3 s = t.localScale;
                Assert.That(s.x, Is.InRange(0.5f, 2f), "scale within the range");
                Assert.That(s.y, Is.EqualTo(s.x).Within(1e-4f), "uniform");
                minScale = Mathf.Min(minScale, s.x);
                maxScale = Mathf.Max(maxScale, s.x);
                yaws.Add(Mathf.RoundToInt(t.eulerAngles.y));
                boulders += PrefabUtility.GetCorrespondingObjectFromSource(placed[i]) == big ? 1 : 0;
                for (int j = 0; j < i; j++)
                {
                    Vector3 d = t.position - placed[j].transform.position;
                    Assert.That(new Vector2(d.x, d.z).magnitude, Is.GreaterThanOrEqualTo(1.5f - 1e-3f), "minimum spacing");
                }
            }

            Assert.That(yaws.Count, Is.GreaterThan(placed.Count * 8 / 10), "random yaw");
            Assert.That(maxScale - minScale, Is.GreaterThan(1f), "scale spread over the range");
            Assert.That(boulders, Is.InRange(placed.Count * 6 / 10, placed.Count * 9 / 10), "weights 3 : 1");
            Debug.Log($"T-31 stroke: {placed.Count} rocks, {boulders} boulders, scale {minScale:0.00} to {maxScale:0.00}, {yaws.Count} distinct yaws.");

            Undo.PerformUndo();
            Assert.That(placed.TrueForAll(go => go == null), "one undo removes the whole stroke");
        }

        [Test]
        public void TerrainEditsUnderAGroundedRockListItAndSnapToGroundFixesIt()
        {
            AuthoringContext context = OpenWorld(out WorldAuthoring world);
            GameObject prefab = Rock("Rock");
            Assert.That(ObjectPlacement.GroundBelow(context, _raycaster, new Vector3(30f, 0f, 30f), out PlacementHit hit));
            GameObject rock = ObjectPlacement.Place(context, _raycaster, world, prefab, hit, TransformVariation.Default, 7u, true, false);
            Assert.That(ObjectPlacement.GroundBelow(context, _raycaster, new Vector3(34f, 0f, 30f), out PlacementHit hit2));
            GameObject dropped = ObjectPlacement.Place(context, _raycaster, world, prefab, hit2, TransformVariation.Default, 8u, false, false);
            Vector3 before = rock.transform.position;

            var scope = new NativeScope("T31Sculpt");
            var runner = new FieldOpRunner(scope);
            try
            {
                FieldUndoStack undo = FieldUndoStack.Of(context);
                GroundingService grounding = GroundingService.Of(context);
                Sculpt(context, runner, undo, new float3(32f, 5f, 30f), BrushOpMode.Lower);
                Assert.That(rock.transform.position, Is.EqualTo(before), "never moved silently");
                Assert.That(grounding.Issues.Count, Is.EqualTo(1), "only the grounded rock is listed");
                GroundingIssue issue = grounding.Issues[0];
                Assert.That(issue.Object.gameObject, Is.SameAs(rock));
                Assert.That(issue.Floating, "it floats");
                Assert.That(dropped.GetComponent<WorldObject>().Grounded, Is.False);

                Assert.That(grounding.Fix(new[] { issue.Object }), Is.EqualTo(1));
                Assert.That(ObjectPlacement.GroundBelow(context, _raycaster, rock.transform.position, out PlacementHit ground));
                Assert.That(rock.transform.position.y, Is.EqualTo(ground.Point.y).Within(0.05f), "Snap to ground puts it back on the ground");
                Assert.That(grounding.Issues.Count, Is.Zero, "the list is empty");
                Debug.Log($"T-31 grounding: floating {-issue.Delta:0.00} m after the stroke, snapped to {rock.transform.position.y:0.00} m.");

                // Raise the ground over it: buried; the Snap to ground command for a selection lifts it onto the surface.
                Sculpt(context, runner, undo, new float3(32f, 2f, 30f), BrushOpMode.Raise);
                Assert.That(grounding.Issues.Count, Is.EqualTo(1));
                Assert.That(grounding.Issues[0].Floating, Is.False, "buried");
                Assert.That(ObjectPlacement.SnapToGround(context, _raycaster, new[] { rock }), Is.EqualTo(1));
                Assert.That(ObjectPlacement.GroundBelow(context, _raycaster, rock.transform.position, out ground));
                Assert.That(rock.transform.position.y, Is.EqualTo(ground.Point.y).Within(0.05f), "on the raised ground");
            }
            finally
            {
                runner.Dispose();
                scope.Dispose();
            }
        }

        [Test]
        public void ClearFoliageUnderEmptiesTheFootprintAndKeepsPaintingOut()
        {
            AuthoringContext context = OpenWorld(out WorldAuthoring world);
            var grass = ScriptableObject.CreateInstance<FoliageType>();
            grass.AddVariant(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/PolyG/Low Poly Nature Pack - Lite/Prefabs/Vegetation/Grass_01.prefab"));
            try
            {
                int typeId = context.Foliage.Types.GetOrAdd(grass);
                int total = 0;
                for (float x = 50f; x <= 70f; x += 1f)
                {
                    for (float z = 50f; z <= 70f; z += 1f)
                    {
                        context.Foliage.Add(new float3(x, 5f, z), typeId, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), (uint)(x * 100 + z));
                        total++;
                    }
                }

                GameObject prefab = Rock("Hut");
                Assert.That(ObjectPlacement.GroundBelow(context, _raycaster, new Vector3(60f, 0f, 60f), out PlacementHit hit));
                GameObject hut = ObjectPlacement.Place(context, _raycaster, world, prefab, hit, TransformVariation.Default, 3u, true, true);
                hut.transform.localScale = new Vector3(4f, 2f, 4f);
                int removed = ObjectPlacement.ClearFoliageUnder(context, new[] { hut });
                Assert.That(removed, Is.InRange(16, 36), "the 4 × 4 m footprint is cleared");
                Assert.That(Count(context, new Vector3(58.5f, 0f, 58.5f), new Vector3(61.5f, 0f, 61.5f)), Is.Zero, "nothing left under the hut (edges are on the footprint border)");
                Assert.That(Count(context, new Vector3(50f, 0f, 50f), new Vector3(70f, 0f, 70f)), Is.EqualTo(total - removed), "the rest stays");

                using (var buffer = new FoliageVolumeBuffer(_scope))
                {
                    FoliageScatterCommands.CollectExclusions(buffer);
                    Assert.That(buffer.Count, Is.EqualTo(1), "the hut's footprint keeps painting and scatter out");
                    Assert.That(buffer.AsSet().ContainsAny(new float3(60f, 5f, 60f)), "at its centre");
                    Assert.That(buffer.AsSet().ContainsAny(new float3(64f, 5f, 60f)), Is.False, "not beyond it");
                }

                // The clearing joins the placement's undo group (the foliage itself was added outside the undo stack here;
                // undoing a clear is covered by the T-28 Clear Inside tests, which share the code path).
                Undo.PerformUndo();
                Assert.That(hut == null, "one undo removes the hut together with its clearing");
            }
            finally
            {
                Object.DestroyImmediate(grass);
            }
        }

        private static int Count(AuthoringContext context, Vector3 min, Vector3 max)
        {
            int n = 0;
            foreach (int2 t in context.Foliage.SortedTiles())
            {
                FoliageTile tile = context.Foliage.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    float3 p = tile.GetPosition(i);
                    n += p.x >= min.x - 1e-3f && p.x <= max.x + 1e-3f && p.z >= min.z - 1e-3f && p.z <= max.z + 1e-3f ? 1 : 0;
                }
            }

            return n;
        }

        private static void Sculpt(AuthoringContext context, FieldOpRunner runner, FieldUndoStack undo, float3 center, BrushOpMode mode)
        {
            var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = center, Rotation = quaternion.identity, Extents = 8f };
            shape.SetConstantFalloff(1f);
            undo.BeginRecording();
            for (int i = 0; i < 4; i++)
            {
                runner.Apply(context.Field, BrushOp.Create(shape, mode, 1f, context.Field.VoxelSize), undo);
            }

            Assert.That(undo.EndRecording(mode.ToString()), Is.True);
        }

        private static GameObject Rock(string name)
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.position = new Vector3(0f, 0.5f, 0f);
            var root = new GameObject(name);
            cube.transform.SetParent(root.transform, true);
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, Folder + "/" + name + ".prefab");
            Object.DestroyImmediate(root);
            return prefab;
        }

        private static AuthoringContext OpenWorld(out WorldAuthoring world)
        {
            WorldCreator.Create(new WorldCreationSettings
            {
                Name = "PlacementWorld", Folder = Folder, TileSize = 64, TileCount = new int2(2, 2), StartState = WorldStartState.Flat, BaseHeight = 5f,
            });
            world = Object.FindAnyObjectByType<WorldAuthoring>();
            Assert.That(world, Is.Not.Null, "world root");
            AuthoringContext context = EditorWorldHost.Refresh(world);
            Assert.That(context, Is.Not.Null);
            return context;
        }
    }
}
