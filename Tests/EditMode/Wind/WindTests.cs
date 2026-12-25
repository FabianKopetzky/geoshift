using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Benchmarks;
using LowPolyWorldbuilder.Editor.Inspectors;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming.Instancing;
using LowPolyWorldbuilder.Wind;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-27: the wind system (zones, CPU sampler, shader data), wind materials and the rock-and-tree render check.</summary>
    public class WindTests
    {
        private static string SubgraphPath => PackagePaths.GetToolPath("Shaders/Include/LPW Wind.shadersubgraph");

        private readonly List<UnityEngine.Object> _destroy = new List<UnityEngine.Object>();
        private readonly List<IDisposable> _dispose = new List<IDisposable>();
        private NativeScope _scope;

        [SetUp]
        public void SetUp() => _scope = new NativeScope("T27Test");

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
            WindSystem.ClearShaderGlobals();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak: " + _scope.Report());
            _scope.Dispose();
        }

        [Test]
        public void SamplerReturnsTheGlobalWindOutsideZonesAndTheZoneWindInside()
        {
            WindSystem wind = Steady(new float3(1f, 0f, 0f), 1f);
            var zone = new TestZone(new WindZoneData
            {
                Shape = WindZoneShape.Box, Center = new float3(50f, 0f, 0f), Rotation = quaternion.identity, HalfExtents = new float3(10f), Falloff = 4f,
                Direction = new float3(0f, 0f, 1f), Strength = 3f, Blend = WindBlendMode.Override,
            });
            wind.AddZone(zone);
            wind.Tick(0.5f);

            foreach (float3 p in new[] { new float3(0f, 0f, 0f), new float3(-100f, 5f, 30f), new float3(30f, 0f, 0f), new float3(50f, 0f, 30f) })
            {
                AssertVector(wind.Sample(p), new float3(1f, 0f, 0f), "outside at " + p);
            }

            foreach (float3 p in new[] { new float3(50f, 0f, 0f), new float3(41f, 9f, -9f), new float3(60f, 0f, 10f) })
            {
                AssertVector(wind.Sample(p), new float3(0f, 0f, 3f), "inside at " + p);
            }

            // Half way through the falloff: smoothstep weight 0.5.
            AssertVector(wind.Sample(new float3(62f, 0f, 0f)), new float3(0.5f, 0f, 1.5f), "in the falloff");

            // Rotated box: the zone's own axes count.
            zone.Data.Rotation = quaternion.RotateY(math.radians(45f));
            wind.CollectZones();
            AssertVector(wind.Sample(new float3(50f + 13f, 0f, 0f)), new float3(0f, 0f, 3f), "inside the rotated box corner region");
            AssertVector(wind.Sample(new float3(50f + 13f, 0f, 13f)), new float3(1f, 0f, 0f), "outside the rotated box");
        }

        [Test]
        public void ZonesBlendByModeAndPriorityAndTheLimitDropsTheLowest()
        {
            WindSystem wind = Steady(new float3(1f, 0f, 0f), 1f);
            var additive = new TestZone(new WindZoneData
            {
                Shape = WindZoneShape.Sphere, Center = float3.zero, HalfExtents = new float3(10f), Direction = new float3(0f, 0f, 1f), Strength = 2f,
                Blend = WindBlendMode.Additive, Priority = 0,
            });
            wind.AddZone(additive);
            wind.CollectZones();
            AssertVector(wind.Sample(float3.zero), new float3(1f, 0f, 2f), "additive zone adds");

            var low = new TestZone(new WindZoneData { Shape = WindZoneShape.Global, Direction = new float3(-1f, 0f, 0f), Strength = 4f, Blend = WindBlendMode.Override, Priority = 1 });
            var high = new TestZone(new WindZoneData { Shape = WindZoneShape.Global, Direction = new float3(0f, 0f, -1f), Strength = 5f, Blend = WindBlendMode.Override, Priority = 2 });
            wind.AddZone(high);
            wind.AddZone(low);
            wind.CollectZones();
            Assert.That(wind.GetActiveZone(0).Priority, Is.EqualTo(0));
            Assert.That(wind.GetActiveZone(2).Priority, Is.EqualTo(2), "applied from low to high priority, not registration order");
            AssertVector(wind.Sample(new float3(500f, 0f, 0f)), new float3(0f, 0f, -5f), "the highest priority override wins");

            wind.ZoneLimit = 2;
            wind.CollectZones();
            Assert.That(wind.ActiveZoneCount, Is.EqualTo(2));
            Assert.That(wind.GetActiveZone(0).Priority, Is.EqualTo(1), "the lowest priority zone is dropped");

            high.Active = false;
            wind.CollectZones();
            AssertVector(wind.Sample(new float3(500f, 0f, 0f)), new float3(-4f, 0f, 0f), "disabled zones are ignored");
        }

        [Test]
        public void CrossingAZoneBorderChangesTheWindSmoothly()
        {
            WindSystem wind = Steady(new float3(1f, 0f, 0f), 1f);
            wind.AddZone(new TestZone(new WindZoneData
            {
                Shape = WindZoneShape.Box, Center = float3.zero, Rotation = quaternion.identity, HalfExtents = new float3(10f), Falloff = 5f,
                Direction = new float3(0f, 0f, 1f), Strength = 2f, Blend = WindBlendMode.Override,
            }));
            wind.CollectZones();

            // Walk from inside to outside in 1 cm steps: the wind never jumps.
            const float Step = 0.01f;
            float3 previous = wind.Sample(new float3(0f, 0f, 0f));
            float largest = 0f;
            for (float x = Step; x <= 20f; x += Step)
            {
                float3 current = wind.Sample(new float3(x, 0f, 0f));
                largest = math.max(largest, math.length(current - previous));
                previous = current;
            }

            // The full change is |(0,0,2) - (1,0,0)| = 2.24 over 5 m; smoothstep's steepest slope is 1.5 / 5 m.
            Assert.That(largest, Is.LessThan(2.24f * 1.5f / 5f * Step * 1.05f), "largest change per centimetre");
            AssertVector(previous, new float3(1f, 0f, 0f), "global wind beyond the falloff");
        }

        [Test]
        public void GustsAndTurbulenceVaryAroundTheBaseWindAndMatchBetweenSystems()
        {
            var a = new WindSystem();
            var b = new WindSystem();
            _dispose.Add(a);
            _dispose.Add(b);
            a.Global = new WindParameters { Direction = new float3(0f, 0f, 1f), Strength = 1f, Speed = 5f, Turbulence = 0.3f, Gust = 0.5f, GustFrequency = 0.2f, NoiseScale = 40f };
            b.Global = a.Global;

            float sumAlong = 0f, sumSide = 0f, min = float.MaxValue, max = float.MinValue;
            const int Samples = 4000;
            var rng = new Rng(3u);
            for (int i = 0; i < Samples; i++)
            {
                var p = new float3(rng.NextFloat(-500f, 500f), 0f, rng.NextFloat(-500f, 500f));
                float t = rng.NextFloat(0f, 600f);
                float3 w = a.Sample(p, t);
                Assert.That(b.Sample(p, t), Is.EqualTo(w), "deterministic");
                sumAlong += w.z;
                sumSide += w.x;
                min = math.min(min, w.z);
                max = math.max(max, w.z);
                Assert.That(w.y, Is.EqualTo(0f));
                Assert.That(w.z, Is.GreaterThanOrEqualTo(0f), "gusts never reverse the wind");
            }

            Assert.That(sumAlong / Samples, Is.InRange(0.75f, 1.25f), "mean strength along the wind");
            Assert.That(math.abs(sumSide / Samples), Is.LessThan(0.1f), "turbulence averages out sideways");
            Assert.That(max - min, Is.GreaterThan(0.5f), "gusts vary the strength");

            // The noise tiles like the repeat-wrapped texture.
            WindNoise noise = a.Noise;
            for (int i = 0; i < 100; i++)
            {
                float2 uv = rng.NextFloat2() * 4f - 2f;
                Assert.That(noise.Sample(uv + new float2(1f, -3f)), Is.EqualTo(noise.Sample(uv)).Within(1e-4f));
            }
        }

        [Test]
        public void ShaderDataUploadsZonesOnlyWhenChangedWithoutGarbage()
        {
            WindSystem wind = Steady(new float3(1f, 0f, 0f), 1f);
            var zone = new TestZone(new WindZoneData { Shape = WindZoneShape.Sphere, Center = float3.zero, HalfExtents = new float3(5f), Direction = new float3(0f, 0f, 1f), Strength = 1f });
            wind.AddZone(zone);
            for (int i = 0; i < 10; i++)
            {
                wind.Tick(0.016f);
                wind.Upload();
            }

            Assert.That(wind.ZoneUploads, Is.EqualTo(1), "a still zone is uploaded once");
            Assert.That(Shader.GetGlobalVector("_LPW_WindParams").x, Is.EqualTo(wind.Time).Within(1e-5f), "time every frame");
            Assert.That(Shader.GetGlobalVector("_LPW_WindGlobal1").w, Is.EqualTo(1f), "zone count");

            zone.Data.Center = new float3(1f, 0f, 0f);
            wind.Tick(0.016f);
            wind.Upload();
            Assert.That(wind.ZoneUploads, Is.EqualTo(2), "a moved zone is uploaded again");

            long before = GC.GetAllocatedBytesForCurrentThread();
            float3 sum = float3.zero;
            for (int i = 0; i < 200; i++)
            {
                zone.Data.Center = new float3(i, 0f, 0f);
                wind.Tick(0.016f);
                wind.Upload();
                sum += wind.Sample(new float3(i, 0f, 3f));
            }

            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero, "Tick, Upload and Sample allocate nothing");
            Assert.That(math.all(math.isfinite(sum)), Is.True);
        }

        [Test]
        public void WorldWindZoneComponentsRegisterWithWorldsAndSettingsDriveTheGlobalWind()
        {
            var world = new WorldInstance("T27 Wind");
            _dispose.Add(world);
            var go = new GameObject("T27 Zone");
            _destroy.Add(go);
            go.transform.SetPositionAndRotation(new Vector3(10f, 0f, 0f), Quaternion.LookRotation(Vector3.back));
            var zone = go.AddComponent<WorldWindZone>();
            zone.Shape = WindZoneShape.Sphere;
            zone.Radius = 4f;
            zone.Falloff = 0f;
            zone.Strength = 2f;
            zone.Turbulence = 0f;
            zone.Gust = 0f;
            Assert.That(world.Wind.Sources, Has.Member(zone), "enabled zones register with loaded worlds");

            WindSettings settings = world.Settings.Wind;
            settings.Direction = 90f;
            settings.Strength = 1.5f;
            settings.Gust = 0f;
            settings.Turbulence = 0f;
            settings.Quality = WindQuality.Low;
            world.Settings.Wind = settings;
            Assert.That(world.Wind.Quality, Is.EqualTo(WindQuality.Low));
            world.Wind.CollectZones();
            AssertVector(world.Wind.Sample(new float3(-50f, 0f, 0f)), new float3(1.5f, 0f, 0f), "settings: 90 degrees blows toward +X");
            AssertVector(world.Wind.Sample(new float3(10f, 0f, 0f)), new float3(0f, 0f, -2f), "the zone blows along its forward axis");

            zone.enabled = false;
            Assert.That(world.Wind.Sources, Has.No.Member(zone));
            var later = new WorldInstance("T27 Later");
            _dispose.Add(later);
            zone.enabled = true;
            Assert.That(later.Wind.Sources, Has.Member(zone), "worlds loaded later see the zone too");
        }

        [Test]
        public void WindMaterialsCarryTheTypeSettingsAndTheShaderAndSubgraphImport()
        {
            Shader shader = WorldResources.Load().FoliageShader;
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, "LPWFoliageLit compiles");
            var renderer = new InstanceBatchRenderer(64, _scope);
            _dispose.Add(renderer);
            var set = new FoliageRenderSet(renderer, shader);
            _dispose.Add(set);

            var source = Track(new Material(Shader.Find("Universal Render Pipeline/Lit")));
            Material none = set.ConvertMaterial(source, default);
            Material tree = set.ConvertMaterial(source, new FoliageMaterialWind(WindMode.Tree, WindMaskSource.HeightAbovePivot, 6.5f, 1f));
            Material grass = set.ConvertMaterial(source, new FoliageMaterialWind(WindMode.Grass, WindMaskSource.VertexColor, 0.4f, 0.5f));
            Assert.That(none.GetFloat("_WindMode"), Is.EqualTo(0f));
            Assert.That(tree.GetFloat("_WindMode"), Is.EqualTo(3f));
            Assert.That(tree.GetFloat("_WindHeight"), Is.EqualTo(6.5f).Within(1e-4f));
            Assert.That(grass.GetFloat("_WindMask"), Is.EqualTo(1f));
            Assert.That(grass.GetFloat("_WindResponse"), Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(set.ConvertMaterial(source, new FoliageMaterialWind(WindMode.Tree, WindMaskSource.HeightAbovePivot, 6.501f, 1f)), Is.SameAs(tree), "near sizes share");
            Assert.That(set.ConvertedMaterialCount, Is.EqualTo(3));

            // Custom keeps a DOTS-capable source material; LPWFoliageLit materials without wind stay as they are.
            var own = Track(new Material(shader));
            Assert.That(set.ConvertMaterial(own, new FoliageMaterialWind(WindMode.Custom, WindMaskSource.HeightAbovePivot, 1f, 1f)), Is.SameAs(own));
            Assert.That(set.ConvertMaterial(own, default), Is.SameAs(own));
            Assert.That(set.ConvertMaterial(own, new FoliageMaterialWind(WindMode.Bush, WindMaskSource.HeightAbovePivot, 1f, 1f)).GetFloat("_WindMode"), Is.EqualTo(2f));

            UnityEngine.Object subgraph = AssetDatabase.LoadMainAssetAtPath(SubgraphPath);
            Assert.That(subgraph, Is.Not.Null, "the LPW Wind subgraph imports");
            Assert.That(subgraph.GetType().Name, Is.EqualTo("SubGraphAsset"));
            var valid = subgraph.GetType().GetField("isValid", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (valid != null)
            {
                Assert.That(valid.GetValue(subgraph), Is.EqualTo(true), "the subgraph is valid (its Custom Function finds LPWWind.hlsl)");
            }
        }

        [Test]
        public void ARockAndATreeInOneZoneOnlyTheTreeMoves()
        {
            if (!FoliagePackAssets.Available)
            {
                Assert.Ignore("The Low Poly Nature Pack - Lite is not imported.");
            }

            var rockPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(FoliagePackAssets.PackFolder + "/Rocks/LP_Rock_01.prefab");
            Assert.That(rockPrefab, Is.Not.Null);
            FoliageType rock = Track(FoliageTypeCreator.CreateFromPrefab(rockPrefab));
            rock.WindMode = WindMode.None;
            FoliageType tree = Track(FoliageTypeCreator.CreateFromPrefab(FoliagePackAssets.Tree));
            tree.WindMode = WindMode.Tree;
            var types = new[] { rock, tree };

            var renderer = new InstanceBatchRenderer(64, _scope);
            _dispose.Add(renderer);
            Assert.That(renderer.Supported, Is.True);
            var set = new FoliageRenderSet(renderer, WorldResources.Load().FoliageShader);
            _dispose.Add(set);
            set.Build(types);

            using (var grid = new FoliageGrid(_scope, 128f, new FoliageTypeTable(types)))
            {
                grid.Add(new float3(-5f, 0f, 0f), 0, 0, quaternion.identity, new float3(2f), new float3(0f, 1f, 0f), 1u);
                grid.Add(new float3(5f, 0f, 0f), 1, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), 2u);
                var cull = new NativeList<InstanceCullData>(16, Allocator.Persistent);
                var matrices = new NativeList<PackedMatrix>(16, Allocator.Persistent);
                var tints = new NativeList<float4>(16, Allocator.Persistent);
                var range = new NativeArray<float>(2, Allocator.Persistent);
                try
                {
                    foreach (int2 t in grid.SortedTiles())
                    {
                        FoliageTile tile = grid.GetTile(t);
                        new FoliageConvertJob
                        {
                            Instances = tile.Instances, Quantizer = tile.Quantizer, GroupOf = set.GroupOf, Info = set.Info, GroupDistance = set.GroupDrawDistance,
                            Cutoff = -1f, Cull = cull, Matrices = matrices, Tints = tints, Range = range,
                        }.Run();
                        int alloc = renderer.Allocate(cull.Length);
                        renderer.Write(alloc, cull.AsArray(), matrices.AsArray(), tints.AsArray());
                    }
                }
                finally
                {
                    cull.Dispose();
                    matrices.Dispose();
                    tints.Dispose();
                    range.Dispose();
                }
            }

            var cameraObject = Track(new GameObject("T27 Camera"));
            var camera = cameraObject.AddComponent<Camera>();
            camera.transform.SetPositionAndRotation(new Vector3(0f, 3.5f, -18f), Quaternion.Euler(4f, 0f, 0f));
            camera.fieldOfView = 50f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.55f, 0.7f, 0.9f);
            var lightObject = Track(new GameObject("T27 Sun"));
            var light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.None;
            lightObject.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            // One strong wind zone over both.
            var wind = new WindSystem();
            _dispose.Add(wind);
            wind.Global = new WindParameters { Direction = new float3(1f, 0f, 0f), Strength = 0f, NoiseScale = 40f };
            wind.AddZone(new TestZone(new WindZoneData
            {
                Shape = WindZoneShape.Box, Center = float3.zero, Rotation = quaternion.identity, HalfExtents = new float3(20f), Direction = new float3(1f, 0f, 0f),
                Strength = 3f, Speed = 4f, Turbulence = 0.3f, Gust = 0.5f, Blend = WindBlendMode.Override,
            }));
            wind.Quality = WindQuality.High;
            wind.SimplifyDistance = 200f;

            renderer.Update();
            bool wasAsync = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            Color32[] calm, windy, later;
            try
            {
                WindSystem.ClearShaderGlobals();
                Capture(camera, "T-27_Wind_Calm");
                calm = Capture(camera, "T-27_Wind_Calm");
                wind.Tick(1.3f);
                wind.Upload();
                windy = Capture(camera, "T-27_Wind_Windy");
                wind.Tick(0.7f);
                wind.Upload();
                later = Capture(camera, "T-27_Wind_Later");
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = wasAsync;
            }

            Count(calm, windy, out int rockChanged, out int treeChanged, out int rockPixels, out int treePixels);
            Count(windy, later, out int rockChanged2, out int treeChanged2, out _, out _);
            Debug.Log($"T-27 rock and tree: rock covers {rockPixels} px, tree {treePixels} px; calm→windy changed rock {rockChanged}, tree {treeChanged}; " +
                      $"windy→later changed rock {rockChanged2}, tree {treeChanged2}.");
            Assert.That(rockPixels, Is.GreaterThan(500), "the rock is in view");
            Assert.That(treePixels, Is.GreaterThan(2000), "the tree is in view");
            Assert.That(rockChanged + rockChanged2, Is.Zero, "the rock (Wind Mode None) never moves");
            Assert.That(treeChanged, Is.GreaterThan(treePixels / 50), "the tree bends in the wind");
            Assert.That(treeChanged2, Is.GreaterThan(0), "and keeps moving");
        }

        private static void Count(Color32[] a, Color32[] b, out int leftChanged, out int rightChanged, out int leftCovered, out int rightCovered)
        {
            const int Width = 640;
            leftChanged = rightChanged = leftCovered = rightCovered = 0;
            Color32 sky = a[0];
            for (int i = 0; i < a.Length; i++)
            {
                bool left = i % Width < Width / 2;
                bool changed = math.abs(a[i].r - b[i].r) + math.abs(a[i].g - b[i].g) + math.abs(a[i].b - b[i].b) > 12;
                bool covered = math.abs(a[i].r - sky.r) + math.abs(a[i].g - sky.g) + math.abs(a[i].b - sky.b) > 12;
                if (left)
                {
                    leftChanged += changed ? 1 : 0;
                    leftCovered += covered ? 1 : 0;
                }
                else
                {
                    rightChanged += changed ? 1 : 0;
                    rightCovered += covered ? 1 : 0;
                }
            }
        }

        private WindSystem Steady(float3 direction, float strength)
        {
            var wind = new WindSystem { Global = new WindParameters { Direction = direction, Strength = strength, Speed = 3f, NoiseScale = 50f } };
            _dispose.Add(wind);
            return wind;
        }

        private static void AssertVector(float3 actual, float3 expected, string message)
        {
            Assert.That(math.length(actual - expected), Is.LessThan(1e-3f), message + ": expected " + expected + ", got " + actual);
        }

        private static Color32[] Capture(Camera camera, string name)
        {
            const int Width = 640, Height = 360;
            var rt = new RenderTexture(Width, Height, 24);
            RenderTexture previous = RenderTexture.active;
            try
            {
                camera.targetTexture = rt;
                camera.Render();
                RenderTexture.active = rt;
                var texture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                texture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                texture.Apply();
                string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "LPW", "Screens"));
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, name + ".png"), texture.EncodeToPNG());
                Color32[] pixels = texture.GetPixels32();
                UnityEngine.Object.DestroyImmediate(texture);
                return pixels;
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }

        private T Track<T>(T o) where T : UnityEngine.Object
        {
            _destroy.Add(o);
            return o;
        }

        /// <summary>A zone source for tests.</summary>
        private sealed class TestZone : IWindZoneSource
        {
            public WindZoneData Data;
            public bool Active = true;

            public TestZone(WindZoneData data) => Data = data;

            public bool IsZoneActive => Active;

            public WindZoneData Zone => Data;
        }
    }
}
