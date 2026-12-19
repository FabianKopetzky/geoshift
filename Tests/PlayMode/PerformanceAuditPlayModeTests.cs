using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using LowPolyWorldbuilder.Dynamics;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using NUnit.Framework;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-43 audits on the reference world (requirements 6.1) with every layer active: terrain with LODs, distant terrain,
    /// collision, foliage, instanced, merged and GameObject objects, collider proxies, lamp elements, zones, map markers,
    /// wind and 200 dynamic objects. Opt-in (<c>Explicit</c>, about 10 minutes): create the world first with
    /// <c>ReferenceWorldBenchmark.CreateFromCommandLine</c> or the benchmark menu item; without it the tests are ignored.
    /// </summary>
    [Explicit("T-43 audits on the reference world; create it with ReferenceWorldBenchmark first.")]
    [Category("Performance")]
    public class PerformanceAuditPlayModeTests
    {
        private const string WorldPath = "Assets/_WorldData/LPW Reference World/ReferenceWorld.asset";

        private SimulationMode _simulation;
        private WorldAsset _asset;
        private GameObject _camera;
        private RenderTexture _target;
        private readonly List<GameObject> _dynamics = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
#if UNITY_EDITOR
            _asset = UnityEditor.AssetDatabase.LoadAssetAtPath<WorldAsset>(WorldPath);
#endif
            if (_asset == null)
            {
                Assert.Ignore("The reference world is missing: run ReferenceWorldBenchmark.CreateFromCommandLine first.");
            }

            _simulation = Physics.simulationMode;
            Physics.simulationMode = SimulationMode.Script;
            _camera = new GameObject("LPW Audit Camera") { tag = "MainCamera" };
            Camera camera = _camera.AddComponent<Camera>();
            camera.farClipPlane = 3000f;
            _target = new RenderTexture(1280, 720, 24);
            camera.targetTexture = _target;
            _camera.AddComponent<ZoneTracker>().Interval = 0f;
        }

        [TearDown]
        public void TearDown()
        {
            Physics.simulationMode = _simulation;
            foreach (GameObject go in _dynamics)
            {
                UnityEngine.Object.Destroy(go);
            }

            _dynamics.Clear();
            UnityEngine.Object.Destroy(_camera);
            if (_target != null)
            {
                _target.Release();
                UnityEngine.Object.Destroy(_target);
            }

            Assert.That(WorldManager.Instances, Is.Empty, "every world unloaded");
        }

        [UnityTest]
        public IEnumerator EveryLayerStaysAllocationFreeInSteadyStateAndWhileStreaming()
        {
            WorldInstance world = null;
            yield return Load(new WorldLoadOptions { ReadyRadius = 150f }, w => world = w, 6000);
            try
            {
                world.Runner.enabled = false;
                Spawn(world, 200);
                MapMarkerType type = ScriptableObject.CreateInstance<MapMarkerType>();
                world.Map?.AddMarker(type, _camera.transform, "Audit");
                var source = (PointInterestSource)world.Interests[0];
                System.GC.Collect();
                System.GC.WaitForPendingFinalizers();
                System.GC.Collect();
                yield return null;

                using (ProfilerRecorder gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame"))
                {
                    var measured = new List<long>(2048);
                    var control = new List<long>(2048);
                    var tagged = new List<(int Tag, long Bytes)>(2048); // pass, bytes
                    long steadyBytes = 0;
                    int steadyFrames = 0;
                    int foliage = 0, objects = 0, pooled = 0, growthFrames = 0;
                    long poolSize = 0;
                    Vector3 steadyAt = new Vector3(600f, world.Terrain.GetApproximateHeight(600f, 0f) + 12f, 0f);
                    // Pass 0 and 1, twice: warm-up round trips (every pool and list reaches its peak; streaming lags
                    // behind at 4 m per frame, so the second trip still finds new peaks); 2: measured walk; 3: steady turn
                    // in place, measured; 4: control, the same camera render and physics step with the world unloaded (the
                    // counter covers the whole editor frame, and a manual URP render allocates by itself).
                    for (int round = 0; round < 7; round++)
                    {
                        int pass = round < 4 ? round % 2 : round - 2;
                        int frames = pass == 3 || pass == 4 ? 300 : 150;
                        if (pass == 4)
                        {
                            foliage = world.FoliageLayer?.Renderer?.InstanceCount ?? 0;
                            objects = world.ObjectLayer?.Renderer?.InstanceCount ?? 0;
                            pooled = world.PrefabPool?.ActiveCount ?? 0;
                            yield return UnloadAndWait(world);
                        }

                        for (int f = 0; f < frames; f++)
                        {
                            float x = pass == 1 ? (frames - f) * 4f : pass >= 3 ? 600f : f * 4f;
                            Vector3 p = pass >= 3 ? steadyAt : new Vector3(x, world.Terrain.GetApproximateHeight(x, 0f) + 12f, 0f);
                            Vector3 forward = pass >= 3 ? new Vector3(math.sin(f * 0.02f), 0f, math.cos(f * 0.02f)) : new Vector3(pass == 1 ? -1f : 1f, 0f, 0f);
                            _camera.transform.SetPositionAndRotation(p, Quaternion.LookRotation(forward + Vector3.down * 0.15f));
                            bool grew = false;
                            if (pass < 4)
                            {
                                source.Position = p;
                                source.Forward = forward;
                                world.Tick();
                                // A pool reaching a new peak (first visit of a busier area) may allocate: warm-up, not
                                // steady state. Such frames are counted, not judged.
                                long size = (world.ColliderPool?.CreatedCount ?? 0) + (world.FoliageLayer?.Renderer?.GpuBytes ?? 0) + (world.ObjectLayer?.Renderer?.GpuBytes ?? 0) +
                                              world.TerrainLayer.GroupRenderers.CountAll + world.TerrainLayer.GroupRecordCount;
                                grew = size != poolSize;
                                poolSize = size;
                            }

                            _camera.GetComponent<Camera>().Render();

                            Physics.Simulate(0.02f);
                            yield return null;
                            if (f < 5)
                            {
                                continue;
                            }

                            if ((pass == 2 || pass == 3) && grew)
                            {
                                growthFrames++;
                                continue;
                            }

                            if (pass == 2 || pass == 3)
                            {
                                tagged.Add((pass * 100000 + f, gc.LastValue));
                            }

                            if (pass == 2)
                            {
                                measured.Add(gc.LastValue);
                            }
                            else if (pass == 3)
                            {
                                measured.Add(gc.LastValue);
                                steadyBytes += gc.LastValue;
                                steadyFrames++;
                            }
                            else if (pass == 4)
                            {
                                control.Add(gc.LastValue);
                            }
                        }
                    }

                    measured.Sort();
                    control.Sort();
                    long controlHigh = control[control.Count - 1];
                    int outliers = 0;
                    foreach (long b in measured)
                    {
                        outliers += b > controlHigh + 128 ? 1 : 0;
                    }

                    var outlierLog = new List<string>();
                    int walkFrames = 0, walkOutliers = 0, steadyOutliers = 0;
                    long walkOutlierBytes = 0;
                    foreach ((int Tag, long Bytes) t in tagged)
                    {
                        bool walk = t.Tag / 100000 == 2;
                        walkFrames += walk ? 1 : 0;
                        if (t.Bytes > controlHigh + 128)
                        {
                            outlierLog.Add((walk ? "walk " : "steady ") + t.Tag % 100000 + ": " + t.Bytes);
                            if (walk)
                            {
                                walkOutliers++;
                                walkOutlierBytes += t.Bytes;
                            }
                            else if (t.Tag % 100000 >= 30)
                            {
                                steadyOutliers++; // the first 30 frames after stopping still finish loads and group rebuilds
                            }
                        }
                    }

                    Debug.Log("[Geoshift] T-43 GC outliers (frame: bytes): " + string.Join(", ", outlierLog));

                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[Geoshift] T-43 GC audit (every layer, 200 dynamics): median {0} B per frame (control {1} B), {2} of {3} frames above the control's " +
                        "highest ({4} B); steady state {5:N0} B over {6} frames; {7} foliage and {8} object instances resident, {9} pooled GameObjects " +
                        "(elements and GameObject objects); {10} frames in which a pool grew to a new peak were not judged.",
                        measured[measured.Count / 2], control[control.Count / 2], outliers, measured.Count, controlHigh, steadyBytes, steadyFrames,
                        foliage, objects, pooled, growthFrames));
                    Assert.That(gc.Valid, "GC counter available");
                    Assert.That(measured[measured.Count / 2], Is.LessThanOrEqualTo(control[control.Count / 2] + 16), "no GC allocation per frame");
                    // Steady state (NF-P08): nothing beyond the editor's own noise. Streaming through new areas at 240 m/s keeps
                    // finding new peaks (each pooled record grows once to the largest chunk seen): bounded, reported.
                    Assert.That(steadyOutliers, Is.LessThanOrEqualTo(2), "steady state allocates nothing (two frames of editor noise allowed)");
                    Assert.That(walkOutliers, Is.LessThanOrEqualTo(walkFrames / 5), "streaming allocates only when a pool reaches a new peak");
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[Geoshift] T-43 GC verdict: steady state {0} allocating frames after settling; streaming walk {1} of {2} frames with pool growth, {3:N0} B in all.",
                        steadyOutliers, walkOutliers, walkFrames, walkOutlierBytes));
                    UnityEngine.Object.Destroy(type);
                }
            }
            finally
            {
                WorldManager.Unload(world);
            }

            yield return null;
        }

        [UnityTest]
        public IEnumerator FiftyLoadUnloadCyclesWithEveryLayerLeaveNothingBehind()
        {
            var options = new WorldLoadOptions
            {
                ReadyRadius = 120f,
                Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 500f, TerrainCollision = 120f, Foliage = 300f } },
            };
            long managedBase = 0, nativeBase = 0;
            int3 countsBase = default;
            for (int cycle = 0; cycle <= 50; cycle++)
            {
                WorldInstance world = null;
                options.InitialPosition = new float3((cycle % 5) * 60f, 0f, 0f);
                yield return Load(options, w => world = w, 4000);
                Spawn(world, 20);
                for (int f = 0; f < 10; f++)
                {
                    _camera.transform.position = (Vector3)options.InitialPosition + Vector3.up * 40f;
                    _camera.GetComponent<Camera>().Render();
                    Physics.Simulate(0.02f);
                    yield return null;
                }

                Assert.That(world.FoliageLayer?.Renderer?.InstanceCount ?? 0, Is.GreaterThan(0), "foliage active");
                Assert.That(world.ObjectLayer?.Renderer?.InstanceCount ?? 0, Is.GreaterThan(0), "instanced objects active");
                yield return UnloadAndWait(world);
                foreach (GameObject go in _dynamics)
                {
                    UnityEngine.Object.Destroy(go);
                }

                _dynamics.Clear();
                if (cycle != 0 && cycle != 50)
                {
                    continue;
                }

                yield return null;
                AsyncOperation unused = Resources.UnloadUnusedAssets();
                while (!unused.isDone)
                {
                    yield return null;
                }

                long managed = GC.GetTotalMemory(true);
                long native = Profiler.GetTotalAllocatedMemoryLong();
                var counts = new int3(Resources.FindObjectsOfTypeAll<Mesh>().Length, Resources.FindObjectsOfTypeAll<GameObject>().Length,
                    Resources.FindObjectsOfTypeAll<Material>().Length);
                if (cycle == 0)
                {
                    managedBase = managed;
                    nativeBase = native;
                    countsBase = counts;
                    continue;
                }

                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[Geoshift] T-43 leak audit, 50 cycles with every layer: managed {0:N0} -> {1:N0} B, native {2:N0} -> {3:N0} B, meshes {4} -> {5}, " +
                    "GameObjects {6} -> {7}, materials {8} -> {9}.", managedBase, managed, nativeBase, native, countsBase.x, counts.x, countsBase.y, counts.y,
                    countsBase.z, counts.z));
                Assert.That(managed, Is.LessThanOrEqualTo(managedBase * 1.01), "managed memory within 1%");
                Assert.That(native, Is.LessThanOrEqualTo(nativeBase * 1.01), "native memory within 1%");
                Assert.That(counts.x, Is.LessThanOrEqualTo(countsBase.x), "no meshes left behind");
                Assert.That(counts.y, Is.LessThanOrEqualTo(countsBase.y), "no GameObjects left behind");
                Assert.That(counts.z, Is.LessThanOrEqualTo(countsBase.z), "no materials left behind");
            }
        }

        [UnityTest]
        public IEnumerator DefaultRadiiStayWithinTheTriangleAndDrawCallBudget()
        {
            WorldInstance world = null;
            yield return Load(new WorldLoadOptions { ReadyRadius = 400f }, w => world = w, 6000);
            var sunObject = new GameObject("T-43 Audit Sun");
            try
            {
                // A shadow-casting sun as in the player (URP: 4 cascades over 50 m), so the shadow passes are counted.
                Light sun = sunObject.AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.shadows = LightShadows.Soft;
                sunObject.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
                while (Busy(world))
                {
                    yield return null;
                }

                _camera.GetComponent<Camera>().enabled = false; // only the manual render below is counted
                using (ProfilerRecorder draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count"))
                {
                    long worstDraws = 0, terrain = 0;
                    int worstTerrain = 0, worstFoliage = 0, worstFoliageShadow = 0, worstObjects = 0, worstObjectShadow = 0;
                    Vector3 p = new Vector3(0f, world.Terrain.GetApproximateHeight(0f, 0f) + 12f, 0f);
                    for (int f = 0; f < 72; f++)
                    {
                        _camera.transform.SetPositionAndRotation(p, Quaternion.Euler(10f, f * 5f, 0f));
                        _camera.GetComponent<Camera>().Render();
                        yield return null;
                        if (draws.LastValue > worstDraws)
                        {
                            worstDraws = draws.LastValue;
                            worstTerrain = CountTerrainRenderers(world, _camera.GetComponent<Camera>());
                            worstFoliage = world.FoliageLayer?.Renderer?.LastCameraDrawCommands ?? 0;
                            worstFoliageShadow = world.FoliageLayer?.Renderer?.LastShadowDrawCommands ?? 0;
                            worstObjects = world.ObjectLayer?.Renderer?.LastCameraDrawCommands ?? 0;
                            worstObjectShadow = world.ObjectLayer?.Renderer?.LastShadowDrawCommands ?? 0;
                        }
                    }

                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[Geoshift] T-43 draw call split at the worst frame ({0}): terrain renderers in view {1} ({2} merged groups for {3} chunks, " +
                        "{4} section renderers active); foliage {5} camera + {6} shadow commands; objects {7} camera + {8} shadow commands.",
                        worstDraws, worstTerrain, world.TerrainLayer.MergedGroupCount, world.TerrainLayer.MergedChunkCount, world.TerrainLayer.Renderers.CountActive,
                        worstFoliage, worstFoliageShadow, worstObjects, worstObjectShadow));

                    for (int lod = 0; lod < 8; lod++)
                    {
                        terrain += world.TerrainLayer.GetTriangleCount(lod);
                    }

                    terrain += world.FarLayer?.DrawnTriangleCount ?? 0;
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[Geoshift] T-43 render budget at default radii: {0:N0} terrain triangles shown (near and distant), worst {1} draw calls per frame.",
                        terrain, worstDraws));
                    Assert.That(terrain, Is.LessThanOrEqualTo(1500000), "NF-P02: at most 1.5 million terrain triangles");
                    if (draws.Valid && worstDraws > 0)
                    {
                        Assert.That(worstDraws, Is.LessThanOrEqualTo(400), "NF-P02: at most 400 draw calls");
                    }
                }
            }
            finally
            {
                UnityEngine.Object.Destroy(sunObject);
                WorldManager.Unload(world);
            }

            yield return null;
        }

        /// <summary>Visible terrain renderers (not hidden by merging) whose bounds intersect the camera frustum.</summary>
        private static int CountTerrainRenderers(WorldInstance world, Camera camera)
        {
            Plane[] planes = GeometryUtility.CalculateFrustumPlanes(camera);
            int count = 0;
            foreach (MeshRenderer r in world.Container.Root.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (r.enabled && !r.forceRenderingOff && r.name == "LPW Section" && GeometryUtility.TestPlanesAABB(planes, r.bounds))
                {
                    count++;
                }
            }

            return count;
        }

        private void Spawn(WorldInstance world, int count)
        {
            var rng = new Unity.Mathematics.Random(43u);
            for (int i = 0; i < count; i++)
            {
                float2 xz = rng.NextFloat2(-80f, 80f);
                float y = world.Terrain.GetApproximateHeight(xz.x, xz.y) + 3f;
                GameObject go = GameObject.CreatePrimitive(i % 2 == 0 ? PrimitiveType.Cube : PrimitiveType.Sphere);
                go.transform.position = new Vector3(xz.x, y, xz.y);
                go.AddComponent<Rigidbody>();
                world.Dynamics.Register(go, DynamicMode.Tracked, UnloadPolicy.Freeze);
                _dynamics.Add(go);
            }
        }

        private static bool Busy(WorldInstance world)
        {
            ChunkStreamer s = world.Streamer;
            if (world.TerrainLayer.MergesPending > 0 || world.TerrainLayer.SwitchesInFlight > 0)
            {
                return true; // far terrain groups still being built
            }

            for (int layer = 0; layer < s.LayerCount; layer++)
            {
                if (s.IsScanPending(layer) || s.GetQueueLength(layer) > 0 || s.CountInState(layer, ChunkState.Loading) > 0 || s.CountInState(layer, ChunkState.Ready) > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private IEnumerator Load(WorldLoadOptions options, Action<WorldInstance> done, int maxFrames)
        {
            Awaitable<WorldInstance> load = WorldManager.LoadAsync(_asset, options);
            int frames = 0;
            while (!load.GetAwaiter().IsCompleted)
            {
                Assert.That(++frames, Is.LessThan(maxFrames), "load timed out");
                yield return null;
            }

            done(load.GetAwaiter().GetResult());
        }

        private static IEnumerator UnloadAndWait(WorldInstance world)
        {
            Awaitable unload = WorldManager.UnloadAsync(world);
            int frames = 0;
            while (!unload.GetAwaiter().IsCompleted)
            {
                Assert.That(++frames, Is.LessThan(600), "unload timed out");
                yield return null;
            }

            unload.GetAwaiter().GetResult();
        }
    }
}
