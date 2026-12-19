using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Objects;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Wind;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-33 review gate (edit mode, a real bake): chopping a Merged tree and a foliage tree keeps them chopped across
    /// chunk unload and reload and across a snapshot restored in a new world session; the coarse lookup matches the true
    /// height within one voxel; the object index answers for unloaded chunks; snapshots round-trip through JSON and binary;
    /// removals of re-baked chunks are matched again by position.
    /// </summary>
    public class WorldStateTests
    {
        private const float HalfSize = 120f;
        private const float Hills = 20f;
        private static readonly float3 Home = new float3(40f, 0f, 40f);

        private NativeScope _scope;
        private string _root;
        private Material _material;
        private readonly List<UnityEngine.Object> _destroy = new List<UnityEngine.Object>();
        private readonly List<WorldInstance> _worlds = new List<WorldInstance>();

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("T33Test");
            _root = Path.Combine(Path.GetTempPath(), "LPW_T33_" + Guid.NewGuid().ToString("N"));
            _material = Track(new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "T33 Bark" });
        }

        [TearDown]
        public void TearDown()
        {
            foreach (WorldInstance w in _worlds)
            {
                w.Dispose();
            }

            _worlds.Clear();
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
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        [Test]
        public void AChoppedTreeStaysChoppedAcrossReloadAndASnapshotRestoredInANewSession()
        {
            BakeWorld(out WorldAsset asset, out string archive, out string oak, out string shed, out FoliageType tree);
            WorldInstance world = Load(asset, archive, null, out PointInterestSource viewer);
            ulong oakKey = WorldObject.KeyOf(oak), shedKey = WorldObject.KeyOf(shed);

            Assert.That(world.Objects.TryGetObject(oak, out WorldObjectInfo info), "the oak is in the object index");
            Assert.That(info.Mode, Is.EqualTo(ObjectBatchMode.Merged), "a unique object is merged");
            Assert.That(info.IsLoaded && info.IsEnabled);
            Assert.That(world.ObjectLayer.IsDrawn(oakKey) && world.ObjectLayer.IsDrawn(shedKey), "both merged objects are drawn");
            Assert.That(world.ObjectCollisionLayer.HasEnabledColliders(oakKey), "the oak collides");

            // Chop the oak and a foliage tree.
            var hits = new List<FoliageHit>();
            Assert.That(world.Foliage.QueryFoliage((Vector3)Home, 40f, tree, hits), Is.GreaterThan(0), "foliage trees around");
            FoliageHit felled = hits[0];
            int before = hits.Count;
            Assert.That(world.FoliageCollisionLayer.HasEnabledCollider(felled.Chunk, felled.Index), "the foliage tree collides");
            var events = new List<string>();
            world.Events.OnObjectEnabledChanged += (g, e) => events.Add("object " + e);
            world.Events.OnFoliageChanged += (id, removed) => events.Add("foliage " + removed);
            Assert.That(world.Objects.SetEnabled(oak, false));
            Assert.That(world.Foliage.Remove(felled.Id));
            Assert.That(events, Is.EqualTo(new[] { "object False", "foliage True" }));
            AssertChopped(world, oakKey, shedKey, felled, tree, before, "right after chopping");

            // Unload everything, come back.
            viewer.Position = new float3(5000f, 0f, 5000f);
            Settle(world);
            Assert.That(world.ObjectLayer.ActiveChunkCount + world.FoliageLayer.ActiveChunkCount, Is.Zero, "everything unloaded");
            Assert.That(world.Objects.TryGetObject(oak, out info) && !info.IsLoaded && !info.IsEnabled, "the index still knows the chopped oak");
            viewer.Position = Home;
            Settle(world);
            AssertChopped(world, oakKey, shedKey, felled, tree, before, "after unload and reload");

            // Save, end the session, load a new world with the snapshot.
            WorldStateSnapshot snapshot = world.State.Capture();
            string json = snapshot.ToJson();
            byte[] binary = snapshot.ToBytes();
            Assert.That(snapshot.Objects.Count, Is.EqualTo(1));
            Assert.That(snapshot.Foliage.Count, Is.EqualTo(1));
            WorldStateSnapshot fromBinary = WorldStateSnapshot.FromBytes(binary);
            Assert.That(fromBinary.ToJson(), Is.EqualTo(json), "JSON and binary carry the same state");
            world.Dispose();
            _worlds.Remove(world);

            WorldInstance next = Load(asset, archive, WorldStateSnapshot.FromJson(json), out _);
            AssertChopped(next, oakKey, shedKey, felled, tree, before, "in a new session restored from the snapshot");

            // Regrow both: the oak's triangles come back from its chunk's blob, the tree's chunk is rebuilt in the background.
            Assert.That(next.Objects.SetEnabled(oak, true));
            Assert.That(next.Foliage.Restore(felled.Id));
            Settle(next);
            Assert.That(next.ObjectLayer.PendingPatches, Is.Zero);
            Assert.That(next.ObjectLayer.IsDrawn(oakKey), "the oak is drawn again");
            Assert.That(next.ObjectCollisionLayer.HasEnabledColliders(oakKey), "and collides");
            hits.Clear();
            next.Foliage.QueryFoliage((Vector3)Home, 40f, tree, hits);
            Assert.That(hits.Count, Is.EqualTo(before), "the foliage tree is back");
            Assert.That(next.FoliageCollisionLayer.HasEnabledCollider(felled.Chunk, felled.Index));
            Assert.That(next.State.Capture().Objects.Count + next.State.Capture().Foliage.Count, Is.Zero, "nothing left to save");
            Debug.Log($"[Geoshift] T-33 chop: Merged oak and foliage tree {felled.Id} stayed chopped across unload/reload and a new session " +
                      $"(snapshot {json.Length} B JSON, {binary.Length} B binary); both regrew.");
        }

        [Test]
        public void ApproximateHeightMatchesTheFieldWithinOneVoxelAndObjectQueriesCoverUnloadedChunks()
        {
            BakeWorld(out WorldAsset asset, out string archive, out string oak, out _, out _);
            WorldInstance world = Load(asset, archive, null, out PointInterestSource viewer);
            viewer.Position = new float3(-100f, 0f, -100f);
            Settle(world);
            Assert.That(world.Terrain.HasCoarseData);
            Assert.That(world.Terrain.IsPositionLoaded((Vector3)Home), Is.False, "the oak's chunk is not loaded");

            // Heights against the generating source, loaded or not.
            SyntheticTerrainSource source = Source();
            float worst = 0f;
            int samples = 0, approximateGround = 0;
            try
            {
                var rng = new Unity.Mathematics.Random(33u);
                for (int i = 0; i < 2000; i++)
                {
                    // Two coarse cells inside the generated field: its last corners lie on the field's cut-off edge.
                    float2 xz = rng.NextFloat2(-HalfSize + 8f, HalfSize - 8f);
                    float h = world.Terrain.GetApproximateHeight(xz.x, xz.y);
                    Assert.That(float.IsNaN(h), Is.False, "a height everywhere on the terrain");
                    worst = math.max(worst, math.abs(h - source.Height(xz)));
                    samples++;
                    if (world.Terrain.TryGetGroundPosition(xz.x, xz.y, 200f, out Vector3 ground) && !world.Terrain.IsPositionLoaded(ground))
                    {
                        approximateGround += math.abs(ground.y - h) < 1e-4f ? 1 : 0;
                    }
                }
            }
            finally
            {
                source.Dispose();
            }

            Assert.That(worst, Is.LessThanOrEqualTo(1f), "within one voxel (1 m)");
            Assert.That(approximateGround, Is.GreaterThan(1000), "ground positions in unloaded chunks come from the coarse lookup");
            Assert.That(world.Terrain.GetApproximateSurface(Home.x, Home.z).MaterialIndex, Is.EqualTo(SyntheticTerrainSource.GrassMaterial), "the top-layer material");
            Assert.That(float.IsNaN(world.Terrain.GetApproximateHeight(900f, 900f)), "no height outside the world");

            // A ray into the unloaded oak area hits the coarse surface.
            var ray = new Ray(new Vector3(Home.x, 200f, Home.z), Vector3.down);
            Assert.That(world.Terrain.TryRaycast(ray, 500f, out WorldRaycastHit hit), "the ray hits");
            Assert.That(hit.IsPrecise, Is.False, "approximately, the chunk is not loaded");
            Assert.That(hit.Point.y, Is.EqualTo(world.Terrain.GetApproximateHeight(Home.x, Home.z)).Within(0.05f));

            // The object index: the oak and its neighbours are found although their chunk is not loaded.
            var found = new List<WorldObjectInfo>();
            Assert.That(world.Objects.FindObjectsInRadius((Vector3)Home, 12f, found), Is.GreaterThanOrEqualTo(2));
            WorldObjectInfo oakInfo = found.Find(o => o.Guid == oak);
            Assert.That(oakInfo.Guid, Is.EqualTo(oak), "the oak is found");
            Assert.That(oakInfo.IsLoaded, Is.False, "from data, not from a loaded chunk");
            Assert.That(world.Objects.FindObjectsInRadius(new Vector3(-100f, 0f, 100f), 5f, found), Is.Zero, "nothing where nothing stands");
            Assert.That(world.Objects.SetEnabled(oak, false), "objects in unloaded chunks can be disabled too");
            viewer.Position = Home;
            Settle(world);
            Assert.That(world.ObjectLayer.IsDrawn(WorldObject.KeyOf(oak)), Is.False, "and load disabled");
            Debug.Log($"[Geoshift] T-33 coarse: {samples} samples, worst error {worst:F3} m (1 m voxels), {world.Terrain.Coarse.ChunkCount} chunks, " +
                      $"{world.Terrain.Coarse.Bytes / 1024f:F1} KiB resident; index of {world.Objects.Count} objects answered for an unloaded chunk.");
        }

        [Test]
        public void RemovalsOfARebakedChunkAreMatchedAgainByTypeAndPosition()
        {
            var instances = new NativeArray<FoliageInstance>(5, Allocator.Temp);
            var quantizer = new FoliageQuantizer { Origin = float3.zero, StepXZ = 0.01f, StepY = 0.01f };
            for (int i = 0; i < instances.Length; i++)
            {
                instances[i] = new FoliageInstance
                {
                    PositionX = (ushort)(100 * i + 100), PositionY = 100, PositionZ = 100, TypeVariant = FoliageInstance.MakeTypeVariant(i == 3 ? 1 : 0, 0),
                };
            }

            var removals = new NativeList<FoliageRemoval>(Allocator.Temp);
            var matched = new NativeList<int>(Allocator.Temp);
            var skip = new NativeList<byte>(Allocator.Temp);
            try
            {
                // Same bake: index 1 is the instance at x = 2 m.
                removals.Add(new FoliageRemoval { Index = 1, Type = 0, Position = new float3(2f, 1f, 1f) });
                // Re-baked: the instance at x = 3 m moved from index 1 to index 2 (an instance was added before it).
                removals.Add(new FoliageRemoval { Index = 1, Type = 0, Position = new float3(3.1f, 1f, 1f) });
                // Re-baked: nothing of type 0 near x = 40 m any more.
                removals.Add(new FoliageRemoval { Index = 4, Type = 0, Position = new float3(40f, 1f, 1f) });
                // Type differs at the index (type 1 at index 3), nearest type-0 instance within 0.5 m: index 4 at x = 5 m.
                removals.Add(new FoliageRemoval { Index = 3, Type = 0, Position = new float3(4.8f, 1f, 1f) });
                FoliageRemovals.Match(instances, quantizer, removals, matched, skip);
                Assert.That(matched.AsArray().ToArray(), Is.EqualTo(new[] { 1, 2, -1, 4 }));
                Assert.That(skip[1] + skip[2] + skip[4], Is.EqualTo(3));
                Assert.That(skip[0] + skip[3], Is.Zero);

                var store = new FoliageRemovals();
                var chunk = new ChunkCoord(0, 0);
                for (int i = 0; i < removals.Length; i++)
                {
                    store.Add(chunk, removals[i]);
                }

                Assert.That(store.Count, Is.EqualTo(3), "index 1 is stored once");
                store.ApplyMatches(chunk, removals, matched);
                Assert.That(store.Contains(chunk, 1) && store.Contains(chunk, 4) && !store.Contains(chunk, 3), "moved to the matched indices");
            }
            finally
            {
                instances.Dispose();
                removals.Dispose();
                matched.Dispose();
                skip.Dispose();
            }
        }

        private static void AssertChopped(WorldInstance world, ulong oak, ulong shed, FoliageHit felled, FoliageType tree, int before, string when)
        {
            Assert.That(world.ObjectLayer.IsDrawn(oak), Is.False, "the oak is not drawn " + when);
            Assert.That(world.ObjectLayer.IsDrawn(shed), "its merged neighbour still is " + when);
            Assert.That(world.ObjectCollisionLayer.HasEnabledColliders(oak), Is.False, "the oak does not collide " + when);
            var hits = new List<FoliageHit>();
            world.Foliage.QueryFoliage((Vector3)Home, 40f, tree, hits);
            Assert.That(hits.Count, Is.EqualTo(before - 1), "one foliage tree less " + when);
            Assert.That(hits.Exists(h => math.distance(h.Position, felled.Position) < 0.01f), Is.False, "the felled tree is gone " + when);
            Assert.That(world.FoliageCollisionLayer.HasEnabledCollider(felled.Chunk, felled.Index), Is.False, "its collider is off " + when);
            Assert.That(world.Foliage.IsRemoved(felled.Id), when);
        }

        private WorldInstance Load(WorldAsset asset, string archive, WorldStateSnapshot state, out PointInterestSource viewer)
        {
            var options = new WorldLoadOptions
            {
                InitialPosition = Home, ContainerMode = WorldContainerMode.ActiveScene, HideFlags = HideFlags.DontSave, Prewarm = false, State = state,
                Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 100f, TerrainCollision = 80f, Foliage = 100f } },
            };
            var world = new WorldInstance(asset, ChunkArchive.Open(archive), options);
            _worlds.Add(world);
            world.Runner.enabled = false;
            viewer = world.AddInterest(Home);
            Settle(world);
            return world;
        }

        private static void Settle(WorldInstance world)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int idle = 0;
            while (idle < 5 && clock.Elapsed.TotalSeconds < 60)
            {
                world.Tick();
                bool busy = world.ObjectLayer != null && world.ObjectLayer.PendingPatches > 0;
                busy |= world.FoliageLayer != null && world.FoliageLayer.ReloadsInFlight > 0;
                for (int l = 0; l < world.Streamer.LayerCount; l++)
                {
                    busy |= world.Streamer.IsScanPending(l) || world.Streamer.GetQueueLength(l) > 0 || world.Streamer.CountInState(l, ChunkState.Loading) > 0 ||
                            world.Streamer.CountInState(l, ChunkState.Ready) > 0;
                }

                idle = busy ? 0 : idle + 1;
                System.Threading.Thread.Sleep(1);
            }

            Assert.That(idle, Is.GreaterThanOrEqualTo(5), "streaming settled");
        }

        private static SyntheticTerrainSource Source()
        {
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(16u, HalfSize, 0, Allocator.Persistent);
            source.SolidGround = true;
            source.GroundY = -8f;
            source.HillAmplitude = Hills;
            return source;
        }

        private void BakeWorld(out WorldAsset asset, out string archive, out string oak, out string shed, out FoliageType tree)
        {
            var grid = new ChunkGrid(1f, 3, 64f);
            SyntheticTerrainSource source = Source();
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1 << 15, source.GroundBrickY(1f, FieldConstants.BrickSize),
                SyntheticTerrainSource.RockMaterial);
            TileExtent extent = TileExtent.Create(16, Allocator.Persistent);
            FoliageGrid foliage = null;
            try
            {
                FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                for (int z = -1; z <= 0; z++)
                {
                    for (int x = -1; x <= 0; x++)
                    {
                        extent.Tiles.Add(new int2(x, z));
                    }
                }

                // Objects: two unique pieces merged into the chunk at (40, 40) and five instanced rocks.
                Mesh trunk = BoxMesh(new Vector3(2f, 8f, 2f)), hut = BoxMesh(new Vector3(4f, 3f, 4f)), rock = BoxMesh(Vector3.one);
                var objects = new List<WorldObject>
                {
                    Place(Piece("Oak", trunk, true), new float2(Home.x, Home.z), source),
                    Place(Piece("Shed", hut, true), new float2(Home.x + 8f, Home.z + 2f), source),
                };
                for (int i = 0; i < 5; i++)
                {
                    objects.Add(Place(Piece("Rock " + i, rock, true), new float2(-60f + 9f * i, 30f), source));
                }

                oak = objects[0].Guid;
                shed = objects[1].Guid;
                var registry = Track(ScriptableObject.CreateInstance<WorldObjectRegistry>());
                ObjectCollector.Collect(objects, grid, registry);

                // Foliage: collidable trees.
                GameObject treePrefab = Track(new GameObject("T33 Tree"));
                treePrefab.AddComponent<MeshFilter>().sharedMesh = trunk;
                treePrefab.AddComponent<MeshRenderer>().sharedMaterial = Track(new Material(WorldResources.Load().FoliageShader));
                tree = Track(ScriptableObject.CreateInstance<FoliageType>());
                tree.name = "T33 Tree";
                tree.AddVariant(treePrefab);
                tree.WindMode = WindMode.Tree;
                tree.Collision = FoliageCollisionMode.Capsule;
                asset = Track(ScriptableObject.CreateInstance<WorldAsset>());
                asset.name = "T33 World";
                asset.ObjectRegistry = registry;
                asset.RegisterFoliageType(tree);
                foliage = new FoliageGrid(_scope, 128f, new FoliageTypeTable(asset.FoliageTypes));
                FoliageTestData.Generate(foliage, 600, new float2(-HalfSize, -HalfSize), new float2(HalfSize, HalfSize), 1, 33u, 1);

                string cache = Path.Combine(_root, "bake");
                var context = new BakeContext
                {
                    Name = "T33", Field = field, Extent = extent, Grid = grid, Jitter = 0.5f, Seed = 7u, Objects = registry, Foliage = foliage,
                    FoliageTypes = asset.FoliageTypes,
                };
                using (var baker = new WorldBaker(context, cache))
                {
                    baker.RunToCompletion();
                }

                archive = Path.Combine(cache, ArchivePaths.ArchiveFileName);
            }
            finally
            {
                foliage?.Dispose();
                extent.Dispose();
                field.Dispose();
                source.Dispose();
            }
        }

        private static WorldObject Place(GameObject go, float2 xz, SyntheticTerrainSource source)
        {
            float half = go.GetComponent<MeshFilter>().sharedMesh.bounds.extents.y;
            go.transform.position = new Vector3(xz.x, source.Height(xz) + half, xz.y);
            return go.GetComponent<WorldObject>();
        }

        private GameObject Piece(string name, Mesh mesh, bool collider)
        {
            var go = Track(new GameObject(name));
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = _material;
            if (collider)
            {
                go.AddComponent<BoxCollider>();
            }

            go.AddComponent<WorldObject>().EnsureGuid();
            return go;
        }

        /// <summary>A readable box mesh (24 vertices, outward normals).</summary>
        private Mesh BoxMesh(Vector3 size)
        {
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();
            Vector3 h = size * 0.5f;
            Vector3[] axes = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            foreach (Vector3 n in axes)
            {
                Vector3 u = Mathf.Abs(n.y) > 0.5f ? Vector3.right : Vector3.up;
                Vector3 v = Vector3.Cross(n, u);
                int start = vertices.Count;
                for (int i = 0; i < 4; i++)
                {
                    float su = (i & 1) == 0 ? -1f : 1f, sv = (i & 2) == 0 ? -1f : 1f;
                    vertices.Add(Vector3.Scale(n + u * su + v * sv, h));
                    normals.Add(n);
                }

                bool alongNormal = Vector3.Dot(Vector3.Cross(u, v), n) > 0f;
                triangles.AddRange(alongNormal ? new[] { start, start + 1, start + 2, start + 1, start + 3, start + 2 } : new[] { start, start + 2, start + 1, start + 1, start + 2, start + 3 });
            }

            var mesh = Track(new Mesh { name = "T33 Box" });
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private T Track<T>(T obj) where T : UnityEngine.Object
        {
            _destroy.Add(obj);
            return obj;
        }
    }
}
