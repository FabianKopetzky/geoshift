using System.Collections;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-21: runtime settings changes reach a loaded world without reloading.</summary>
    public class SettingsPlayModeTests
    {
        private const float ReactionSeconds = 1f;

        /// <summary>
        /// Review gate: radii, presets and the view distance scale change at runtime and the streamer reacts within a second
        /// (shrinking: every chunk beyond the new reach is released; growing: new chunks become active).
        /// </summary>
        [UnityTest]
        public IEnumerator RadiiPresetsAndViewScaleApplyLiveWithinASecond()
        {
            using (StreamingTestWorld test = StreamingTestWorld.Create(new float2(768f, 768f), lodLevels: 2, farTileChunks: 4))
            {
                WorldInstance world = null;
                Awaitable<WorldInstance> load = WorldManager.LoadAsync(test.Asset, new WorldLoadOptions
                {
                    ArchivePath = test.ArchivePath,
                    InitialPosition = float3.zero,
                    ReadyRadius = 300f,
                    Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 300f, TerrainCollision = 64f } },
                });
                for (int i = 0; !load.GetAwaiter().IsCompleted; i++)
                {
                    Assert.That(i, Is.LessThan(3000), "load timed out");
                    yield return null;
                }

                world = load.GetAwaiter().GetResult();
                try
                {
                    int changes = 0;
                    world.Settings.OnSettingsChanged += _ => changes++;
                    int layer = world.TerrainLayerIndex;
                    yield return WaitUntil(() => world.IsAreaReady(float3.zero, 300f), 10f, "initial area");
                    int atStart = world.Streamer.CountInState(layer, ChunkState.Active);

                    // Shrink the visual radius: chunks beyond 150 m + margin go within a second.
                    var radii = world.Settings.Radii;
                    radii.TerrainVisual = 150f;
                    world.Settings.Radii = radii;
                    Assert.That(changes, Is.EqualTo(1), "OnSettingsChanged");
                    float shrink = 0f;
                    yield return Measure(() => FarthestActive(world) <= 150f + world.Settings.Streaming.UnloadMargin, s => shrink = s, "shrink");
                    int afterShrink = world.Streamer.CountInState(layer, ChunkState.Active);
                    Assert.That(afterShrink, Is.LessThan(atStart));

                    // A quality preset (Low: 750 m, bias 0.6) grows it again; collision radius is untouched.
                    Assert.That(world.Settings.ApplyPreset("Low"), Is.True);
                    Assert.That(world.Settings.ActivePreset, Is.EqualTo("Low"));
                    Assert.That(world.Settings.Radii.TerrainCollision, Is.EqualTo(64f), "presets leave collision alone");
                    Assert.That(world.TerrainLayer.Policy.Bias, Is.EqualTo(0.6f).Within(1e-5f), "LOD bias reaches the layer");
                    Assert.That(world.FarLayer.FarDistance, Is.EqualTo(1500f).Within(1e-3f), "far distance reaches the proxy");
                    Assert.That(world.Streamer.Settings.MaxConcurrentLoads, Is.EqualTo(4), "streaming settings reach the streamer");
                    float grow = 0f;
                    yield return Measure(() => world.Streamer.CountInState(layer, ChunkState.Active) > afterShrink, s => grow = s, "grow");

                    yield return WaitUntil(() => world.IsAreaReady(float3.zero, 750f), 30f, "Low preset area");
                    int atLow = world.Streamer.CountInState(layer, ChunkState.Active);
                    Assert.That(FarthestActive(world), Is.GreaterThan(600f));

                    // View distance scale 0.4 on Low: 300 m.
                    world.Settings.ViewDistanceScale = 0.4f;
                    Assert.That(world.Settings.ActivePreset, Is.EqualTo("Low"), "the scale is not part of the preset");
                    Assert.That(world.FarLayer.FarDistance, Is.EqualTo(600f).Within(1e-3f));
                    Assert.That(world.TerrainLayer.Policy.Bias, Is.EqualTo(0.24f).Within(1e-5f));
                    float scale = 0f;
                    yield return Measure(() => FarthestActive(world) <= 300f + world.Settings.Streaming.UnloadMargin, s => scale = s, "scale");
                    int atScale = world.Streamer.CountInState(layer, ChunkState.Active);

                    // Editing a value away from the preset reports Custom; reset restores the load values.
                    world.Settings.FarDistance = 1234f;
                    Assert.That(world.Settings.ActivePreset, Is.EqualTo(WorldRuntimeSettings.CustomPresetName));
                    world.Settings.ResetToDefaults();
                    Assert.That(world.Settings.Radii.TerrainVisual, Is.EqualTo(300f));
                    Assert.That(world.Settings.ViewDistanceScale, Is.EqualTo(1f));
                    Debug.Log($"[T-21] settings reaction: shrink {shrink:0.000} s, grow {grow:0.000} s, view scale {scale:0.000} s " +
                              $"(active chunks {atStart} -> {afterShrink} -> {atLow} -> {atScale}); {changes} change events");
                }
                finally
                {
                    WorldManager.Unload(world);
                }

                // Let the container scene finish unloading before the next test measures anything.
                Awaitable unload = WorldManager.UnloadAsync(world);
                for (int i = 0; i < 600 && !unload.GetAwaiter().IsCompleted; i++)
                {
                    yield return null;
                }

                AsyncOperation unused = Resources.UnloadUnusedAssets();
                while (!unused.isDone)
                {
                    yield return null;
                }

                System.GC.Collect();
            }
        }

        private static float FarthestActive(WorldInstance world)
        {
            float farthest = 0f;
            ChunkGrid grid = world.Grid;
            int2 min = grid.WorldToChunk(new float3(-900f, 0f, -900f)).Value;
            int2 max = grid.WorldToChunk(new float3(900f, 0f, 900f)).Value;
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    var c = new ChunkCoord(x, z);
                    if (world.Streamer.GetState(world.TerrainLayerIndex, c) == ChunkState.Active)
                    {
                        farthest = math.max(farthest, grid.DistanceToChunk(float2.zero, c));
                    }
                }
            }

            return farthest;
        }

        private static IEnumerator Measure(System.Func<bool> done, System.Action<float> seconds, string what)
        {
            var watch = Stopwatch.StartNew();
            while (!done())
            {
                Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(ReactionSeconds), what + ": the streamer did not react within a second");
                yield return null;
            }

            seconds((float)watch.Elapsed.TotalSeconds);
        }

        private static IEnumerator WaitUntil(System.Func<bool> done, float timeout, string what)
        {
            var watch = Stopwatch.StartNew();
            while (!done())
            {
                Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(timeout), what + " timed out");
                yield return null;
            }
        }
    }
}
