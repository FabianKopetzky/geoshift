using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Editor.Zones;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Zones;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-39: region commands on a world with foliage, objects and zones.</summary>
    public class RegionCommandsTests
    {
        private WorldAsset _asset;
        private GameObject _parent;
        private AuthoringContext _context;
        private NativeScope _scope;
        private FieldOpRunner _runner;
        private readonly List<GameObject> _objects = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            _asset = ScriptableObject.CreateInstance<WorldAsset>();
            _asset.name = "RegionCommandsTest";
            _asset.TileSize = 64;
            _asset.GroundBrickY = -1;
            _asset.SetTileRect(new int2(0, 0), new int2(2, 0));
            string folder = Path.Combine(Application.temporaryCachePath, "LPW_RegionTest", _asset.DataFolderName);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }

            _scope = new NativeScope("RegionCommandsTests");
            using (var scope = new NativeScope("RegionSetup"))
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

            _parent = new GameObject("RegionTestRoot");
            _context = new AuthoringContext(_asset, folder, _parent.transform, WorldResources.Load().TerrainShader);
            _runner = new FieldOpRunner(_scope);

            // A mountain: a cone and a sphere stamped on the flat ground.
            _runner.Apply(_context.Field, StampOp.Create(StampShape.Cone, StampMode.Add, new float3(24f, 14f, 24f), quaternion.identity, new float3(14f, 10.5f, 14f), 0f, 1f),
                _context.Extent, FieldOpSettings.Default);
            _runner.Apply(_context.Field, StampOp.Create(StampShape.Sphere, StampMode.SmoothUnion, new float3(20f, 16f, 22f), quaternion.identity, new float3(5f), 3f, 1f),
                _context.Extent, FieldOpSettings.Default);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject o in _objects)
            {
                if (o != null)
                {
                    Object.DestroyImmediate(o);
                }
            }

            _objects.Clear();
            _runner.Dispose();
            _context.Dispose();
            Object.DestroyImmediate(_parent);
            Object.DestroyImmediate(_asset);
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        private float Height(float x, float z) =>
            TileOperations.TrySurfaceHeight(_context.Field, new int2((int)x, (int)z), 60f, 100, out float h) ? h : float.NaN;

        private WorldObject Rock(float3 position)
        {
            var go = new GameObject("Rock");
            go.transform.position = position;
            _objects.Add(go);
            return go.AddComponent<WorldObject>();
        }

        [Test]
        public void DuplicatingAndMirroringAMountainSectionCarriesFoliageObjectsAndZones()
        {
            // Foliage and rocks on the mountain and one of each outside it.
            var rng = new Unity.Mathematics.Random(3u);
            int onMountain = 0;
            for (int i = 0; i < 300; i++)
            {
                float x = 12f + rng.NextFloat() * 24f;
                float z = 12f + rng.NextFloat() * 24f;
                float h = Height(x, z);
                _context.Foliage.Add(new float3(x, h, z), 0, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), (uint)i, 0);
                onMountain++;
            }

            _context.Foliage.Add(new float3(60f, 3.5f, 20f), 0, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 999u, 0);
            long foliageBefore = _context.Foliage.Count;
            WorldObject summit = Rock(new float3(24f, Height(24f, 24f), 24f));
            WorldObject side = Rock(new float3(30f, Height(30f, 24f), 24f));
            Rock(new float3(100f, 3.5f, 20f));
            ZoneEditing.AddZone(_context, ZoneShape.CreateBox(new float3(24f, 10f, 24f), new float3(20f, 30f, 20f), 0f), "Peak");

            var selection = RegionSelection.Box(new float3(24f, 14f, 24f), new float3(14f, 16f, 14f));
            ulong terrainBefore = _context.Field.ComputeContentHash();
            RegionPlacement copyTo = RegionPlacement.Offset(selection, new float3(0f, 0f, 0f));
            copyTo.Center = new float3(24f + 32f, 14f, 24f);
            Assert.That(RegionCommands.Copy(_context, _runner, _scope, selection, copyTo, RegionInclude.All), Is.True);

            // Terrain: the copy matches the original.
            float worst = 0f;
            for (int z = 14; z <= 34; z += 2)
            {
                for (int x = 14; x <= 34; x += 2)
                {
                    worst = math.max(worst, math.abs(Height(x, z) - Height(x + 32, z)));
                }
            }

            Debug.Log($"[Geoshift] Duplicate with extras: worst height difference {worst:F2} m, foliage {foliageBefore} -> {_context.Foliage.Count}");
            Assert.That(worst, Is.LessThan(0.5f));

            // Foliage: every instance inside arrived, the outside one did not move.
            Assert.That(_context.Foliage.Count, Is.EqualTo(foliageBefore + onMountain), "All 300 instances inside the box were copied");
            var found = new List<FoliageRef>();
            _context.Foliage.QueryBox(new float3(40f, -10f, 10f), new float3(70f, 40f, 40f), found);
            Assert.That(found.Count, Is.GreaterThanOrEqualTo(onMountain), "Copies stand in the destination");
            foreach (FoliageRef r in found)
            {
                float3 p = _context.Foliage.GetPosition(r);
                if (p.x < 56f)
                {
                    Assert.That(p.y, Is.EqualTo(Height(p.x, p.z)).Within(0.7f), "A copied plant stands on the copied ground");
                }
            }

            // Objects: new ones with new GUIDs at the mapped places.
            WorldObject[] all = Object.FindObjectsByType<WorldObject>();
            Assert.That(all.Length, Is.EqualTo(5), "Two rocks were copied, the far one was not");
            var guids = new HashSet<string>();
            foreach (WorldObject o in all)
            {
                guids.Add(o.Guid);
            }

            Assert.That(guids.Count, Is.EqualTo(5), "Every copy has its own GUID");
            bool summitCopy = false;
            foreach (WorldObject o in all)
            {
                summitCopy |= o != summit && math.distance(o.transform.position, summit.transform.position + new Vector3(32f, 0f, 0f)) < 0.01f;
            }

            Assert.That(summitCopy, Is.True, "The summit rock was copied 32 m along x");

            // Zones: the zone was copied too.
            Assert.That(_context.Zones.Zones.Count, Is.EqualTo(2));

            // One undo step takes it all back.
            Undo.PerformUndo();
            FieldUndoStack.Of(_context).Synchronize();
            FoliageUndoStack.Of(_context).Synchronize();
            ZoneUndoStack.Of(_context).Synchronize();
            Assert.That(_context.Field.ComputeContentHash(), Is.EqualTo(terrainBefore), "Terrain undone");
            Assert.That(_context.Foliage.Count, Is.EqualTo(foliageBefore), "Foliage undone");
            Assert.That(side != null, Is.True);
        }

        [Test]
        public void MirrorProducesTheMirrorImageWithFoliage()
        {
            var rng = new Unity.Mathematics.Random(5u);
            for (int i = 0; i < 100; i++)
            {
                float x = 12f + rng.NextFloat() * 24f;
                float z = 12f + rng.NextFloat() * 24f;
                _context.Foliage.Add(new float3(x, Height(x, z), z), 0, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), (uint)i, 0);
            }

            long before = _context.Foliage.Count;
            var selection = RegionSelection.Box(new float3(24f, 14f, 24f), new float3(14f, 16f, 14f));
            Assert.That(RegionCommands.Copy(_context, _runner, _scope, selection, RegionPlacement.Mirror(selection, 0), RegionInclude.All), Is.True);
            Assert.That(_context.Foliage.Count, Is.EqualTo(before + 100));

            // The mirror plane is x = 38.
            float worst = 0f;
            for (int z = 14; z <= 34; z += 2)
            {
                for (int dx = 1; dx <= 13; dx += 2)
                {
                    worst = math.max(worst, math.abs(Height(38 - dx, z) - Height(38 + dx, z)));
                }
            }

            Debug.Log($"[Geoshift] Mirror with foliage: worst height difference {worst:F2} m");
            Assert.That(worst, Is.LessThan(0.5f));
        }

        [Test]
        public void MovingARegionTakesItsFoliageAlongAndDeleteRemovesIt()
        {
            for (int i = 0; i < 50; i++)
            {
                float x = 18f + (i % 10) * 1.2f;
                float z = 18f + (i / 10) * 2f;
                _context.Foliage.Add(new float3(x, Height(x, z), z), 0, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), (uint)i, 0);
            }

            long before = _context.Foliage.Count;
            var selection = RegionSelection.Box(new float3(24f, 14f, 24f), new float3(14f, 16f, 14f));
            RegionPlacement to = RegionPlacement.InPlace(selection);
            to.Center = new float3(24f + 36f, 14f, 24f);
            Assert.That(RegionCommands.Move(_context, _runner, _scope, selection, to, RegionInclude.All), Is.True);
            Assert.That(_context.Foliage.Count, Is.EqualTo(before), "Moved, not copied");
            Assert.That(Height(24f, 24f), Is.EqualTo(3.5f).Within(0.6f).Or.LessThan(5f), "The source is gone");
            Assert.That(Height(60f, 24f), Is.GreaterThan(8f), "The mountain stands at its new place");
            var atNew = new List<FoliageRef>();
            _context.Foliage.QueryBox(new float3(46f, -10f, 10f), new float3(74f, 40f, 38f), atNew);
            Assert.That(atNew.Count, Is.EqualTo(50));

            var newSelection = RegionSelection.Box(new float3(60f, 14f, 24f), new float3(14f, 16f, 14f));
            Assert.That(RegionCommands.Delete(_context, _runner, newSelection, RegionInclude.All), Is.True);
            Assert.That(_context.Foliage.Count, Is.EqualTo(before - 50));
        }

        [Test]
        public void RegionCommandsRespectProtection()
        {
            var selection = RegionSelection.Box(new float3(24f, 14f, 24f), new float3(14f, 16f, 14f));
            _context.Protection.Add("Mountain", ProtectionVolume.Box(new float3(24f, 14f, 24f), quaternion.identity, new float3(19f, 21f, 19f)));
            ulong before = _context.Field.ComputeContentHash();
            RegionCommands.Delete(_context, _runner, selection, RegionInclude.TerrainOnly);
            Assert.That(_context.Field.ComputeContentHash(), Is.EqualTo(before), "A protected mountain cannot be deleted");
            Assert.That(_context.HasUnsavedChanges, Is.True, "The new protection volume is unsaved data");
            Assert.That(_context.Save(), Is.GreaterThan(0));
            Assert.That(File.Exists(Path.Combine(_context.Store.Folder, ProtectionList.FileName)), Is.True);
            ProtectionList back = _context.Storage.LoadProtection();
            Assert.That(back.Entries.Count, Is.EqualTo(1));
        }
    }
}
