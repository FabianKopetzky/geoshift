using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Objects;
using LowPolyWorldbuilder.Elements;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Assets;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-30: GameObject-mode objects and world elements. Elements stream with their chunks through the prefab pool, By
    /// distance elements load outside their chunk, the light budget caps shadow-casting lights, pooled streaming allocates
    /// nothing after warm-up, and prefab overrides become shared generated variants.
    /// </summary>
    public class WorldElementTests
    {
        private const string Folder = "Assets/_LPW_T30_Temp";
        private static readonly ChunkGrid Grid = new ChunkGrid(1f, 3, 64f);

        private NativeScope _scope;
        private string _root;
        private readonly List<UnityEngine.Object> _destroy = new List<UnityEngine.Object>();
        private readonly List<IDisposable> _dispose = new List<IDisposable>();

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("T30Test");
            _root = Path.Combine(Path.GetTempPath(), "LPW_T30_" + Guid.NewGuid().ToString("N"));
            if (!AssetDatabase.IsValidFolder(Folder))
            {
                AssetDatabase.CreateFolder("Assets", "_LPW_T30_Temp");
            }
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
            AssetDatabase.DeleteAsset(Folder);
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak: " + _scope.Report());
            _scope.Dispose();
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        [Test]
        public void LightParticlesVolumeAndAudioStreamWithTheirChunksFromThePool()
        {
            var objects = new List<WorldObject>
            {
                Element("Lamp", new Vector3(32f, 1f, 32f), go => go.AddComponent<Light>().range = 5f),
                Element("Smoke", new Vector3(96f, 1f, 32f), go => go.AddComponent<ParticleSystem>()),
                Element("Fog Volume", new Vector3(32f, 1f, 96f), go =>
                {
                    go.AddComponent<BoxCollider>().size = new Vector3(4f, 4f, 4f);
                    Type volume = Type.GetType("UnityEngine.Rendering.Volume, Unity.RenderPipelines.Core.Runtime");
                    Assert.That(volume, Is.Not.Null, "URP's Volume type");
                    volume.GetProperty("isGlobal").SetValue(go.AddComponent(volume), false);
                }),
                Element("Brook", new Vector3(96f, 1f, 96f), go => go.AddComponent<AudioSource>().loop = false),
            };

            WorldObjectRegistry registry = Collect(objects, out WorldPrefabRegistry prefabs);
            foreach (ObjectRecord r in registry.Records)
            {
                Assert.That(r.Mode, Is.EqualTo(ObjectBatchMode.GameObject), r.Guid + " is a GameObject-mode element");
                Assert.That(r.PrefabIndex, Is.GreaterThanOrEqualTo(0), "every element has a prefab");
                Assert.That(AssetDatabase.GetAssetPath(prefabs.Prefabs[r.PrefabIndex]), Does.StartWith(Folder + "/" + PrefabResolver.FolderName + "/o_"),
                    "one-off objects are baked into generated prefabs (PO-10)");
            }

            ChunkArchive archive = Bake(registry);
            using (var source = new BakedChunkSource(archive))
            {
                var parent = Track(new GameObject("T30 Instances"));
                var pool = new PrefabInstancePool(new RegistryAssetProvider(prefabs), prefabs.Tags, parent.transform);
                _dispose.Add(pool);
                var layer = new ObjectGameObjectLayer(source, pool, _scope);
                var viewer = new PointInterestSource(new float3(64f, 0f, 64f), new LayerRadii { TerrainVisual = 60f });
                var interests = new InterestSet();
                interests.Add(viewer);
                var elements = new ElementLayer(prefabs, pool, interests);
                _dispose.Add(elements);
                var streamer = new ChunkStreamer(Grid, interests, StreamingSettings.Default);
                streamer.AddLayer(layer);

                Settle(streamer);
                Assert.That(layer.ActiveInstanceCount, Is.EqualTo(4), "the four elements appear with their chunks");
                Assert.That(parent.GetComponentInChildren<Light>(false), Is.Not.Null, "the light");
                Assert.That(parent.GetComponentInChildren<ParticleSystem>(false), Is.Not.Null, "the particle system");
                Assert.That(parent.GetComponentInChildren<AudioSource>(false), Is.Not.Null, "the audio source");
                Assert.That(parent.GetComponentInChildren<BoxCollider>(false), Is.Not.Null, "the local volume");
                Assert.That(Vector3.Distance(parent.GetComponentInChildren<Light>(false).transform.position, new Vector3(32f, 1f, 32f)), Is.LessThan(1e-3f), "placed where authored");
                elements.Tick(viewer.Position, ElementSettings.Default);
                Assert.That(elements.Lights.TrackedCount, Is.EqualTo(1), "the light joins the light budget");

                viewer.Position = new float3(2000f, 0f, 2000f);
                Settle(streamer);
                Assert.That(layer.ActiveInstanceCount, Is.Zero, "they disappear with their chunks");
                Assert.That(pool.ActiveCount, Is.Zero, "every instance went back to the pool");
                Assert.That(elements.Lights.TrackedCount, Is.Zero, "the light left the budget");

                // A loop in and out of the chunks: the pool reuses its instances and nothing allocates after warm-up.
                var path = new List<float3>();
                for (int i = 0; i < 60; i++)
                {
                    float a = i * (2f * math.PI / 60f);
                    path.Add(new float3(64f + math.cos(a) * 150f, 0f, 64f + math.sin(a) * 150f));
                }

                Run(streamer, elements, viewer, path);
                Run(streamer, elements, viewer, path);
                int created = pool.CreatedCount;
                long before = GC.GetAllocatedBytesForCurrentThread();
                Run(streamer, elements, viewer, path);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(pool.CreatedCount, Is.EqualTo(created), "no instantiation after warm-up");
                Assert.That(created, Is.LessThanOrEqualTo(4), "one pooled instance per placement at most");
                Assert.That(allocated, Is.Zero, "no GC allocations while streaming pooled GameObjects");
                Debug.Log($"T-30 elements: {created} instances created, {allocated} bytes allocated over {path.Count} ticks.");
                streamer.Dispose();
            }
        }

        [Test]
        public void ALargeByDistanceLightLoadsNearItButOutsideItsChunk()
        {
            WorldObject big = Element("Beacon", new Vector3(352f, 1f, 32f), go => go.AddComponent<Light>().range = 10f);
            WorldElement element = big.GetComponent<WorldElement>();
            element.LoadRule = ElementLoadRule.ByDistance;
            element.LoadDistance = 150f;
            WorldObjectRegistry registry = Collect(new List<WorldObject> { big }, out WorldPrefabRegistry prefabs);
            Assert.That(prefabs.Globals.Count, Is.EqualTo(1), "a By distance element is a global placement");
            Assert.That(registry.Records[0].LoadRule, Is.EqualTo(ElementLoadRule.ByDistance));

            var parent = Track(new GameObject("T30 Global Instances"));
            var pool = new PrefabInstancePool(new RegistryAssetProvider(prefabs), prefabs.Tags, parent.transform);
            _dispose.Add(pool);
            var viewer = new PointInterestSource(new float3(220f, 0f, 32f), new LayerRadii { TerrainVisual = 50f });
            var interests = new InterestSet();
            interests.Add(viewer);
            var elements = new ElementLayer(prefabs, pool, interests);
            _dispose.Add(elements);

            Assert.That(Grid.DistanceToChunk(viewer.Position.xz, Grid.WorldToChunk(big.transform.position)), Is.GreaterThan(viewer.Radii.TerrainVisual),
                "the light's chunk is outside the streaming radius");
            elements.Tick(viewer.Position, ElementSettings.Default);
            Assert.That(elements.IsGlobalActive(0), "the light loads 122 m from its bounds");

            viewer.Position = new float3(0f, 0f, 32f);
            elements.Tick(viewer.Position, ElementSettings.Default);
            Assert.That(elements.IsGlobalActive(0), Is.False, "and unloads far away");

            viewer.Position = new float3(195f, 0f, 32f); // 147 m: inside the load distance
            elements.Tick(viewer.Position, ElementSettings.Default);
            Assert.That(elements.IsGlobalActive(0));
            viewer.Position = new float3(185f, 0f, 32f); // 157 m: inside the unload margin, stays
            elements.Tick(viewer.Position, ElementSettings.Default);
            Assert.That(elements.IsGlobalActive(0), "hysteresis keeps it");
            Assert.That(pool.CreatedCount, Is.EqualTo(1), "the pool reuses the instance");
        }

        [Test]
        public void TheLightBudgetLimitsShadowCastingLights()
        {
            var budget = new LightBudget();
            var lights = new List<Light>();
            for (int i = 0; i < 10; i++)
            {
                var go = Track(new GameObject("Light " + i));
                go.transform.position = new Vector3(10f + i * 10f, 0f, 0f);
                Light light = go.AddComponent<Light>();
                light.type = LightType.Point;
                light.shadows = LightShadows.Soft;
                lights.Add(light);
            }

            WorldElement important = lights[9].gameObject.AddComponent<WorldElement>();
            important.Priority = 5;
            foreach (Light light in lights)
            {
                budget.Add(light.gameObject);
            }

            budget.Apply(float3.zero, 32, 4);
            Assert.That(budget.EnabledCount, Is.EqualTo(10));
            Assert.That(budget.ShadowCount, Is.EqualTo(4), "four shadow-casting lights");
            Assert.That(lights[9].shadows, Is.EqualTo(LightShadows.Soft), "the high-priority light keeps its shadows although it is farthest");
            for (int i = 0; i < 3; i++)
            {
                Assert.That(lights[i].shadows, Is.EqualTo(LightShadows.Soft), "then the nearest");
            }

            for (int i = 3; i < 9; i++)
            {
                Assert.That(lights[i].shadows, Is.EqualTo(LightShadows.None), "the rest render without shadows");
            }

            budget.Apply(float3.zero, 6, 4);
            Assert.That(budget.EnabledCount, Is.EqualTo(6), "the realtime cap");
            Assert.That(lights[8].enabled, Is.False, "the farthest ordinary light is off");

            budget.Remove(lights[8].gameObject);
            Assert.That(lights[8].enabled && lights[8].shadows == LightShadows.Soft, "a removed light is restored as authored");
        }

        [Test]
        public void PrefabOverridesBecomeSharedVariantsAndTransformsDoNot()
        {
            var template = new GameObject("Lamp Post");
            template.AddComponent<Light>().color = Color.white;
            GameObject asset = PrefabUtility.SaveAsPrefabAsset(template, Folder + "/Lamp Post.prefab");
            UnityEngine.Object.DestroyImmediate(template);

            GameObject moved = Instance(asset, new Vector3(10f, 0f, 10f));
            moved.transform.rotation = Quaternion.Euler(0f, 40f, 0f);
            moved.transform.localScale = new Vector3(2f, 2f, 2f);
            moved.name = "Renamed lamp";
            GameObject red1 = Instance(asset, new Vector3(20f, 0f, 10f));
            GameObject red2 = Instance(asset, new Vector3(30f, 0f, 10f));
            GameObject bright = Instance(asset, new Vector3(40f, 0f, 10f));
            Modify(red1, l => l.color = Color.red);
            Modify(red2, l => l.color = Color.red);
            Modify(bright, l => l.intensity = 5f);

            WorldObjectRegistry registry = Collect(new List<WorldObject>
            {
                moved.GetComponent<WorldObject>(), red1.GetComponent<WorldObject>(), red2.GetComponent<WorldObject>(), bright.GetComponent<WorldObject>(),
            }, out WorldPrefabRegistry prefabs);

            int IndexOf(GameObject go)
            {
                Assert.That(registry.TryGetRecord(go.GetComponent<WorldObject>().Guid, out ObjectRecord r));
                Assert.That(r.Mode, Is.EqualTo(ObjectBatchMode.GameObject));
                return r.PrefabIndex;
            }

            Assert.That(prefabs.Prefabs[IndexOf(moved)], Is.SameAs(asset), "position, rotation, scale and name are record data, not overrides");
            Assert.That(IndexOf(red1), Is.EqualTo(IndexOf(red2)), "identical overrides share one variant");
            Assert.That(IndexOf(bright), Is.Not.EqualTo(IndexOf(red1)), "different overrides get their own variant");
            Assert.That(prefabs.Prefabs.Count, Is.EqualTo(3));
            GameObject variant = prefabs.Prefabs[IndexOf(red1)];
            Assert.That(PrefabUtility.GetPrefabAssetType(variant), Is.EqualTo(PrefabAssetType.Variant), "a prefab variant");
            Assert.That(variant.GetComponent<Light>().color, Is.EqualTo(Color.red), "carrying the override");
            Assert.That(prefabs.Prefabs[IndexOf(bright)].GetComponent<Light>().intensity, Is.EqualTo(5f));
        }

        private WorldObject Element(string name, Vector3 position, Action<GameObject> setup)
        {
            var go = Track(new GameObject(name));
            go.transform.position = position;
            setup(go);
            go.AddComponent<WorldObject>().EnsureGuid();
            go.AddComponent<WorldElement>();
            return go.GetComponent<WorldObject>();
        }

        private GameObject Instance(GameObject asset, Vector3 position)
        {
            var go = Track((GameObject)PrefabUtility.InstantiatePrefab(asset));
            go.transform.position = position;
            go.AddComponent<WorldObject>().EnsureGuid();
            return go;
        }

        private static void Modify(GameObject instance, Action<Light> change)
        {
            Light light = instance.GetComponent<Light>();
            change(light);
            PrefabUtility.RecordPrefabInstancePropertyModifications(light);
        }

        private WorldObjectRegistry Collect(List<WorldObject> objects, out WorldPrefabRegistry prefabs)
        {
            var registry = Track(ScriptableObject.CreateInstance<WorldObjectRegistry>());
            var resolver = new PrefabResolver(() => Folder, true);
            var globals = new List<GlobalPlacement>();
            ObjectCollector.Collect(objects, Grid, registry, resolver, globals);
            prefabs = Track(ScriptableObject.CreateInstance<WorldPrefabRegistry>());
            prefabs.SetContent(resolver.Prefabs, resolver.Tags, globals, "test");
            return registry;
        }

        private ChunkArchive Bake(WorldObjectRegistry registry)
        {
            string cache = Path.Combine(_root, "objects");
            var context = new BakeContext { Name = "T30", Grid = Grid, Objects = registry };
            using (var baker = new WorldBaker(context, cache, new IBakeStep[] { new ObjectBakeStep() }, Array.Empty<IWorldBakeProcessor>()))
            {
                baker.RunToCompletion();
            }

            return ChunkArchive.Open(Path.Combine(cache, ArchivePaths.ArchiveFileName));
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

        private static void Run(ChunkStreamer streamer, ElementLayer elements, PointInterestSource viewer, List<float3> path)
        {
            ElementSettings settings = ElementSettings.Default;
            for (int i = 0; i < path.Count; i++)
            {
                viewer.Position = path[i];
                for (int k = 0; k < 3; k++)
                {
                    streamer.Tick();
                    elements.Tick(viewer.Position, settings);
                }
            }
        }

        private T Track<T>(T obj) where T : UnityEngine.Object
        {
            _destroy.Add(obj);
            return obj;
        }
    }
}
