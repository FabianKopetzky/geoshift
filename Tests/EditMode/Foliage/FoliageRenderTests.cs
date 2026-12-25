using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Benchmarks;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Instancing;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-24: the instance renderer (culling, LODs, thinning, draw commands), pack foliage through BRG, and the streamed foliage layer.</summary>
    public class FoliageRenderTests
    {
        private const string TempFolder = "Assets/_LPW_T24_Temp";

        private NativeScope _scope;
        private string _root;
        private readonly List<UnityEngine.Object> _destroy = new List<UnityEngine.Object>();
        private readonly List<IDisposable> _dispose = new List<IDisposable>();

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("T24Test");
            _root = Path.Combine(Path.GetTempPath(), "LPW_T24_" + Guid.NewGuid().ToString("N"));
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

            if (AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.DeleteAsset(TempFolder);
            }
        }

        [Test]
        public void CullingPicksLodsByDistanceAndScaleAndHonoursDrawDistanceAndFrustum()
        {
            InstanceBatchRenderer renderer = NewRenderer();
            int group = renderer.AddGroup(Desc(3, 50f, ShadowCastingMode.On, 10f, 30f));
            var positions = new[] { new float3(5f, 0f, 0f), new float3(20f, 0f, 0f), new float3(40f, 0f, 0f), new float3(60f, 0f, 0f), new float3(20f, 0f, 1f), new float3(-20f, 0f, 0f) };
            var scales = new[] { 1f, 1f, 1f, 1f, 3f, 1f };
            int alloc = Write(renderer, positions, scales, group);
            Assert.That(renderer.InstanceCount, Is.EqualTo(6));

            using (var visible = new NativeList<int>(16, Allocator.Persistent))
            {
                // No frustum: everything within 50 m, LOD0 for 5 m and the scaled instance (20 m / 3), LOD1 at 20 m, LOD2 at 40 m.
                int commands = renderer.Evaluate(float3.zero, null, 60f, false, visible);
                Assert.That(commands, Is.EqualTo(3), "one command per LOD with visible instances");
                CollectionAssert.AreEqual(new[] { 0, 4, 1, 5, 2 }, Local(visible), "LOD0: 5 m and the large one; LOD1: 20 m both sides; LOD2: 40 m");

                // A camera looking along +X culls the instance behind it.
                var camera = new GameObject("T24 Camera").AddComponent<Camera>();
                _destroy.Add(camera.gameObject);
                camera.transform.SetPositionAndRotation(Vector3.zero, Quaternion.LookRotation(Vector3.right));
                camera.fieldOfView = 60f;
                Plane[] planes = GeometryUtility.CalculateFrustumPlanes(camera);
                renderer.Evaluate(float3.zero, planes, 60f, false, visible);
                CollectionAssert.AreEquivalent(new[] { 0, 1, 2, 4 }, Local(visible), "frustum culls the instance behind the camera");

                // Draw distance multiplier: half the distance drops the 40 m instance.
                renderer.SetGroupDistanceScale(group, 0.5f);
                renderer.Evaluate(float3.zero, null, 60f, false, visible);
                CollectionAssert.AreEquivalent(new[] { 0, 1, 4, 5 }, Local(visible));
            }

            renderer.Free(alloc);
            Assert.That(renderer.InstanceCount, Is.Zero);
            Assert.That(renderer.Evaluate(float3.zero, null, 60f), Is.Zero);
        }

        [Test]
        public void DensityThinningIsDeterministicAndNested()
        {
            InstanceBatchRenderer renderer = NewRenderer();
            int group = renderer.AddGroup(Desc(1, 1000f, ShadowCastingMode.On));
            const int Count = 20000;
            var rng = new Rng(11u);
            var positions = new float3[Count];
            var scales = new float[Count];
            for (int i = 0; i < Count; i++)
            {
                positions[i] = new float3(rng.NextFloat(-200f, 200f), 0f, rng.NextFloat(-200f, 200f));
                scales[i] = 1f;
            }

            Write(renderer, positions, scales, group);
            using (var visible = new NativeList<int>(Count, Allocator.Persistent))
            {
                renderer.Evaluate(float3.zero, null, 60f, false, visible);
                Assert.That(visible.Length, Is.EqualTo(Count));
                renderer.DensityScale = 0.5f;
                renderer.Evaluate(float3.zero, null, 60f, false, visible);
                var half = new HashSet<int>(visible.AsArray());
                Assert.That(half.Count, Is.InRange(Count * 0.47f, Count * 0.53f), "about half");
                renderer.DensityScale = 0.25f;
                renderer.Evaluate(float3.zero, null, 60f, false, visible);
                var quarter = new HashSet<int>(visible.AsArray());
                Assert.That(quarter.IsSubsetOf(half), Is.True, "thinning removes instances in a fixed order");
                renderer.DensityScale = 0.5f;
                renderer.Evaluate(float3.zero, null, 60f, false, visible);
                Assert.That(new HashSet<int>(visible.AsArray()).SetEquals(half), Is.True, "the same instances come back");
                renderer.DensityScale = 1f;
                renderer.Evaluate(float3.zero, null, 60f, false, visible);
                Assert.That(visible.Length, Is.EqualTo(Count));
            }
        }

        [Test]
        public void DrawCommandsScaleWithGroupsAndLodsNotWithChunks()
        {
            foreach (int chunks in new[] { 4, 64 })
            {
                InstanceBatchRenderer renderer = NewRenderer();
                int a = renderer.AddGroup(Desc(3, 400f, ShadowCastingMode.On, 30f, 90f));
                int b = renderer.AddGroup(Desc(3, 400f, ShadowCastingMode.On, 30f, 90f));
                int c = renderer.AddGroup(Desc(1, 400f, ShadowCastingMode.Off));
                int side = (int)math.sqrt(chunks);
                float chunkSize = 300f / side;
                var rng = new Rng(3u);
                for (int cz = 0; cz < side; cz++)
                {
                    for (int cx = 0; cx < side; cx++)
                    {
                        // Each "chunk" is its own allocation with instances of all three groups.
                        var positions = new List<float3>();
                        var groups = new List<int>();
                        for (int i = 0; i < 300; i++)
                        {
                            positions.Add(new float3(cx * chunkSize + rng.NextFloat(0f, chunkSize) - 150f, 0f, cz * chunkSize + rng.NextFloat(0f, chunkSize) - 150f));
                            groups.Add(i % 3 == 0 ? a : i % 3 == 1 ? b : c);
                        }

                        Write(renderer, positions.ToArray(), null, groups.ToArray());
                    }
                }

                int commands = renderer.Evaluate(float3.zero, null, 60f);
                Assert.That(commands, Is.EqualTo(3 + 3 + 1), chunks + " chunks: one command per group and LOD");
                Assert.That(renderer.Evaluate(float3.zero, null, 60f, true), Is.EqualTo(3 + 3), "shadow view: casters only");
            }
        }

        [Test]
        public void ShadowViewUsesTheShadowDistance()
        {
            InstanceBatchRenderer renderer = NewRenderer();
            int caster = renderer.AddGroup(Desc(1, 500f, ShadowCastingMode.On));
            int shadowOnly = renderer.AddGroup(Desc(1, 500f, ShadowCastingMode.ShadowsOnly));
            Write(renderer, new[] { new float3(10f, 0f, 0f), new float3(100f, 0f, 0f), new float3(10f, 0f, 5f) }, null, new[] { caster, caster, shadowOnly });
            renderer.ShadowDistance = 50f;
            using (var visible = new NativeList<int>(8, Allocator.Persistent))
            {
                renderer.Evaluate(float3.zero, null, 60f, false, visible);
                CollectionAssert.AreEquivalent(new[] { 0, 1 }, Local(visible), "camera: shadows-only groups are not drawn");
                renderer.Evaluate(float3.zero, null, 60f, true, visible);
                CollectionAssert.AreEquivalent(new[] { 0, 2 }, Local(visible), "shadow view: within 50 m, shadows-only included");
            }
        }

        [Test]
        public void TransparentSourceMaterialsAreDrawnAlphaClipped()
        {
            var renderer = new InstanceBatchRenderer(16, _scope);
            _dispose.Add(renderer);
            var set = new FoliageRenderSet(renderer, WorldResources.Load().FoliageShader);
            _dispose.Add(set);
            var opaque = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            var transparent = new Material(opaque);
            transparent.SetFloat("_Surface", 1f);
            transparent.renderQueue = 3000;
            var cutout = new Material(opaque);
            cutout.SetFloat("_AlphaClip", 1f);
            cutout.SetFloat("_Cutoff", 0.3f);
            _destroy.Add(opaque);
            _destroy.Add(transparent);
            _destroy.Add(cutout);

            Assert.That(set.ConvertMaterial(opaque).IsKeywordEnabled("_ALPHATEST_ON"), Is.False, "opaque stays opaque");
            Material t = set.ConvertMaterial(transparent);
            Assert.That(t.IsKeywordEnabled("_ALPHATEST_ON"), Is.True, "transparent cards are clipped instead of drawn as opaque quads");
            Assert.That(t.GetFloat("_Cutoff"), Is.EqualTo(0.5f));
            Assert.That(set.ConvertMaterial(cutout).GetFloat("_Cutoff"), Is.EqualTo(0.3f).Within(1e-5f), "alpha-tested sources keep their cutoff");
        }

        [Test]
        public void AlphaClipVariantsAreNotStrippedFromBuilds()
        {
            // Only materials converted at runtime enable the keyword, so a shader_feature variant would be missing in players (T28-10).
            string source = File.ReadAllText(AssetDatabase.GetAssetPath(WorldResources.Load().FoliageShader));
            Assert.That(source, Does.Not.Match(@"#pragma\s+shader_feature\w*[^\r\n]*_ALPHATEST_ON"));
            int passes = System.Text.RegularExpressions.Regex.Matches(source, @"\bHLSLPROGRAM\b").Count;
            int declared = System.Text.RegularExpressions.Regex.Matches(source, @"#pragma\s+multi_compile\w*[^\r\n]*_ALPHATEST_ON").Count;
            Assert.That(passes, Is.GreaterThan(0));
            Assert.That(declared, Is.EqualTo(passes), "every pass clips");
        }

        [Test]
        public void PackFoliageDrawsThroughTheBatchRendererGroup()
        {
            if (!FoliagePackAssets.Available)
            {
                Assert.Ignore("The Low Poly Nature Pack - Lite is not imported.");
            }

            FoliageType[] types = FoliagePackAssets.CreateTypes(TempFolder);
            Assert.That(types[2].Variants[0].Meshes.LodCount, Is.EqualTo(3), "tree with three LODs");
            Assert.That(types[2].Variants[0].Meshes.HasLodGroup, Is.True);

            InstanceBatchRenderer renderer = NewRenderer();
            Assert.That(renderer.Supported, Is.True, "BRG raw buffers on this device (" + SystemInfo.graphicsDeviceType + ")");
            var set = new FoliageRenderSet(renderer, WorldResources.Load().FoliageShader);
            _dispose.Add(set);
            set.Build(types);
            Assert.That(set.GroupCount, Is.EqualTo(3));
            Assert.That(set.ConvertedMaterialCount, Is.GreaterThan(0));
            types[1].DrawDistance = 300f;
            types[2].DrawDistance = 1000f;
            set.Build(types);

            // Grass around the camera, bushes in a ring, trees along a line from near to far (all three LODs).
            using (var grid = new FoliageGrid(_scope, 128f, new FoliageTypeTable(types)))
            {
                var rng = new Rng(9u);
                uint seed = 1u;
                for (int i = 0; i < 6000; i++)
                {
                    float2 p = rng.NextFloat2() * 60f - 30f + new float2(0f, 35f);
                    grid.Add(new float3(p.x, 0f, p.y), 0, 0, quaternion.RotateY(rng.NextFloat(0f, 6.28f)), new float3(rng.NextFloat(0.8f, 1.3f)), new float3(0f, 1f, 0f), seed++);
                }

                for (int i = 0; i < 300; i++)
                {
                    float2 p = rng.NextFloat2() * 120f - 60f + new float2(0f, 70f);
                    grid.Add(new float3(p.x, 0f, p.y), 1, 0, quaternion.RotateY(rng.NextFloat(0f, 6.28f)), new float3(1f), new float3(0f, 1f, 0f), seed++);
                }

                for (int i = 0; i < 40; i++)
                {
                    grid.Add(new float3((i % 2 == 0 ? -1f : 1f) * (8f + i * 0.5f), 0f, 15f + i * 12f), 2, 0, quaternion.RotateY(i), new float3(1f), new float3(0f, 1f, 0f), seed++);
                }

                var cull = new NativeList<InstanceCullData>(8192, Allocator.Persistent);
                var matrices = new NativeList<PackedMatrix>(8192, Allocator.Persistent);
                var tints = new NativeList<float4>(8192, Allocator.Persistent);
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

            Assert.That(renderer.InstanceCount, Is.EqualTo(6340));
            using (var visible = new NativeList<int>(8192, Allocator.Persistent))
            {
                int commands = renderer.Evaluate(new float3(0f, 2f, 0f), null, 50f, false, visible);
                Assert.That(commands, Is.GreaterThanOrEqualTo(5), "grass, bush and tree LOD0 to LOD2");
            }

            // Real frames: nothing drawn at density 0, then the foliage.
            var cameraObject = new GameObject("T24 Camera");
            _destroy.Add(cameraObject);
            var camera = cameraObject.AddComponent<Camera>();
            camera.transform.SetPositionAndRotation(new Vector3(0f, 2.5f, -4f), Quaternion.Euler(8f, 0f, 0f));
            camera.fieldOfView = 50f;
            camera.farClipPlane = 1500f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.55f, 0.7f, 0.9f);
            var lightObject = new GameObject("T24 Sun");
            _destroy.Add(lightObject);
            var light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.Soft;
            lightObject.transform.rotation = Quaternion.Euler(45f, 30f, 0f);

            renderer.Update();
            bool wasAsync = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false; // BRG skips draws whose shader variant is still compiling
            Color32[] empty, full, direct;
            bool indirect = renderer.IndirectDraws;
            try
            {
                renderer.DensityScale = 0f;
                empty = Capture(camera, "T-24_Foliage_Empty");
                renderer.DensityScale = 1f;
                Capture(camera, "T-24_Foliage");
                full = Capture(camera, "T-24_Foliage");

                // T-43: direct BatchRendererGroup commands (split by Unity into draws of 256 instances) draw the same image.
                renderer.IndirectDraws = !indirect;
                Capture(camera, "T-43_Foliage_Other");
                direct = Capture(camera, "T-43_Foliage_Other");
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = wasAsync;
                renderer.IndirectDraws = indirect;
            }

            int mismatched = 0;
            for (int i = 0; i < full.Length; i++)
            {
                mismatched += math.abs(full[i].r - direct[i].r) + math.abs(full[i].g - direct[i].g) + math.abs(full[i].b - direct[i].b) > 30 ? 1 : 0;
            }

            Assert.That(indirect, Is.EqualTo(SystemInfo.supportsIndirectArgumentsBuffer), "indirect draws by default where supported");
            Assert.That(mismatched, Is.LessThan(full.Length / 500), "indirect and direct draws give the same image");

            Assert.That(renderer.LastCameraVisible, Is.GreaterThan(1000), "the camera view culled through BRG");
            Assert.That(renderer.LastCameraDrawCommands, Is.GreaterThanOrEqualTo(4));
            int changed = 0;
            for (int i = 0; i < full.Length; i++)
            {
                changed += math.abs(full[i].r - empty[i].r) + math.abs(full[i].g - empty[i].g) + math.abs(full[i].b - empty[i].b) > 30 ? 1 : 0;
            }

            // Grass cards are alpha-clipped (transparent source material), so the blades cover about 5 % of the image.
            Assert.That(changed, Is.GreaterThan(full.Length / 40), "foliage covers part of the image");
            Debug.Log($"T-24 pack render: {renderer.LastCameraVisible} instances drawn with {renderer.LastCameraDrawCommands} draw commands, shadows {renderer.LastShadowVisible}, {changed * 100f / full.Length:F0}% of pixels changed.");
        }

        [Test]
        public void FoliageLayerStreamsTypesByDrawDistanceWithoutGc()
        {
            FoliageType[] types = SyntheticTypes(new[] { 60f, 150f, 400f });
            var grid = new ChunkGrid(1f, 3, 64f);
            string cache = Path.Combine(_root, "cache");
            int total;
            using (var foliage = new FoliageGrid(_scope, 128f, new FoliageTypeTable(types)))
            {
                FoliageTestData.Generate(foliage, 150000, new float2(-512f, -512f), new float2(512f, 512f), types.Length, 4u, 1);
                total = (int)foliage.Count;
                var context = new BakeContext { Name = "T24", Grid = grid, Foliage = foliage, FoliageTypes = types };
                using (var baker = new WorldBaker(context, cache, new IBakeStep[] { new FoliageBakeStep() }, Array.Empty<IWorldBakeProcessor>()))
                {
                    Assert.That(baker.RunToCompletion().FoliageInstances, Is.EqualTo(total));
                }
            }

            ChunkArchive archive = ChunkArchive.Open(Path.Combine(cache, ArchivePaths.ArchiveFileName));
            var source = new BakedChunkSource(archive);
            InstanceBatchRenderer renderer = NewRenderer();
            var set = new FoliageRenderSet(renderer, WorldResources.Load().FoliageShader);
            set.Build(types);
            var layer = new FoliageLayer(source, set, _scope);
            var interests = new InterestSet();
            var viewer = new PointInterestSource(new float3(0f, 30f, 0f), new LayerRadii { Foliage = 600f });
            interests.Add(viewer);
            var streamer = new ChunkStreamer(archive.Grid, interests, StreamingSettings.Default);
            streamer.AddLayer(layer);
            try
            {
                foreach (float2 p in new[] { new float2(0f, 0f), new float2(220f, -140f), new float2(-300f, 260f) })
                {
                    viewer.Position = new float3(p.x, 30f, p.y);
                    Settle(streamer, layer);
                    ExpectVisibleMatchesBruteForce(renderer, set, archive, viewer.Position, types);
                }

                Assert.That(layer.ResidentInstances, Is.LessThan(total), "far chunks load only far-reaching types");

                // Density through the settings: about half, then all again.
                var settings = FoliageSettings.Default;
                settings.Density = 0.5f;
                layer.ApplySettings(settings);
                int all = CountVisible(renderer, viewer.Position);
                settings.Density = 1f;
                layer.ApplySettings(settings);
                Settle(streamer, layer);
                int full = CountVisible(renderer, viewer.Position);
                Assert.That(all, Is.InRange(full * 0.45f, full * 0.55f), "density 0.5 draws about half");

                // Steady-state streaming along a path: warm up once, then measure the same path again.
                var path = new List<float3>();
                for (int i = 0; i < 120; i++)
                {
                    float a = i * 0.0523f;
                    path.Add(new float3(math.cos(a) * 250f, 30f, math.sin(a) * 250f));
                }

                RunPath(streamer, viewer, path);
                RunPath(streamer, viewer, path);
                long before = GC.GetAllocatedBytesForCurrentThread();
                RunPath(streamer, viewer, path);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero, "no GC allocations while streaming foliage");
                Debug.Log($"T-24 foliage streaming: {total:N0} instances baked, {layer.ResidentInstances:N0} resident at the end, {layer.LoadSlotCount} load slots, " +
                          $"renderer capacity {renderer.Capacity:N0} (grew {renderer.GrowCount}x), {allocated} bytes allocated over {path.Count} ticks.");
            }
            finally
            {
                streamer.Dispose();
                set.Dispose();
                source.Dispose();
            }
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

        private static int CountVisible(InstanceBatchRenderer renderer, float3 position)
        {
            using (var visible = new NativeList<int>(1024, Allocator.Persistent))
            {
                renderer.Evaluate(position, null, 60f, false, visible);
                return visible.Length;
            }
        }

        private static void Settle(ChunkStreamer streamer, FoliageLayer layer)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int idle = 0;
            while (idle < 5 && clock.Elapsed.TotalSeconds < 60)
            {
                streamer.Tick();
                bool busy = streamer.IsScanPending(0) || streamer.GetQueueLength(0) > 0 || streamer.CountInState(0, ChunkState.Loading) > 0 || streamer.CountInState(0, ChunkState.Ready) > 0 ||
                            layer.ReloadsInFlight > 0;
                idle = busy ? 0 : idle + 1;
                System.Threading.Thread.Sleep(1);
            }

            Assert.That(idle, Is.GreaterThanOrEqualTo(5), "streaming settled");
        }

        /// <summary>Every baked instance within its type's draw distance of the viewer is drawn (no frustum), and no other.</summary>
        private static void ExpectVisibleMatchesBruteForce(InstanceBatchRenderer renderer, FoliageRenderSet set, ChunkArchive archive, float3 viewer, FoliageType[] types)
        {
            int expected = 0;
            foreach (ChunkArchiveEntry e in archive.Entries)
            {
                using (NativeArray<byte> raw = ReadBlob(archive, e))
                {
                    Assert.That(FoliageBlob.TryRead(raw, out FoliageBlobHeader h, out _, out NativeArray<FoliageInstance> inst), Is.True);
                    for (int i = 0; i < inst.Length; i++)
                    {
                        float d = types[inst[i].TypeId].DrawDistance;
                        expected += math.distancesq(h.Quantizer.Decode(inst[i]), viewer) <= d * d ? 1 : 0;
                    }
                }
            }

            int visible = CountVisible(renderer, viewer);
            Assert.That(visible, Is.InRange(expected - 3, expected + 3), "drawn instances at " + viewer);
        }

        private static unsafe NativeArray<byte> ReadBlob(ChunkArchive archive, ChunkArchiveEntry e)
        {
            var compressed = new byte[e.Length];
            using (FileStream f = File.OpenRead(archive.Path))
            {
                f.Position = e.Offset;
                Assert.That(f.Read(compressed, 0, e.Length), Is.EqualTo(e.Length));
            }

            var raw = new NativeArray<byte>(e.RawLength, Allocator.Persistent);
            fixed (byte* src = compressed)
            {
                Assert.That(Lz4.Decompress(src, e.Length, (byte*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(raw), e.RawLength), Is.EqualTo(e.RawLength));
            }

            return raw;
        }

        private FoliageType[] SyntheticTypes(float[] drawDistances)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _destroy.Add(cube);
            UnityEngine.Object.DestroyImmediate(cube.GetComponent<Collider>());
            cube.GetComponent<MeshRenderer>().sharedMaterial = Track(new Material(WorldResources.Load().FoliageShader));
            var types = new FoliageType[drawDistances.Length];
            for (int i = 0; i < types.Length; i++)
            {
                types[i] = Track(ScriptableObject.CreateInstance<FoliageType>());
                types[i].AddVariant(cube);
                types[i].DrawDistance = drawDistances[i];
            }

            return types;
        }

        private InstanceBatchRenderer NewRenderer()
        {
            var renderer = new InstanceBatchRenderer(1024, _scope);
            _dispose.Add(renderer);
            return renderer;
        }

        private InstanceGroupDesc Desc(int lods, float drawDistance, ShadowCastingMode shadows, params float[] switches)
        {
            Mesh mesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            Material material = Track(new Material(WorldResources.Load().FoliageShader));
            var desc = new InstanceGroupDesc { DrawDistance = drawDistance, Shadows = shadows };
            for (int l = 0; l < lods; l++)
            {
                var lod = new InstanceLodDesc { SwitchDistance = l < switches.Length ? switches[l] : 0f };
                lod.Parts.Add(new InstanceDrawPart { Mesh = mesh, Material = material });
                desc.Lods.Add(lod);
            }

            return desc;
        }

        private static int Write(InstanceBatchRenderer renderer, float3[] positions, float[] scales, int group) =>
            Write(renderer, positions, scales, Fill(positions.Length, group));

        private static int[] Fill(int n, int value)
        {
            var a = new int[n];
            for (int i = 0; i < n; i++)
            {
                a[i] = value;
            }

            return a;
        }

        private static int Write(InstanceBatchRenderer renderer, float3[] positions, float[] scales, int[] groups)
        {
            int n = positions.Length;
            var cull = new NativeArray<InstanceCullData>(n, Allocator.Persistent);
            var matrices = new NativeArray<PackedMatrix>(n, Allocator.Persistent);
            var tints = new NativeArray<float4>(n, Allocator.Persistent);
            for (int i = 0; i < n; i++)
            {
                float s = scales != null ? scales[i] : 1f;
                matrices[i] = PackedMatrix.TRS(positions[i], quaternion.identity, new float3(s));
                cull[i] = new InstanceCullData { Center = positions[i], Radius = 0.5f * s, Scale = s, Group = groups[i], Hash = Hash.Hash32((uint)i * 7919u + 1u) };
                tints[i] = new float4(1f);
            }

            int alloc = renderer.Allocate(n);
            renderer.Write(alloc, cull, matrices, tints);
            cull.Dispose();
            matrices.Dispose();
            tints.Dispose();
            return alloc;
        }

        private static int[] Local(NativeList<int> visible)
        {
            var result = new int[visible.Length];
            for (int i = 0; i < visible.Length; i++)
            {
                result[i] = visible[i] % InstanceBatchRenderer.PageSize;
            }

            return result;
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
    }
}
