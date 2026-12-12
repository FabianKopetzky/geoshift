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
using LowPolyWorldbuilder.Streaming.Colliders;
using LowPolyWorldbuilder.Streaming.Instancing;
using LowPolyWorldbuilder.Wind;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-29: placed objects. Prototypes and the PO-05 heuristic, chunk assignment and streaming (instanced batches per
    /// LOD, merged meshes, objects spanning chunks counted once), collider proxies inside the collision radius only,
    /// collidable foliage, and editor adoption.
    /// </summary>
    public class ObjectPlacementTests
    {
        private static readonly ChunkGrid Grid = new ChunkGrid(1f, 3, 64f);

        private NativeScope _scope;
        private string _root;
        private Material _material;
        private readonly List<UnityEngine.Object> _destroy = new List<UnityEngine.Object>();
        private readonly List<IDisposable> _dispose = new List<IDisposable>();

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("T29Test");
            _root = Path.Combine(Path.GetTempPath(), "LPW_T29_" + Guid.NewGuid().ToString("N"));
            _material = Track(new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "T29 Rock" });
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _dispose.Count - 1; i >= 0; i--)
            {
                _dispose[i].Dispose();
            }

            _dispose.Clear();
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
        public void TwoHundredRockCopiesBakeToOneInstancedBatchPerLod()
        {
            Mesh lod0 = BoxMesh(new Vector3(2f, 1.2f, 1.6f)), lod1 = BoxMesh(new Vector3(1.9f, 1.1f, 1.5f));
            var objects = new List<WorldObject>();
            for (int i = 0; i < 200; i++)
            {
                GameObject rock = LodRock("Rock " + i, lod0, lod1);
                rock.transform.SetPositionAndRotation(new Vector3(-60f + (i % 20) * 6f, 0f, -60f + (i / 20) * 12f), Quaternion.Euler(0f, i * 37f, 0f));
                rock.transform.localScale = Vector3.one * (0.8f + (i % 5) * 0.1f);
                objects.Add(rock.GetComponent<WorldObject>());
            }

            WorldObjectRegistry registry = Collect(objects);
            Assert.That(registry.Prototypes.Count, Is.EqualTo(1), "200 copies of one rock share one prototype");
            Assert.That(registry.Records.Count, Is.EqualTo(200));
            foreach (ObjectRecord r in registry.Records)
            {
                Assert.That(r.Mode, Is.EqualTo(ObjectBatchMode.Instanced), "LOD rocks are instanced");
            }

            ChunkArchive archive = Bake(registry, out BakeStatistics stats);
            Assert.That(stats.ObjectInstances, Is.GreaterThanOrEqualTo(200));
            using (var source = new BakedChunkSource(archive))
            {
                var renderer = new InstanceBatchRenderer(1024, _scope);
                _dispose.Add(renderer);
                var set = new ObjectRenderSet(renderer, WorldResources.Load().FoliageShader);
                _dispose.Add(set);
                set.Build(registry);
                Assert.That(set.GroupCount, Is.EqualTo(1), "one draw group");
                Assert.That(set.GetLodCount(0), Is.EqualTo(2), "with the rock's two LODs");

                var viewer = new PointInterestSource(new float3(0f, 20f, 0f), new LayerRadii { TerrainVisual = 1000f });
                var layer = new ObjectLayer(source, set, null, _scope);
                ChunkStreamer streamer = Streamer(viewer, layer);
                Settle(streamer);
                Assert.That(layer.ResidentInstances, Is.EqualTo(200));
                using (var visible = new NativeList<int>(256, Allocator.Persistent))
                {
                    renderer.Evaluate(viewer.Position, null, 60f, false, visible);
                    Assert.That(visible.Length, Is.EqualTo(200), "every rock is within its draw distance");
                }

                Assert.That(renderer.LastCameraDrawCommands, Is.InRange(1, 2), "one instanced batch per LOD in use");
                Debug.Log($"T-29 rocks: 200 copies, {registry.Prototypes.Count} prototype, {set.GroupCount} group with {set.GetLodCount(0)} LODs, " +
                          $"{renderer.LastCameraDrawCommands} draw commands, {stats.ObjectInstances} chunk records.");
                streamer.Dispose();
            }
        }

        [Test]
        public void ARockLoadsAndUnloadsWithItsChunk()
        {
            GameObject rock = PlainRock("Dropped Rock", BoxMesh(new Vector3(2f, 1f, 2f)), true);
            rock.transform.position = new Vector3(100f, 5f, 30f);
            WorldObjectRegistry registry = Collect(new List<WorldObject> { rock.GetComponent<WorldObject>() });
            Assert.That(registry.Records[0].Mode, Is.EqualTo(ObjectBatchMode.Merged), "a single plain rock is merged into its chunk");
            ChunkArchive archive = Bake(registry, out _);
            Assert.That(ObjectEntries(archive), Is.EqualTo(new[] { new ChunkCoord(new int2(1, 0)) }), "stored in the chunk that holds it");

            using (var source = new BakedChunkSource(archive))
            {
                ObjectRenderSet set = NewSet(registry, out _);
                var viewer = new PointInterestSource(new float3(90f, 10f, 30f), new LayerRadii { TerrainVisual = 60f, TerrainCollision = 30f });
                var layer = new ObjectLayer(source, set, null, _scope);
                var pool = new ColliderProxyPool(null);
                _dispose.Add(pool);
                var collision = new ObjectCollisionLayer(source, registry, pool, _scope);
                ChunkStreamer streamer = Streamer(viewer, layer, collision);
                Settle(streamer);
                Assert.That(layer.ActiveChunkCount, Is.EqualTo(1));
                Assert.That(layer.ActiveMergedRenderers, Is.EqualTo(1), "the merged rock is shown");
                Assert.That(pool.ActiveCount, Is.EqualTo(1), "its collider is active");

                viewer.Position = new float3(3000f, 10f, 3000f);
                Settle(streamer);
                Assert.That(layer.ActiveChunkCount, Is.Zero, "unloaded with its chunk");
                Assert.That(layer.ActiveMergedRenderers, Is.Zero);
                Assert.That(pool.ActiveCount, Is.Zero);

                viewer.Position = new float3(90f, 10f, 30f);
                Settle(streamer);
                Assert.That(layer.ActiveMergedRenderers, Is.EqualTo(1), "and back");
                Assert.That(layer.MergedRendererCount, Is.EqualTo(1), "the renderer was reused");
                streamer.Dispose();
            }
        }

        [Test]
        public void AnObjectSpanningTwoChunksAppearsOnceWhileEitherIsLoaded()
        {
            GameObject wall = PlainRock("Long Wall", BoxMesh(new Vector3(16f, 3f, 2f)), true);
            wall.transform.position = new Vector3(64f, 0f, 32f); // x from 56 to 72: chunks (0,0) and (1,0)
            WorldObject obj = wall.GetComponent<WorldObject>();
            WorldObjectRegistry registry = Collect(new List<WorldObject> { obj });
            Assert.That(registry.Records[0].Mode, Is.EqualTo(ObjectBatchMode.Instanced), "spanning objects are never merged");
            ChunkArchive archive = Bake(registry, out _);
            Assert.That(ObjectEntries(archive), Is.EqualTo(new[] { new ChunkCoord(new int2(0, 0)), new ChunkCoord(new int2(1, 0)) }), "registered with both chunks");

            using (var source = new BakedChunkSource(archive))
            {
                ObjectRenderSet set = NewSet(registry, out InstanceBatchRenderer renderer);
                var viewer = new PointInterestSource(float3.zero, new LayerRadii { TerrainVisual = 30f, TerrainCollision = 30f });
                var layer = new ObjectLayer(source, set, null, _scope);
                var pool = new ColliderProxyPool(null);
                _dispose.Add(pool);
                var collision = new ObjectCollisionLayer(source, registry, pool, _scope);
                ChunkStreamer streamer = Streamer(viewer, layer, collision);
                ulong key = obj.Key;
                var far = new float3(3000f, 0f, 3000f);
                foreach ((float3 at, int chunks) in new[] { (new float3(20f, 0f, 32f), 1), (far, 0), (new float3(108f, 0f, 32f), 1), (far, 0), (new float3(64f, 0f, 32f), 2) })
                {
                    viewer.Position = at;
                    Settle(streamer);
                    Assert.That(layer.ActiveChunkCount, Is.EqualTo(chunks), "chunks loaded at " + at);
                    Assert.That(renderer.InstanceCount, Is.EqualTo(chunks > 0 ? 1 : 0), "drawn exactly once at " + at);
                    Assert.That(layer.SharedObjects.RefCount(key), Is.EqualTo(chunks), "one reference per loaded chunk at " + at);
                    Assert.That(pool.ActiveCount, Is.EqualTo(chunks > 0 ? 1 : 0), "one collider at " + at);
                    Assert.That(collision.SharedRefCount(key), Is.EqualTo(chunks));
                }

                // From both chunks to only the second one: the object stays.
                viewer.Position = new float3(130f, 0f, 32f); // chunk 0 is 66 m away: beyond the radius plus the unload margin
                Settle(streamer);
                Assert.That(layer.ActiveChunkCount, Is.EqualTo(1));
                Assert.That(renderer.InstanceCount, Is.EqualTo(1), "still drawn while the other chunk is loaded");
                streamer.Dispose();
            }
        }

        [Test]
        public void CollidersExistOnlyInsideTheCollisionRadiusAndStreamingAllocatesNothing()
        {
            Mesh mesh = BoxMesh(new Vector3(2f, 2f, 2f));
            var objects = new List<WorldObject>();
            for (int z = -4; z < 4; z++)
            {
                for (int x = -4; x < 4; x++)
                {
                    GameObject rock = PlainRock("Rock", mesh, true);
                    rock.transform.position = new Vector3(32f + x * 64f, 0f, 32f + z * 64f);
                    objects.Add(rock.GetComponent<WorldObject>());
                }
            }

            WorldObjectRegistry registry = Collect(objects);
            Assert.That(registry.Records[0].Mode, Is.EqualTo(ObjectBatchMode.Instanced), "a rock used 64 times is instanced");
            ChunkArchive archive = Bake(registry, out _);
            using (var source = new BakedChunkSource(archive))
            {
                ObjectRenderSet set = NewSet(registry, out _);
                const float collisionRadius = 70f;
                var viewer = new PointInterestSource(float3.zero, new LayerRadii { TerrainVisual = 2000f, TerrainCollision = collisionRadius });
                var parent = Track(new GameObject("T29 Proxies"));
                var pool = new ColliderProxyPool(parent.transform);
                _dispose.Add(pool);
                var layer = new ObjectLayer(source, set, null, _scope);
                var collision = new ObjectCollisionLayer(source, registry, pool, _scope);
                ChunkStreamer streamer = Streamer(viewer, layer, collision);
                var path = new List<float3>();
                for (int i = 0; i < 90; i++)
                {
                    float a = i * 0.07f;
                    path.Add(new float3(math.cos(a) * 120f, 0f, math.sin(a) * 120f));
                }

                foreach (float3 p in new[] { float3.zero, new float3(100f, 0f, -60f), path[45] })
                {
                    viewer.Position = p;
                    Settle(streamer);
                    Assert.That(layer.ResidentInstances, Is.EqualTo(64), "every rock is drawn (visual radius 2 km)");
                    Assert.That(pool.ActiveCount, Is.InRange(1, 63), "only some rocks collide");
                    // Chunks load inside the radius and unload beyond the radius plus the unload margin (hysteresis).
                    float keep = collisionRadius + StreamingSettings.Default.UnloadMargin;
                    int inside = 0, kept = 0;
                    foreach (ObjectRecord r in registry.Records)
                    {
                        float d = Grid.DistanceToChunk(p.xz, Grid.WorldToChunk(r.Bounds.center));
                        inside += d <= collisionRadius ? 1 : 0;
                        kept += d <= keep ? 1 : 0;
                    }

                    Assert.That(pool.ActiveCount, Is.InRange(inside, kept), "a collider for every rock whose chunk is inside the radius at " + p);
                    foreach (Transform t in parent.transform)
                    {
                        if (t.gameObject.activeSelf)
                        {
                            Assert.That(Grid.DistanceToChunk(p.xz, Grid.WorldToChunk(t.position)), Is.LessThanOrEqualTo(keep), "no collider outside the radius");
                        }
                    }
                }

                RunPath(streamer, viewer, path);
                RunPath(streamer, viewer, path);
                long before = GC.GetAllocatedBytesForCurrentThread();
                RunPath(streamer, viewer, path);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero, "no GC allocations while streaming objects and colliders");
                Debug.Log($"T-29 colliders: {pool.ActiveCount} of 64 rocks collide at the end, {pool.CreatedCount} proxies created, {allocated} bytes allocated over {path.Count} ticks.");
                streamer.Dispose();
            }
        }

        [Test]
        public void UniquePiecesMergePerMaterialAndTheHeuristicPicksModes()
        {
            var objects = new List<WorldObject>();
            int expectedVertices = 0;
            for (int i = 0; i < 3; i++)
            {
                Mesh mesh = BoxMesh(new Vector3(1f + i, 1f, 1f));
                GameObject piece = PlainRock("Piece " + i, mesh, false);
                piece.transform.position = new Vector3(10f + i * 8f, 2f, 20f);
                if (i == 2)
                {
                    piece.transform.localScale = new Vector3(-1f, 1f, 1f); // mirrored: winding must flip
                }

                expectedVertices += mesh.vertexCount;
                objects.Add(piece.GetComponent<WorldObject>());
            }

            GameObject scripted = PlainRock("Physics Crate", BoxMesh(Vector3.one), false);
            scripted.AddComponent<Rigidbody>();
            scripted.transform.position = new Vector3(40f, 2f, 40f);
            objects.Add(scripted.GetComponent<WorldObject>());

            GameObject lodRock = LodRock("Merged LOD Rock", BoxMesh(Vector3.one), BoxMesh(Vector3.one * 0.9f));
            lodRock.GetComponent<WorldObject>().BatchMode = ObjectBatchMode.Merged;
            lodRock.transform.position = new Vector3(50f, 2f, 10f);
            objects.Add(lodRock.GetComponent<WorldObject>());

            GameObject culled = PlainRock("Culled Pebble", BoxMesh(Vector3.one * 0.3f), false);
            culled.GetComponent<WorldObject>().CullDistance = 40f;
            culled.transform.position = new Vector3(30f, 2f, 50f);
            objects.Add(culled.GetComponent<WorldObject>());

            WorldObjectRegistry registry = Collect(objects);
            Assert.That(ModeOf(registry, objects[0]), Is.EqualTo(ObjectBatchMode.Merged), "unique plain pieces are merged");
            Assert.That(ModeOf(registry, scripted.GetComponent<WorldObject>()), Is.EqualTo(ObjectBatchMode.GameObject), "anything beyond renderers and colliders stays a GameObject");
            Assert.That(ModeOf(registry, lodRock.GetComponent<WorldObject>()), Is.EqualTo(ObjectBatchMode.Instanced), "LOD groups are honoured by instancing");
            Assert.That(ModeOf(registry, culled.GetComponent<WorldObject>()), Is.EqualTo(ObjectBatchMode.Instanced), "cull distances are honoured by instancing");
            Assert.That(registry.MergedMaterials.Count, Is.EqualTo(1));

            using (var baker = new ObjectChunkBaker(Grid))
            {
                baker.Prepare(registry);
                var chunk = new ChunkCoord(new int2(0, 0));
                NativeArray<byte> blob = baker.Bake(chunk, out ChunkBakeStats stats);
                Assert.That(blob.Length, Is.GreaterThan(0));
                Assert.That(stats.Instances, Is.EqualTo(6), "every object is listed (collision covers merged ones)");
                Assert.That(ObjectBlob.TryRead(baker.LastRawBlob, out ObjectBlobHeader header, out NativeArray<ObjectInstanceData> instances, out NativeArray<ObjectSection> sections,
                    out NativeArray<ObjectVertex> vertices, out NativeArray<uint> indices));
                Assert.That(sections.Length, Is.EqualTo(1), "one merged mesh per material");
                Assert.That(sections[0].VertexCount, Is.EqualTo(expectedVertices));
                Assert.That(header.Origin, Is.EqualTo(float3.zero));

                // Every triangle faces the way its vertex normals point, including the mirrored piece.
                for (int t = 0; t < sections[0].IndexCount; t += 3)
                {
                    ObjectVertex a = vertices[(int)indices[t]], b = vertices[(int)indices[t + 1]], c = vertices[(int)indices[t + 2]];
                    float3 face = math.cross(b.Position - a.Position, c.Position - a.Position);
                    Assert.That(math.dot(face, a.Normal + b.Normal + c.Normal), Is.GreaterThan(0f), "triangle " + t / 3 + " keeps its winding");
                }

                Assert.That(instances.Length, Is.EqualTo(6));
            }

            ChunkArchive archive = Bake(registry, out _);
            using (var source = new BakedChunkSource(archive))
            {
                ObjectRenderSet set = NewSet(registry, out InstanceBatchRenderer renderer);
                var viewer = new PointInterestSource(new float3(30f, 5f, 30f), new LayerRadii { TerrainVisual = 50f });
                var layer = new ObjectLayer(source, set, null, _scope);
                ChunkStreamer streamer = Streamer(viewer, layer);
                Settle(streamer);
                Assert.That(layer.ActiveMergedRenderers, Is.EqualTo(1));
                Assert.That(renderer.InstanceCount, Is.EqualTo(2), "the LOD rock and the culled pebble are instanced; the GameObject waits for T-30");
                streamer.Dispose();
            }
        }

        [Test]
        public void DroppedObjectsAreAdoptedUnderTheObjectsRoot()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            try
            {
                var world = new GameObject("World");
                SceneManager.MoveGameObjectToScene(world, scene);
                world.AddComponent<WorldAuthoring>();
                GameObject rock = Plain("Dropped Rock", BoxMesh(Vector3.one));
                SceneManager.MoveGameObjectToScene(rock, scene);
                var camera = new GameObject("Camera", typeof(Camera));
                SceneManager.MoveGameObjectToScene(camera, scene);
                var manager = new GameObject("Game Manager");
                SceneManager.MoveGameObjectToScene(manager, scene);
                var zone = new GameObject("Exclusion", typeof(FoliageExclusion), typeof(MeshRenderer));
                SceneManager.MoveGameObjectToScene(zone, scene);

                var notices = new List<string>();
                Assert.That(ObjectAdoption.Adopt(scene, notices), Is.EqualTo(1), "only the rock is adopted");
                Assert.That(notices.Count, Is.EqualTo(1));
                Transform objectsRoot = world.transform.Find(ObjectAdoption.ObjectsRootName);
                Assert.That(objectsRoot, Is.Not.Null, "the Objects child is created");
                Assert.That(rock.transform.parent, Is.EqualTo(objectsRoot), "moved under World/Objects");
                var obj = rock.GetComponent<WorldObject>();
                Assert.That(obj, Is.Not.Null);
                Assert.That(obj.Guid, Has.Length.EqualTo(32));
                Assert.That(camera.transform.parent, Is.Null);
                Assert.That(manager.transform.parent, Is.Null);
                Assert.That(zone.transform.parent, Is.Null);

                // A child dropped straight under Objects is adopted in place; a duplicate gets its own GUID.
                GameObject child = Plain("Bush", BoxMesh(Vector3.one));
                child.transform.SetParent(objectsRoot, true);
                GameObject copy = UnityEngine.Object.Instantiate(rock, objectsRoot);
                Assert.That(copy.GetComponent<WorldObject>().Guid, Is.EqualTo(obj.Guid), "a duplicate starts with the same GUID");
                Assert.That(ObjectAdoption.Adopt(scene), Is.EqualTo(1));
                Assert.That(child.GetComponent<WorldObject>(), Is.Not.Null);
                Assert.That(copy.GetComponent<WorldObject>().Guid, Is.Not.EqualTo(obj.Guid), "the duplicate got a new GUID");
                Assert.That(ObjectAdoption.Adopt(scene), Is.Zero, "nothing left to adopt");
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }

        [Test]
        public void CollidableFoliageGetsPooledCollidersAndGrassNever()
        {
            GameObject treePrefab = Plain("Tree", BoxMesh(new Vector3(3f, 8f, 3f)));
            treePrefab.GetComponent<MeshRenderer>().sharedMaterial = Track(new Material(WorldResources.Load().FoliageShader));
            var tree = Track(ScriptableObject.CreateInstance<FoliageType>());
            tree.AddVariant(treePrefab);
            tree.WindMode = WindMode.Tree;
            tree.Collision = FoliageCollisionMode.Capsule;
            var grass = Track(ScriptableObject.CreateInstance<FoliageType>());
            grass.AddVariant(treePrefab);
            grass.WindMode = WindMode.Grass;
            grass.Collision = FoliageCollisionMode.Capsule; // ignored: grass never collides
            var types = new[] { tree, grass };

            List<ColliderTemplate> templates = FoliageCollisionLayer.TemplatesFor(FoliageCollisionMode.Capsule, tree.Variants[0]);
            Assert.That(templates.Count, Is.EqualTo(1));
            Assert.That(templates[0].Shape, Is.EqualTo(ColliderShape.Capsule));
            Assert.That(templates[0].Height, Is.EqualTo(8f).Within(0.01f), "a trunk capsule as tall as the tree");

            string cache = Path.Combine(_root, "foliage");
            using (var foliage = new FoliageGrid(_scope, 128f, new FoliageTypeTable(types)))
            {
                FoliageTestData.Generate(foliage, 4000, new float2(-256f, -256f), new float2(256f, 256f), types.Length, 7u, 1);
                var context = new BakeContext { Name = "T29 Foliage", Grid = Grid, Foliage = foliage, FoliageTypes = types };
                using (var baker = new WorldBaker(context, cache, new IBakeStep[] { new FoliageBakeStep() }, Array.Empty<IWorldBakeProcessor>()))
                {
                    baker.RunToCompletion();
                }
            }

            ChunkArchive archive = ChunkArchive.Open(Path.Combine(cache, ArchivePaths.ArchiveFileName));
            using (var source = new BakedChunkSource(archive))
            {
                var parent = Track(new GameObject("T29 Foliage Proxies"));
                var pool = new ColliderProxyPool(parent.transform);
                _dispose.Add(pool);
                var layer = new FoliageCollisionLayer(source, types, pool, _scope);
                Assert.That(layer.HasColliders);
                var grassOnly = new FoliageCollisionLayer(source, new[] { grass }, pool, _scope);
                Assert.That(grassOnly.HasColliders, Is.False, "grass never collides");
                grassOnly.Dispose();

                var viewer = new PointInterestSource(float3.zero, new LayerRadii { TerrainCollision = 60f });
                ChunkStreamer streamer = Streamer(viewer, layer);
                Settle(streamer);
                int trees = CountTrees(archive, viewer.Position.xz, 60f);
                Assert.That(trees, Is.GreaterThan(0));
                Assert.That(layer.ActiveProxyCount, Is.EqualTo(trees), "one capsule per tree in the loaded chunks, none for grass");
                Assert.That(pool.ActiveCount, Is.EqualTo(trees));
                foreach (Transform t in parent.transform)
                {
                    if (t.gameObject.activeSelf)
                    {
                        Assert.That(t.GetComponent<CapsuleCollider>(), Is.Not.Null);
                    }
                }

                viewer.Position = new float3(5000f, 0f, 5000f);
                Settle(streamer);
                Assert.That(pool.ActiveCount, Is.Zero, "released with the chunks");
                Debug.Log($"T-29 foliage colliders: {trees} tree capsules within 60 m, {pool.CreatedCount} proxies created.");
                streamer.Dispose();
            }
        }

        private static int CountTrees(ChunkArchive archive, float2 viewer, float radius)
        {
            int count = 0;
            foreach (ChunkArchiveEntry e in archive.Entries)
            {
                if (e.Layer != BakeLayers.Foliage || Grid.DistanceToChunk(viewer, e.Chunk) > radius)
                {
                    continue;
                }

                NativeArray<byte> raw = ReadBlob(archive, e);
                try
                {
                    Assert.That(FoliageBlob.TryRead(raw, out _, out _, out NativeArray<FoliageInstance> instances));
                    foreach (FoliageInstance inst in instances)
                    {
                        if (inst.TypeId == 0)
                        {
                            count++;
                        }
                    }
                }
                finally
                {
                    raw.Dispose();
                }
            }

            return count;
        }

        private static unsafe NativeArray<byte> ReadBlob(ChunkArchive archive, ChunkArchiveEntry e)
        {
            byte[] compressed = new byte[e.Length];
            using (var file = File.OpenRead(archive.Path))
            {
                file.Position = e.Offset;
                int read = 0;
                while (read < compressed.Length)
                {
                    read += file.Read(compressed, read, compressed.Length - read);
                }
            }

            var raw = new NativeArray<byte>(e.RawLength, Allocator.Persistent);
            fixed (byte* src = compressed)
            {
                int length = Lz4.Decompress(src, compressed.Length, (byte*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(raw), raw.Length);
                Assert.That(length, Is.EqualTo(raw.Length));
            }

            return raw;
        }

        private static ObjectBatchMode ModeOf(WorldObjectRegistry registry, WorldObject obj)
        {
            Assert.That(registry.TryGetRecord(obj.Guid, out ObjectRecord record), obj.name + " is recorded");
            return record.Mode;
        }

        private static List<ChunkCoord> ObjectEntries(ChunkArchive archive)
        {
            var chunks = new List<ChunkCoord>();
            foreach (ChunkArchiveEntry e in archive.Entries)
            {
                if (e.Layer == BakeLayers.Objects)
                {
                    chunks.Add(e.Chunk);
                }
            }

            chunks.Sort((a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X));
            return chunks;
        }

        private WorldObjectRegistry Collect(List<WorldObject> objects)
        {
            var registry = Track(ScriptableObject.CreateInstance<WorldObjectRegistry>());
            ObjectCollector.Collect(objects, Grid, registry);
            return registry;
        }

        private ChunkArchive Bake(WorldObjectRegistry registry, out BakeStatistics stats)
        {
            string cache = Path.Combine(_root, "objects" + Guid.NewGuid().ToString("N").Substring(0, 6));
            var context = new BakeContext { Name = "T29", Grid = Grid, Objects = registry };
            using (var baker = new WorldBaker(context, cache, new IBakeStep[] { new ObjectBakeStep() }, Array.Empty<IWorldBakeProcessor>()))
            {
                stats = baker.RunToCompletion();
            }

            return ChunkArchive.Open(Path.Combine(cache, ArchivePaths.ArchiveFileName));
        }

        private ObjectRenderSet NewSet(WorldObjectRegistry registry, out InstanceBatchRenderer renderer)
        {
            renderer = new InstanceBatchRenderer(1024, _scope);
            _dispose.Add(renderer);
            var set = new ObjectRenderSet(renderer, WorldResources.Load().FoliageShader);
            _dispose.Add(set);
            set.Build(registry);
            return set;
        }

        private static ChunkStreamer Streamer(PointInterestSource viewer, params IChunkLayer[] layers)
        {
            var interests = new InterestSet();
            interests.Add(viewer);
            var streamer = new ChunkStreamer(Grid, interests, StreamingSettings.Default);
            foreach (IChunkLayer layer in layers)
            {
                streamer.AddLayer(layer);
            }

            return streamer;
        }

        private static void Settle(ChunkStreamer streamer)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int idle = 0;
            while (idle < 5 && clock.Elapsed.TotalSeconds < 60)
            {
                streamer.Tick();
                bool busy = false;
                for (int l = 0; l < streamer.LayerCount; l++)
                {
                    busy |= streamer.GetQueueLength(l) > 0 || streamer.CountInState(l, ChunkState.Loading) > 0 || streamer.CountInState(l, ChunkState.Ready) > 0;
                }

                idle = busy ? 0 : idle + 1;
                System.Threading.Thread.Sleep(1);
            }

            Assert.That(idle, Is.GreaterThanOrEqualTo(5), "streaming settled");
        }

        private static void RunPath(ChunkStreamer streamer, PointInterestSource viewer, List<float3> path)
        {
            for (int i = 0; i < path.Count; i++)
            {
                viewer.Position = path[i];
                for (int k = 0; k < 3; k++)
                {
                    streamer.Tick();
                }
            }
        }

        private GameObject LodRock(string name, Mesh lod0, Mesh lod1)
        {
            var root = Track(new GameObject(name));
            var r0 = Plain("LOD0", lod0);
            var r1 = Plain("LOD1", lod1);
            r0.transform.SetParent(root.transform, false);
            r1.transform.SetParent(root.transform, false);
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.3f, new Renderer[] { r0.GetComponent<MeshRenderer>() }), new LOD(0.005f, new Renderer[] { r1.GetComponent<MeshRenderer>() }) });
            group.RecalculateBounds();
            root.AddComponent<BoxCollider>().size = lod0.bounds.size;
            root.AddComponent<WorldObject>().EnsureGuid();
            return root;
        }

        private GameObject PlainRock(string name, Mesh mesh, bool collider)
        {
            GameObject go = Plain(name, mesh);
            if (collider)
            {
                go.AddComponent<BoxCollider>();
            }

            go.AddComponent<WorldObject>().EnsureGuid();
            return go;
        }

        private GameObject Plain(string name, Mesh mesh)
        {
            var go = Track(new GameObject(name));
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = _material;
            return go;
        }

        /// <summary>A readable box mesh with one face per side (24 vertices, outward normals, UVs).</summary>
        private Mesh BoxMesh(Vector3 size)
        {
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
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
                    uvs.Add(new Vector2(su * 0.5f + 0.5f, sv * 0.5f + 0.5f));
                }

                // Unity front faces: cross(b - a, c - a) points outwards.
                bool alongNormal = Vector3.Dot(Vector3.Cross(u, v), n) > 0f;
                triangles.AddRange(alongNormal ? new[] { start, start + 1, start + 2, start + 1, start + 3, start + 2 } : new[] { start, start + 2, start + 1, start + 1, start + 2, start + 3 });
            }

            var mesh = Track(new Mesh { name = "T29 Box" });
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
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
