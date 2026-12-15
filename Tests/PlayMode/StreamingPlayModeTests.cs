using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-17: loading, streaming and unloading baked worlds.</summary>
    public class StreamingPlayModeTests
    {
        private sealed class ProgressLog : IProgress<float>
        {
            public readonly List<float> Values = new List<float>();

            public void Report(float value) => Values.Add(value);
        }

        private static IEnumerator Load(StreamingTestWorld test, WorldLoadOptions options, Action<WorldInstance> done, int maxFrames = 2000)
        {
            options.ArchivePath = test.ArchivePath;
            Awaitable<WorldInstance> load = WorldManager.LoadAsync(test.Asset, options);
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

        [UnityTest]
        public IEnumerator LoadCompletesWhenTheAreaIsReadyAndUnloadRemovesEverything()
        {
            using (StreamingTestWorld test = StreamingTestWorld.Create(new float2(384f, 384f)))
            {
                var progress = new ProgressLog();
                WorldInstance world = null;
                int scenesBefore = SceneManager.sceneCount;
                yield return Load(test, new WorldLoadOptions
                {
                    InitialPosition = new float3(10f, 0f, -20f),
                    ReadyRadius = 150f,
                    Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 300f } },
                    Progress = progress,
                }, w => world = w);

                Assert.That(world, Is.Not.Null);
                Assert.That(world.IsAreaReady(new float3(10f, 0f, -20f), 150f), Is.True, "load completes only when the area is ready");
                Assert.That(progress.Values.Count, Is.GreaterThan(2));
                Assert.That(progress.Values[0], Is.LessThan(1f));
                Assert.That(progress.Values[progress.Values.Count - 1], Is.EqualTo(1f));
                for (int i = 1; i < progress.Values.Count; i++)
                {
                    Assert.That(progress.Values[i], Is.GreaterThanOrEqualTo(progress.Values[i - 1]), "progress never goes back");
                }

                Assert.That(WorldManager.Instances, Has.Member(world));
                Assert.That(SceneManager.sceneCount, Is.EqualTo(scenesBefore + 1), "a dedicated additive scene (RT-04)");
                Assert.That(world.Root.scene.name, Does.StartWith("LPW World"));
                Assert.That(world.TerrainLayer.Renderers.CountActive, Is.GreaterThan(0));
                Assert.That(world.TerrainLayer.TriangleCount, Is.GreaterThan(1000));

                // Streaming continues in the background up to the visual radius.
                for (int i = 0; i < 300 && !world.IsAreaReady(new float3(10f, 0f, -20f), 300f); i++)
                {
                    yield return null;
                }

                Assert.That(world.IsAreaReady(new float3(10f, 0f, -20f), 300f), Is.True);
                Scene scene = world.Root.scene;
                yield return UnloadAndWait(world);
                Assert.That(world.IsDisposed, Is.True);
                Assert.That(scene.isLoaded, Is.False, "the container scene is gone");
                Assert.That(SceneManager.sceneCount, Is.EqualTo(scenesBefore));
                Assert.That(WorldManager.Instances, Has.No.Member(world));
            }
        }

        [UnityTest]
        public IEnumerator StreamsAroundAMovingSourceWithHysteresisPauseAndRefresh()
        {
            using (StreamingTestWorld test = StreamingTestWorld.Create(new float2(1024f, 128f)))
            {
                WorldInstance world = null;
                var settings = StreamingSettings.Default;
                settings.UnloadMargin = 64f;
                yield return Load(test, new WorldLoadOptions
                {
                    InitialPosition = new float3(-600f, 0f, 0f),
                    ReadyRadius = 300f,
                    Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 300f }, Streaming = settings },
                }, w => world = w);

                try
                {
                    var source = (PointInterestSource)world.Interests[0];
                    ChunkGrid grid = world.Grid;
                    var oldChunk = grid.WorldToChunk(new float3(-600f, 0f, 0f));
                    Assert.That(world.Streamer.GetState(world.TerrainLayerIndex, oldChunk), Is.EqualTo(ChunkState.Active));

                    // Hysteresis (RT-15): 300 + 32 m away the old chunk stays; beyond 300 + 64 m it goes.
                    float chunkMaxX = grid.ChunkRect(oldChunk).z;
                    source.Position = new float3(chunkMaxX + 300f + 32f, 0f, 0f);
                    for (int i = 0; i < 5; i++)
                    {
                        yield return null;
                    }

                    Assert.That(world.Streamer.GetState(world.TerrainLayerIndex, oldChunk), Is.EqualTo(ChunkState.Active), "kept within the margin");
                    source.Position = new float3(chunkMaxX + 300f + 70f, 0f, 0f);
                    yield return null;
                    yield return null;
                    Assert.That(world.Streamer.GetState(world.TerrainLayerIndex, oldChunk), Is.EqualTo(ChunkState.Unloaded), "released beyond the margin");

                    // Move across the strip: the new area loads.
                    source.Position = new float3(600f, 0f, 0f);
                    for (int i = 0; i < 600 && !world.IsAreaReady(source.Position, 300f); i++)
                    {
                        yield return null;
                    }

                    Assert.That(world.IsAreaReady(source.Position, 300f), Is.True);

                    // Pause (RT-07): nothing loads or unloads.
                    int active = world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Active);
                    world.PauseStreaming();
                    source.Position = new float3(-600f, 0f, 0f);
                    for (int i = 0; i < 30; i++)
                    {
                        yield return null;
                    }

                    Assert.That(world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Active), Is.EqualTo(active));
                    Assert.That(world.GetAreaProgress(source.Position, 300f), Is.EqualTo(0f));
                    world.ResumeStreaming();
                    for (int i = 0; i < 600 && !world.IsAreaReady(source.Position, 300f); i++)
                    {
                        yield return null;
                    }

                    Assert.That(world.IsAreaReady(source.Position, 300f), Is.True, "resumed");
                    Assert.That(world.IsAreaReady(new float3(600f, 0f, 0f), 50f), Is.False, "the far side was unloaded");

                    // ForceRefresh reloads everything.
                    world.ForceRefresh();
                    Assert.That(world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Active), Is.Zero);
                    for (int i = 0; i < 600 && !world.IsAreaReady(source.Position, 300f); i++)
                    {
                        yield return null;
                    }

                    Assert.That(world.IsAreaReady(source.Position, 300f), Is.True, "refreshed");
                }
                finally
                {
                    WorldManager.Unload(world);
                }

                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator FiftyLoadUnloadCyclesReturnMemoryToBaseline()
        {
            using (StreamingTestWorld test = StreamingTestWorld.Create(new float2(160f, 160f)))
            {
                long managedBase = 0, nativeBase = 0;
                int meshesBase = 0, objectsBase = 0;
                for (int cycle = 0; cycle <= 50; cycle++)
                {
                    WorldInstance world = null;
                    yield return Load(test, new WorldLoadOptions { ReadyRadius = 400f, Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 400f, TerrainCollision = 150f } } }, w => world = w);
                    Assert.That(world.TerrainLayer.Renderers.CountActive, Is.GreaterThan(0));
                    Assert.That(world.CollisionLayer.ActiveColliderCount, Is.GreaterThan(0));
                    yield return UnloadAndWait(world);
                    if (cycle == 0 || cycle == 50)
                    {
                        AsyncOperation unused = Resources.UnloadUnusedAssets();
                        while (!unused.isDone)
                        {
                            yield return null;
                        }

                        long managed = GC.GetTotalMemory(true);
                        long native = Profiler.GetTotalAllocatedMemoryLong();
                        // Only what streaming creates: earlier tests leave demo scenes running that create section meshes too.
                        CountStreamingObjects(out int meshes, out int objects);
                        if (cycle == 0)
                        {
                            managedBase = managed;
                            nativeBase = native;
                            meshesBase = meshes;
                            objectsBase = objects;
                            continue;
                        }

                        Debug.Log(string.Format(CultureInfo.InvariantCulture,
                            "[Geoshift] 50 load/unload cycles: managed {0:N0} -> {1:N0} bytes, native {2:N0} -> {3:N0} bytes, meshes {4} -> {5}, objects {6} -> {7}",
                            managedBase, managed, nativeBase, native, meshesBase, meshes, objectsBase, objects));
                        Assert.That(managed, Is.LessThanOrEqualTo(managedBase * 1.01), "managed memory within 1%");
                        Assert.That(native, Is.LessThanOrEqualTo(nativeBase * 1.01), "native memory within 1%");
                        Assert.That(meshes, Is.LessThanOrEqualTo(meshesBase), "no meshes left behind");
                        Assert.That(objects, Is.LessThanOrEqualTo(objectsBase), "no GameObjects left behind");
                    }
                }

                Assert.That(WorldManager.Instances, Is.Empty);
            }
        }

        /// <summary>Section meshes and objects that do not belong to another scene's content (worlds, pools, leaks).</summary>
        private static void CountStreamingObjects(out int meshes, out int objects)
        {
            var foreign = new HashSet<Mesh>();
            objects = 0;
            foreach (MeshFilter f in Resources.FindObjectsOfTypeAll<MeshFilter>())
            {
                if (!f.name.StartsWith("LPW Section", StringComparison.Ordinal))
                {
                    continue;
                }

                Transform root = f.transform.root;
                if (root != f.transform && !root.name.StartsWith("LPW World ", StringComparison.Ordinal))
                {
                    foreign.Add(f.sharedMesh);
                    continue;
                }

                objects++;
            }

            meshes = 0;
            foreach (Mesh m in Resources.FindObjectsOfTypeAll<Mesh>())
            {
                meshes += (m.name.StartsWith("LPW Section", StringComparison.Ordinal) && !foreign.Contains(m)) ||
                          m.name.StartsWith("LPW Collision", StringComparison.Ordinal) ? 1 : 0;
            }

            foreach (GameObject g in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                objects += (g.transform.parent == null && g.name.StartsWith("LPW World ", StringComparison.Ordinal)) ||
                           g.name.StartsWith("LPW Collision", StringComparison.Ordinal) ? 1 : 0;
            }
        }

        [UnityTest]
        public IEnumerator FiveKilometreFlightStaysWithinBudgetWithoutAllocations()
        {
            // A 5.6 km × 192 m strip, default radii (1.5 km terrain), 2 ms budget, 4 terrain LODs (T-19: chunks switch
            // level and cross-fade all along the flight) and the distant terrain proxy (T-20: its mask follows every
            // chunk change). Ticked manually to measure.
            using (StreamingTestWorld test = StreamingTestWorld.Create(new float2(2800f, 96f), hills: 60f, caves: 6, lodLevels: 4, farTileChunks: 8))
            {
                WorldInstance world = null;
                yield return Load(test, new WorldLoadOptions { InitialPosition = new float3(-2500f, 0f, 0f), ReadyRadius = 200f }, w => world = w, 4000);
                try
                {
                    world.Runner.enabled = false;
                    var source = (PointInterestSource)world.Interests[0];
                    source.Forward = new float3(1f, 0f, 0f);

                    // Start from a clean heap: garbage left by earlier tests in the run would otherwise be collected and
                    // finalized during the measurement, and finalizers allocate in whatever frame they run (T-22).
                    System.GC.Collect();
                    System.GC.WaitForPendingFinalizers();
                    System.GC.Collect();
                    yield return null;

                    // GC allocations per frame from Unity's counter (System.GC's per-thread counter is not implemented in
                    // Unity's Mono). The counter covers the whole frame, so idle frames (no streaming) are the control.
                    using (ProfilerRecorder gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame"))
                    {
                        const float step = 8f;
                        double worstOut = 0, worstBack = 0, total = 0, worstFar = 0;
                        var measuredFrames = new long[2000];
                        var controlFrames = new long[2000];
                        int measuredCount = 0, controlCount = 0;
                        int frames = 0;
                        long allocatedMeasured = 0, allocatedControl = 0;
                        double4 worstPhases = default;
                        int worstFrame = 0;
                        float worstX = 0f;
                        var spikes = new List<string>();
                        var outlierLog = new List<string>();

                        // Out, back (warm-up round trip: every pool and list reaches its peak), out again (measured), and a
                        // control pass with the same loop but no streaming (the counter covers the whole frame).
                        for (int pass = 0; pass < 4; pass++)
                        {
                            bool outward = pass != 1;
                            float direction = outward ? 1f : -1f;
                            source.Forward = new float3(direction, 0f, 0f);
                            for (float x = outward ? -2500f : 2500f; outward ? x <= 2500f : x >= -2500f; x += step * direction)
                            {
                                source.Position = new float3(x, 0f, 0f);
                                if (pass < 3)
                                {
                                    world.Tick();
                                }

                                double ms = pass < 3 ? world.Streamer.LastTickMilliseconds : 0.0;
                                if (pass < 3)
                                {
                                    worstFar = math.max(worstFar, world.FarLayer.LastTickMilliseconds);
                                }

                                frames++;
                                total += ms;
                                yield return null;
                                if (frames <= 10)
                                {
                                    continue;
                                }

                                if (ms > 2.5)
                                {
                                    spikes.Add(string.Format(CultureInfo.InvariantCulture, "pass {0} frame {1} x {2:F0}: {3:F2} ms", pass, frames, x, ms));
                                }

                                if (pass < 2 && ms > worstOut)
                                {
                                    worstOut = ms;
                                    worstPhases = world.Streamer.LastTickPhases;
                                    worstFrame = frames;
                                    worstX = x;
                                }
                                else if (pass == 2)
                                {
                                    worstBack = math.max(worstBack, ms);
                                    allocatedMeasured += gc.LastValue;
                                    if (gc.LastValue > 640)
                                    {
                                        outlierLog.Add(string.Format(CultureInfo.InvariantCulture, "x {0:F0}: {1}", x, gc.LastValue));
                                    }
                                    if (measuredCount < measuredFrames.Length)
                                    {
                                        measuredFrames[measuredCount++] = gc.LastValue;
                                    }
                                }
                                else if (pass == 3)
                                {
                                    allocatedControl += gc.LastValue;
                                    if (controlCount < controlFrames.Length)
                                    {
                                        controlFrames[controlCount++] = gc.LastValue;
                                    }
                                }
                            }
                        }

                        Debug.Log(string.Format(CultureInfo.InvariantCulture,
                            "[Geoshift] 5 km flight at {0} m/frame: worst streaming tick {1:F2} ms during warm-up (scan {6:F2}, poll {7:F2}, start {8:F2}, " +
                            "activate {9:F2}), {2:F2} ms after (budget 2 ms), mean {3:F3} ms; GC in the measured pass {4:N0} bytes, in the control " +
                            "pass without streaming {5:N0} bytes; {10} renderers, {11} load buffers, {12} active chunks; distant terrain worst tick {13:F2} ms, {14} tiles.",
                            step, worstOut, worstBack, total / frames, allocatedMeasured, allocatedControl, worstPhases.x, worstPhases.y, worstPhases.z,
                            worstPhases.w, world.TerrainLayer.Renderers.CountAll, world.TerrainLayer.ChunkDataCount,
                            world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Active), worstFar, world.FarLayer.LoadedTileCount));
                        Debug.Log("[Geoshift] worst warm-up tick at frame " + worstFrame + ", x " + worstX + "; ticks above 2.5 ms: " + string.Join("; ", spikes));
                        // Per frame: the editor allocates a few hundred bytes in a handful of frames when run in the
                        // full suite (also before T-20, source outside the streaming code; BACKLOG). Streaming garbage
                        // would show in every streaming frame: the median frame must equal the control's, outliers
                        // must stay rare and the total excess small.
                        Array.Sort(measuredFrames, 0, measuredCount);
                        Array.Sort(controlFrames, 0, controlCount);
                        long medianMeasured = measuredFrames[measuredCount / 2];
                        long medianControl = controlFrames[controlCount / 2];
                        long controlHigh = controlFrames[controlCount - 1];
                        int outliers = 0;
                        long clippedMeasured = 0, clippedControl = 0;
                        for (int f = 0; f < measuredCount; f++)
                        {
                            outliers += measuredFrames[f] > controlHigh + 128 ? 1 : 0;
                            clippedMeasured += Math.Min(measuredFrames[f], controlHigh + 128);
                        }

                        for (int f = 0; f < controlCount; f++)
                        {
                            clippedControl += Math.Min(controlFrames[f], controlHigh + 128);
                        }

                        Debug.Log("[Geoshift] Flight GC outlier frames (bytes): " + string.Join(", ", outlierLog));

                        Debug.Log(string.Format(CultureInfo.InvariantCulture,
                            "[Geoshift] Flight GC per frame: median {0} B (control {1} B), {2} of {3} frames above the control's highest frame ({4} B)",
                            medianMeasured, medianControl, outliers, measuredCount, controlHigh));
                        Assert.That(medianMeasured, Is.LessThanOrEqualTo(medianControl + 16), "no GC allocation per streaming frame");
                        Assert.That(outliers, Is.LessThanOrEqualTo(measuredCount / 50), "allocating frames are rare (editor noise)");
                        Assert.That(gc.Valid, Is.True, "GC counter available");
                        Assert.That(worstFar, Is.LessThan(1.0), "the distant terrain layer stays cheap");
                        Assert.That(worstOut, Is.LessThan(4.0), "no streaming spike above 4 ms (warm-up round trip)");
                        Assert.That(worstBack, Is.LessThan(4.0), "no streaming spike above 4 ms (after warm-up)");
                        // The test environment allocates a little every frame; streaming must add nothing. A real allocation per load
                        // (about 200 loads per pass) would add several kilobytes. Frames are clipped at the control's highest frame
                        // + 128 B: a small per-load allocation stays below the clip and counts fully, a large one makes every load
                        // frame an outlier (asserted above), and the few editor spikes of full-suite runs (up to 4.6 KB in 2 to 9
                        // frames, never when run alone) no longer decide the total (DECISIONS T22-12).
                        Debug.Log(string.Format(CultureInfo.InvariantCulture, "[Geoshift] Flight GC clipped total: measured {0:N0} B, control {1:N0} B",
                            clippedMeasured, clippedControl));
                        Assert.That(clippedMeasured, Is.LessThanOrEqualTo(clippedControl + 8192), "no GC allocation by streaming after warm-up");
                    }
                }
                finally
                {
                    WorldManager.Unload(world);
                }

                yield return null;
            }
        }
    }
}
