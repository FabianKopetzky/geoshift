using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Inspectors;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Wind;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-23: foliage data model, storage tiles, edit queries and the foliage bake.</summary>
    public class FoliageDataTests
    {
        private const string PackFolder = "Assets/PolyG/Low Poly Nature Pack - Lite/Prefabs";
        private const string TempFolder = "Assets/_LPW_T23_Temp";

        private NativeScope _scope;
        private string _root;
        private readonly List<UnityEngine.Object> _destroy = new List<UnityEngine.Object>();

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("T23Test");
            _root = Path.Combine(Path.GetTempPath(), "LPW_T23_" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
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

            if (AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.DeleteAsset(TempFolder);
            }
        }

        [Test]
        public void StructSizesMatchTheFormat()
        {
            Assert.That(UnsafeUtility.SizeOf<FoliageInstance>(), Is.EqualTo(24), "FO-30: 24 bytes per instance");
            Assert.That(UnsafeUtility.SizeOf<FoliageBlobHeader>(), Is.EqualTo(FoliageBlobHeader.Size));
            Assert.That(UnsafeUtility.SizeOf<FoliageRun>(), Is.EqualTo(FoliageRun.Size));
        }

        [Test]
        public void PackingRoundTripsWithinItsPrecision()
        {
            var rng = new Rng(7u);
            float worstAngle = 0f, worstNormal = 0f, worstScale = 0f;
            for (int i = 0; i < 20000; i++)
            {
                quaternion q = math.normalize(new quaternion(new float4(rng.NextFloat3(), rng.NextFloat()) * 2f - 1f));
                quaternion back = FoliagePacking.UnpackRotation(FoliagePacking.PackRotation(q));
                float dot = math.abs(math.dot(q.value, back.value));
                worstAngle = math.max(worstAngle, math.degrees(2f * math.acos(math.min(1f, dot))));

                float3 n = math.normalize(rng.NextFloat3() * 2f - 1f + 1e-4f);
                float3 nb = FoliagePacking.UnpackNormal(FoliagePacking.PackNormal(n));
                worstNormal = math.max(worstNormal, math.degrees(math.atan2(math.length(math.cross(n, nb)), math.dot(n, nb)))); // acos is too coarse near 1

                float s = rng.NextFloat(0.07f, 15f);
                worstScale = math.max(worstScale, math.abs(FoliagePacking.UnpackScale(FoliagePacking.PackScale(s)) / s - 1f));
            }

            Assert.That(worstAngle, Is.LessThan(0.25f), "rotation error in degrees");
            Assert.That(worstNormal, Is.LessThan(0.02f), "normal error in degrees");
            Assert.That(worstScale, Is.LessThan(0.012f), "relative scale error");
            Assert.That(FoliagePacking.UnpackNormal(FoliagePacking.PackNormal(new float3(0f, -1f, 0f))).y, Is.LessThan(-0.9999f), "cave ceiling normal");
        }

        [Test]
        public void TransformVariationIsDeterministicAndRespectsItsRanges()
        {
            TransformVariation v = TransformVariation.Default;
            v.ScaleRange = new Vector2(0.5f, 2f);
            v.MaxTilt = 10f;
            v.AlignToNormal = 1f;
            v.PositionJitter = 0.3f;
            v.VerticalOffset = new Vector2(-0.2f, -0.1f);
            float3 normal = math.normalize(new float3(1f, 1f, 0f));
            for (uint seed = 1; seed < 500; seed++)
            {
                VariedTransform a = v.Evaluate(seed, normal);
                VariedTransform b = v.Evaluate(seed, normal);
                Assert.That(a.Rotation.value, Is.EqualTo(b.Rotation.value));
                Assert.That(a.Scale.x, Is.InRange(0.5f, 2f));
                Assert.That(a.Scale.x, Is.EqualTo(a.Scale.y), "uniform");
                float3 up = math.mul(a.Rotation, new float3(0f, 1f, 0f));
                Assert.That(math.degrees(math.acos(math.clamp(math.dot(up, normal), -1f, 1f))), Is.LessThanOrEqualTo(10.01f), "tilt around the normal");
                float along = math.dot(a.Offset, normal);
                Assert.That(along, Is.InRange(-0.2001f, -0.0999f), "vertical offset along the surface normal");
                Assert.That(math.length(a.Offset - along * normal), Is.LessThanOrEqualTo(0.3001f), "jitter");
            }

            Assert.That(v.Evaluate(1u, normal).Rotation.value, Is.Not.EqualTo(v.Evaluate(2u, normal).Rotation.value));
            v.AlignToNormal = 0f;
            v.MaxTilt = 0f;
            float3 upright = math.mul(v.Evaluate(3u, normal).Rotation, new float3(0f, 1f, 0f));
            Assert.That(upright.y, Is.GreaterThan(0.9999f), "no alignment keeps instances upright");
        }

        [Test]
        public void VariantsAndSetsPickByWeight()
        {
            var type = Track(ScriptableObject.CreateInstance<FoliageType>());
            type.Variants.Add(new FoliageVariant { Weight = 1f });
            type.Variants.Add(new FoliageVariant { Weight = 3f, OverrideScale = true, ScaleRange = new Vector2(2f, 3f) });
            type.Variants.Add(new FoliageVariant { Weight = 0f });
            var counts = new int[3];
            var rng = new Rng(3u);
            for (int i = 0; i < 40000; i++)
            {
                counts[type.PickVariant(rng.NextFloat())]++;
            }

            Assert.That(counts[2], Is.Zero, "weight 0 is never picked");
            Assert.That(counts[1] / (float)counts[0], Is.InRange(2.8f, 3.2f));
            Assert.That(type.VariationFor(1).ScaleRange, Is.EqualTo(new Vector2(2f, 3f)), "variant scale override");
            Assert.That(type.VariationFor(0).ScaleRange, Is.EqualTo(type.Variation.ScaleRange));

            var grass = Track(ScriptableObject.CreateInstance<FoliageType>());
            var fern = Track(ScriptableObject.CreateInstance<FoliageType>());
            var set = Track(ScriptableObject.CreateInstance<FoliageSet>());
            set.Add(grass, 3f);
            set.Add(fern, 1f);
            int grassCount = 0;
            for (int i = 0; i < 40000; i++)
            {
                grassCount += set.Pick(rng.NextFloat()) == grass ? 1 : 0;
            }

            Assert.That(grassCount / 40000f, Is.InRange(0.73f, 0.77f));
            Assert.That(set.ShareOf(fern), Is.EqualTo(0.25f).Within(1e-6f));
            Assert.That(grass.Guid, Is.Not.Empty.And.Not.EqualTo(fern.Guid), "stable per-type GUIDs");
        }

        [Test]
        public void TypesFromPackPrefabsExtractMeshesAndTheLodChain()
        {
            var grassPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PackFolder + "/Vegetation/Grass_01.prefab");
            var bushPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PackFolder + "/Vegetation/Plant_01.prefab");
            var tree0 = AssetDatabase.LoadAssetAtPath<GameObject>(PackFolder + "/Trees/Trees_01/LP_Tree_01.prefab");
            var tree1 = AssetDatabase.LoadAssetAtPath<GameObject>(PackFolder + "/Trees/Trees_01/LP_Tree_01_NL.prefab");
            if (grassPrefab == null || bushPrefab == null || tree0 == null || tree1 == null)
            {
                Assert.Ignore("The Low Poly Nature Pack - Lite is not imported.");
            }

            GameObject lodTree = CreateLodTreePrefab(tree0, tree1);
            FoliageType grass = Track(FoliageTypeCreator.CreateFromPrefab(grassPrefab));
            FoliageType bush = Track(FoliageTypeCreator.CreateFromPrefab(bushPrefab));
            FoliageType tree = Track(FoliageTypeCreator.CreateFromPrefab(lodTree));

            FoliageMeshSet g = grass.Variants[0].Meshes;
            Assert.That(g.HasLodGroup, Is.False);
            Assert.That(g.LodCount, Is.EqualTo(1));
            Assert.That(g.Lods[0].Parts.Count, Is.GreaterThan(0));
            Assert.That(g.Lods[0].Parts.TrueForAll(p => p.Mesh != null && p.Material != null), Is.True, "every part has a mesh and a material");
            Assert.That(bush.Variants[0].Meshes.IsEmpty, Is.False);

            FoliageMeshSet t = tree.Variants[0].Meshes;
            Assert.That(t.HasLodGroup, Is.True, "the LODGroup chain is respected");
            Assert.That(t.LodCount, Is.EqualTo(2));
            Assert.That(t.Lods[0].ScreenRelativeHeight, Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(t.Lods[1].ScreenRelativeHeight, Is.EqualTo(0.05f).Within(1e-5f));
            Assert.That(t.Lods[0].Parts.Count, Is.GreaterThan(0));
            Assert.That(t.Lods[1].Parts.Count, Is.GreaterThan(0));
            Assert.That(tree.WindMode, Is.EqualTo(WindMode.Tree), "trees default to tree wind");
            Assert.That(grass.WindMode, Is.EqualTo(WindMode.Grass));
            Assert.That(t.Bounds.size.y, Is.GreaterThan(1f));

            // Colliders and scripts on the prefab are ignored: the extraction only lists renderers' meshes.
            var withCollider = new GameObject("WithCollider");
            _destroy.Add(withCollider);
            UnityEngine.Object.Instantiate(grassPrefab, withCollider.transform);
            withCollider.AddComponent<BoxCollider>();
            withCollider.AddComponent<Rigidbody>();
            Assert.That(FoliageMeshExtractor.Extract(withCollider).Lods[0].Parts.Count, Is.EqualTo(g.Lods[0].Parts.Count));
        }

        [Test]
        public void GridQueriesMatchABruteForceSearch()
        {
            using (var grid = new FoliageGrid(_scope, 64f))
            {
                var rng = new Rng(11u);
                var all = new List<(FoliageRef r, float3 p)>();
                for (int i = 0; i < 6000; i++)
                {
                    float2 xz = rng.NextFloat2() * 200f - 100f; // spans 4 × 4 tiles including negative ones
                    var p = new float3(xz.x, rng.NextFloat(-20f, 40f), xz.y);
                    FoliageRef r = grid.Add(p, 0, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), (uint)i);
                    Assert.That(r.Index, Is.GreaterThanOrEqualTo(0));
                }

                foreach (int2 t in grid.Tiles)
                {
                    FoliageTile tile = grid.GetTile(t);
                    for (int i = 0; i < tile.Count; i++)
                    {
                        all.Add((new FoliageRef(t, i), tile.GetPosition(i)));
                    }
                }

                Assert.That(all.Count, Is.EqualTo(6000));
                var found = new List<FoliageRef>();
                for (int q = 0; q < 200; q++)
                {
                    var center = new float3(rng.NextFloat(-110f, 110f), rng.NextFloat(-20f, 40f), rng.NextFloat(-110f, 110f));
                    float radius = rng.NextFloat(0.5f, 30f);
                    found.Clear();
                    grid.QuerySphere(center, radius, found);
                    var expected = new HashSet<FoliageRef>();
                    foreach ((FoliageRef r, float3 p) in all)
                    {
                        if (math.distancesq(p, center) <= radius * radius)
                        {
                            expected.Add(r);
                        }
                    }

                    Assert.That(found.Count, Is.EqualTo(expected.Count), "sphere query " + q);
                    Assert.That(expected.SetEquals(found), Is.True);

                    float3 half = rng.NextFloat3(1f, 25f);
                    found.Clear();
                    grid.QueryBox(center - half, center + half, found);
                    int inBox = 0;
                    foreach ((FoliageRef _, float3 p) in all)
                    {
                        inBox += math.all(p >= center - half) && math.all(p <= center + half) ? 1 : 0;
                    }

                    Assert.That(found.Count, Is.EqualTo(inBox), "box query " + q);
                }
            }
        }

        [Test]
        public void TilesKeepSeedsUniqueRebaseHeightExactlyAndRemove()
        {
            using (var grid = new FoliageGrid(_scope, 128f))
            {
                FoliageRef a = grid.Add(new float3(10f, 5f, 10f), 0, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 42u);
                FoliageRef b = grid.Add(new float3(11f, 5f, 10f), 0, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 42u);
                Assert.That(grid.Get(a).Seed, Is.EqualTo(42u));
                Assert.That(grid.Get(b).Seed, Is.Not.EqualTo(42u), "a used seed is replaced: seeds are instance IDs");

                float3 before = grid.GetPosition(a);
                FoliageRef high = grid.Add(new float3(12f, 800f, 10f), 0, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 7u);
                Assert.That(high.Index, Is.GreaterThanOrEqualTo(0), "the height window moves");
                Assert.That(grid.GetPosition(a), Is.EqualTo(before), "moving the window keeps positions exact");
                Assert.That(grid.GetPosition(high).y, Is.EqualTo(800f).Within(FoliageQuantizer.DefaultStepY));
                FoliageRef tooFar = grid.Add(new float3(13f, -600f, 10f), 0, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 8u);
                Assert.That(tooFar.Index, Is.EqualTo(-1), "a tile spans at most 1,024 m of height");

                FoliageTile tile = grid.GetTile(a.Tile);
                int count = tile.Count;
                grid.Remove(a);
                Assert.That(tile.Count, Is.EqualTo(count - 1));
                Assert.That(tile.IndexOfSeed(42u), Is.EqualTo(-1));
                FoliageRef again = grid.Add(new float3(10f, 5f, 10f), 0, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 42u);
                Assert.That(grid.Get(again).Seed, Is.EqualTo(42u), "a removed instance frees its seed");
                Assert.That(grid.DirtyTiles, Does.Contain(a.Tile));
            }
        }

        [Test]
        public void TileFilesRoundTripAndRemapTypeIds()
        {
            FoliageType t0 = Track(ScriptableObject.CreateInstance<FoliageType>());
            FoliageType t1 = Track(ScriptableObject.CreateInstance<FoliageType>());
            var store = new WorldDataStore(Path.Combine(_root, "W.worlddata"));
            using (var grid = new FoliageGrid(_scope, 64f, new FoliageTypeTable(new[] { t0, t1 })))
            {
                FoliageTestData.Generate(grid, 5000, new float2(-70f, -10f), new float2(60f, 100f), 2);
                Assert.That(FoliageTileSerializer.SaveDirty(store, grid), Is.EqualTo(grid.Tiles.Count));
                Assert.That(grid.DirtyTiles.Count, Is.Zero);

                // Load with the types registered in the other order: IDs are remapped through the GUIDs.
                using (var loaded = new FoliageGrid(_scope, 64f, new FoliageTypeTable(new[] { t1, t0 })))
                {
                    Assert.That(FoliageTileSerializer.LoadAll(store, loaded), Is.EqualTo(grid.Tiles.Count));
                    Assert.That(loaded.Count, Is.EqualTo(5000));
                    foreach (int2 t in grid.Tiles)
                    {
                        FoliageTile a = grid.GetTile(t), b = loaded.GetTile(t);
                        Assert.That(b.Count, Is.EqualTo(a.Count));
                        Assert.That(b.BaseHeight, Is.EqualTo(a.BaseHeight));
                        for (int i = 0; i < a.Count; i++)
                        {
                            FoliageInstance x = a[i], y = b[i];
                            Assert.That(y.Variant, Is.EqualTo(x.Variant));
                            Assert.That(y.TypeId, Is.EqualTo(1 - x.TypeId), "remapped type");
                            y.TypeVariant = x.TypeVariant;
                            Assert.That(y, Is.EqualTo(x));
                        }
                    }
                }

                // An unknown type keeps its instances under a new ID; emptying a tile deletes its file.
                using (var unknown = new FoliageGrid(_scope, 64f, new FoliageTypeTable(new[] { t0 })))
                {
                    FoliageTileSerializer.LoadAll(store, unknown);
                    Assert.That(unknown.Count, Is.EqualTo(5000));
                    Assert.That(unknown.Types.Count, Is.EqualTo(2));
                    Assert.That(unknown.Types.TypeOf(1), Is.Null);
                }

                int2 first = grid.SortedTiles()[0];
                grid.GetTile(first).Clear();
                grid.MarkDirty(first);
                FoliageTileSerializer.SaveDirty(store, grid);
                Assert.That(File.Exists(store.FoliageTilePath(first)), Is.False);
            }

            // A damaged file falls back to its backup.
            List<int2> tiles = store.ListFoliageTiles();
            string path = store.FoliageTilePath(tiles[0]);
            File.Copy(path, path + AtomicFile.BackupSuffix, true);
            byte[] bytes = File.ReadAllBytes(path);
            bytes[bytes.Length - 5] ^= 0x10;
            File.WriteAllBytes(path, bytes);
            LogAssertWarning();
            Assert.That(store.ReadFoliageTile(tiles[0]), Is.Not.Null);
        }

        [Test]
        public void IncrementalBakeRebakesOnlyChangedChunks()
        {
            FoliageType t0 = Track(ScriptableObject.CreateInstance<FoliageType>());
            FoliageType t1 = Track(ScriptableObject.CreateInstance<FoliageType>());
            FoliageType unregistered = Track(ScriptableObject.CreateInstance<FoliageType>());
            var table = new FoliageTypeTable(new[] { t0, t1 });
            using (var grid = new FoliageGrid(_scope, 64f, table))
            {
                FoliageTestData.Generate(grid, 20000, new float2(0f, 0f), new float2(256f, 256f), 2);
                grid.Add(new float3(5f, 30f, 5f), table.GetOrAdd(unregistered), 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 99u);
                var context = new BakeContext { Name = "T23", Grid = new ChunkGrid(1f, 3, 64f), Foliage = grid, FoliageTypes = new[] { t1, t0 } };
                string cache = Path.Combine(_root, "cache");
                BakeStatistics first = Bake(context, cache);
                Assert.That(first.TotalChunks, Is.EqualTo(16));
                Assert.That(first.FoliageInstances, Is.EqualTo(20000), "the unregistered type is left out");

                Assert.That(Bake(context, cache).DirtyChunks, Is.Zero, "nothing changed");
                FoliageRef r = grid.Add(new float3(70f, 30f, 200f), 0, 1, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 12345u);
                BakeStatistics third = Bake(context, cache);
                Assert.That(third.DirtyChunks, Is.EqualTo(1), "one instance changes one chunk");

                // Blob type IDs follow the world's registry (t1 = 0, t0 = 1).
                ChunkArchive archive = ChunkArchive.Open(Path.Combine(cache, ArchivePaths.ArchiveFileName));
                var chunk = new ChunkCoord(1, 3);
                using (NativeArray<byte> raw = ReadBlob(archive, chunk))
                {
                    Assert.That(FoliageBlob.TryRead(raw, out _, out NativeArray<FoliageRun> runs, out _), Is.True);
                    bool found = false;
                    foreach (FoliageRun run in runs)
                    {
                        found |= run.TypeId == 1 && run.Variant == 1; // grid type 0 = t0 = registry index 1
                    }

                    Assert.That(found, Is.True);
                }

                Assert.That(grid.Get(r).TypeId, Is.EqualTo(0));
            }
        }

        /// <summary>The T-23 review gate: 1,000,000 instances generated, saved, reloaded and baked.</summary>
        [Test]
        public unsafe void MillionInstancesSaveReloadAndBakeWithin24BytesEach()
        {
            const int Count = 1000000;
            int objectsBefore = UnityEngine.Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include).Length;
            FoliageType[] types = { Track(ScriptableObject.CreateInstance<FoliageType>()), Track(ScriptableObject.CreateInstance<FoliageType>()), Track(ScriptableObject.CreateInstance<FoliageType>()) };
            var store = new WorldDataStore(Path.Combine(_root, "Million.worlddata"));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using (var grid = new FoliageGrid(_scope, 128f, new FoliageTypeTable(types)))
            {
                double generate = FoliageTestData.Generate(grid, Count, new float2(-1024f, -1024f), new float2(1024f, 1024f), types.Length);
                Assert.That(grid.Count, Is.EqualTo(Count));
                clock.Restart();
                FoliageTileSerializer.SaveAll(store, grid);
                double save = clock.Elapsed.TotalSeconds;
                long fileBytes = 0;
                foreach (int2 t in store.ListFoliageTiles())
                {
                    fileBytes += new FileInfo(store.FoliageTilePath(t)).Length;
                }

                Assert.That(fileBytes, Is.LessThanOrEqualTo(Count * 24L + grid.Tiles.Count * 256L), "tile files: 24 bytes per instance plus headers");

                clock.Restart();
                using (var loaded = new FoliageGrid(_scope, 128f, new FoliageTypeTable(types)))
                {
                    FoliageTileSerializer.LoadAll(store, loaded);
                    double load = clock.Elapsed.TotalSeconds;
                    Assert.That(loaded.Count, Is.EqualTo(Count));
                    foreach (int2 t in grid.Tiles)
                    {
                        NativeArray<FoliageInstance> a = grid.GetTile(t).Instances, b = loaded.GetTile(t).Instances;
                        Assert.That(b.Length, Is.EqualTo(a.Length));
                        Assert.That(UnsafeUtility.MemCmp(a.GetUnsafeReadOnlyPtr(), b.GetUnsafeReadOnlyPtr(), a.Length * 24L), Is.Zero, "tile " + t);
                    }

                    // Edit query on a million instances.
                    clock.Restart();
                    var found = new List<FoliageRef>();
                    loaded.QuerySphere(new float3(0f, FoliageTestData.Height(float2.zero), 0f), 10f, found);
                    double firstQuery = clock.Elapsed.TotalMilliseconds;
                    clock.Restart();
                    for (int i = 0; i < 100; i++)
                    {
                        found.Clear();
                        loaded.QuerySphere(new float3(i * 7f - 350f, 30f, i * 3f), 10f, found);
                    }

                    double query = clock.Elapsed.TotalMilliseconds / 100.0;

                    // Bake.
                    var context = new BakeContext { Name = "Million", Grid = new ChunkGrid(1f, 3, 64f), Foliage = loaded, FoliageTypes = types };
                    string cache = Path.Combine(_root, "cache");
                    clock.Restart();
                    BakeStatistics stats = Bake(context, cache);
                    double bake = clock.Elapsed.TotalSeconds;
                    Assert.That(stats.FoliageInstances, Is.EqualTo(Count));
                    Assert.That(stats.TotalChunks, Is.EqualTo(32 * 32));

                    ChunkArchive archive = ChunkArchive.Open(Path.Combine(cache, ArchivePaths.ArchiveFileName));
                    long blobBytes = 0, rawBytes = 0, instances = 0;
                    float worstError = 0f;
                    var rng = new Rng(5u);
                    foreach (ChunkArchiveEntry e in archive.Entries)
                    {
                        Assert.That(e.Layer, Is.EqualTo(BakeLayers.Foliage));
                        blobBytes += e.Length;
                        rawBytes += e.RawLength;
                        using (NativeArray<byte> raw = ReadBlob(archive, e.Chunk))
                        {
                            Assert.That(FoliageBlob.TryRead(raw, out FoliageBlobHeader h, out NativeArray<FoliageRun> runs, out NativeArray<FoliageInstance> inst), Is.True);
                            instances += h.InstanceCount;
                            int sum = 0;
                            for (int r = 0; r < runs.Length; r++)
                            {
                                Assert.That(runs[r].Start, Is.EqualTo(sum));
                                sum += runs[r].Count;
                                if (r > 0)
                                {
                                    Assert.That(runs[r].TypeVariant, Is.GreaterThan(runs[r - 1].TypeVariant), "runs sorted by type and variant");
                                }
                            }

                            Assert.That(sum, Is.EqualTo(h.InstanceCount));
                            float4 rect = context.Grid.ChunkRect(e.Chunk);
                            int samples = (e.Chunk.X + e.Chunk.Z) % 8 == 0 ? 10 : 0; // IndexOfSeed is a linear search
                            for (int k = 0; k < samples; k++)
                            {
                                FoliageInstance f = inst[rng.NextInt(0, inst.Length)];
                                float3 p = h.Quantizer.Decode(f);
                                Assert.That(p.x >= rect.x - 0.01f && p.x <= rect.z + 0.01f && p.z >= rect.y - 0.01f && p.z <= rect.w + 0.01f, Is.True, "CH-05: in its chunk");
                                int tileIndex = loaded.GetTile(loaded.WorldToTile(p)).IndexOfSeed(f.Seed);
                                Assert.That(tileIndex, Is.GreaterThanOrEqualTo(0), "the seed finds the source instance");
                                worstError = math.max(worstError, math.distance(p, loaded.GetTile(loaded.WorldToTile(p)).GetPosition(tileIndex)));
                            }
                        }
                    }

                    Assert.That(instances, Is.EqualTo(Count));
                    long overhead = archive.EntryCount * (FoliageBlobHeader.Size + 16L * FoliageRun.Size + 128L); // header, runs, LZ4 framing
                    Assert.That(rawBytes, Is.LessThanOrEqualTo(Count * 24L + overhead), "raw blobs");
                    Assert.That(blobBytes, Is.LessThanOrEqualTo(Count * 24L + overhead), "compressed blobs: within 24 bytes per instance plus small overhead");
                    Assert.That(worstError, Is.LessThan(0.02f), "re-quantised positions");

                    int objectsAfter = UnityEngine.Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include).Length;
                    Assert.That(objectsAfter, Is.EqualTo(objectsBefore), "no GameObjects for foliage");

                    Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "T-23 gate: {0:N0} instances in {1} tiles. Generate {2:F2} s, save {3:F2} s ({4:F1} MB, {5:F2} B/instance), load {6:F2} s, " +
                        "first query {7:F2} ms (index build), query {8:F3} ms, bake {9:F2} s: {10} blobs, raw {11:F2} B/instance, compressed {12:F2} B/instance, " +
                        "worst position error {13:F4} m.",
                        Count, grid.Tiles.Count, generate, save, fileBytes / 1048576.0, fileBytes / (double)Count, load, firstQuery, query, bake,
                        archive.EntryCount, rawBytes / (double)Count, blobBytes / (double)Count, worstError));
                }
            }
        }

        private static BakeStatistics Bake(BakeContext context, string cache)
        {
            using (var baker = new WorldBaker(context, cache, new IBakeStep[] { new FoliageBakeStep() }, Array.Empty<IWorldBakeProcessor>()))
            {
                return baker.RunToCompletion();
            }
        }

        private static unsafe NativeArray<byte> ReadBlob(ChunkArchive archive, ChunkCoord chunk)
        {
            Assert.That(archive.TryGetEntry(chunk, BakeLayers.Foliage, out ChunkArchiveEntry e), Is.True, "chunk " + chunk);
            var compressed = new byte[e.Length];
            using (FileStream f = File.OpenRead(archive.Path))
            {
                f.Position = e.Offset;
                Assert.That(f.Read(compressed, 0, e.Length), Is.EqualTo(e.Length));
            }

            var raw = new NativeArray<byte>(e.RawLength, Allocator.Persistent);
            fixed (byte* src = compressed)
            {
                Assert.That(Lz4.Decompress(src, e.Length, (byte*)raw.GetUnsafePtr(), e.RawLength), Is.EqualTo(e.RawLength));
            }

            return raw;
        }

        private GameObject CreateLodTreePrefab(GameObject lod0, GameObject lod1)
        {
            if (!AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.CreateFolder("Assets", "_LPW_T23_Temp");
            }

            var root = new GameObject("LodTree");
            try
            {
                GameObject a = (GameObject)PrefabUtility.InstantiatePrefab(lod0, root.transform);
                GameObject b = (GameObject)PrefabUtility.InstantiatePrefab(lod1, root.transform);
                var group = root.AddComponent<LODGroup>();
                group.SetLODs(new[]
                {
                    new LOD(0.4f, a.GetComponentsInChildren<Renderer>()),
                    new LOD(0.05f, b.GetComponentsInChildren<Renderer>()),
                });
                return PrefabUtility.SaveAsPrefabAsset(root, TempFolder + "/LodTree.prefab");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private T Track<T>(T o) where T : UnityEngine.Object
        {
            _destroy.Add(o);
            return o;
        }

        private static void LogAssertWarning()
        {
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("damaged"));
        }
    }
}
