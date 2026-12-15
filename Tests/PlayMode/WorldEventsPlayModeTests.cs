using System;
using System.Collections;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-33 review gate: world events fire in the documented order (RT-52), and the coarse lookup is loaded with the
    /// world (RT-50).
    /// </summary>
    /// <remarks>
    /// Expected order:
    /// <list type="number">
    /// <item><c>WorldManager.OnWorldLoading</c>: the world exists, nothing streamed yet; subscribe to <c>world.Events</c> here.</item>
    /// <item><c>Events.OnChunkLoaded</c> for each terrain chunk as it appears; <c>Events.OnAreaReady</c> after the chunks
    /// of a watched area are in.</item>
    /// <item><c>WorldManager.OnWorldLoaded</c> once the ready radius is loaded (<c>LoadAsync</c> completes).</item>
    /// <item>On <c>Dispose</c>: <c>Events.OnUnloading</c> (everything still loaded), then <c>Events.OnChunkUnloaded</c> for
    /// every loaded terrain chunk, then <c>WorldManager.OnWorldUnloaded</c> last.</item>
    /// </list>
    /// </remarks>
    public sealed class WorldEventsPlayModeTests
    {
        private const float HalfSize = 160f;

        [UnityTest]
        public IEnumerator WorldEventsFireInTheDocumentedOrder()
        {
            StreamingTestWorld test = StreamingTestWorld.Create(new float2(HalfSize, HalfSize), 64f, 6f, 0);
            var log = new List<string>();
            var live = new HashSet<ChunkCoord>();
            WorldInstance world = null;
            int unloadedChunks = 0, liveAtUnloading = -1;

            void Loading(WorldInstance w)
            {
                log.Add("loading");
                Assert.That(w.Streamer.CountInState(w.TerrainLayerIndex, Streaming.ChunkState.Active), Is.Zero, "nothing streamed before loading");
                w.Events.OnChunkLoaded += c =>
                {
                    Assert.That(live.Add(c), "loaded once: " + c);
                    log.Add("chunk");
                };
                w.Events.OnChunkUnloaded += c =>
                {
                    Assert.That(live.Remove(c), "unloaded after loading: " + c);
                    unloadedChunks++;
                    log.Add("chunk-");
                };
                w.Events.OnAreaReady += a => log.Add("area");
                w.Events.OnUnloading += x =>
                {
                    liveAtUnloading = live.Count;
                    log.Add("unloading");
                };
                w.WatchArea(float3.zero, 16f, ReadyFlags.Visual);
            }

            void Loaded(WorldInstance w) => log.Add("loaded");
            void Unloaded(WorldInstance w) => log.Add("unloaded");

            WorldManager.OnWorldLoading += Loading;
            WorldManager.OnWorldLoaded += Loaded;
            WorldManager.OnWorldUnloaded += Unloaded;
            try
            {
                var options = new WorldLoadOptions { InitialPosition = float3.zero, ArchivePath = test.ArchivePath };
                Awaitable<WorldInstance> load = WorldManager.LoadAsync(test.Asset, options);
                int frames = 0;
                while (!load.GetAwaiter().IsCompleted)
                {
                    Assert.That(++frames, Is.LessThan(2000), "load timed out");
                    yield return null;
                }

                world = load.GetAwaiter().GetResult();

                // Load: loading, chunks (and the area once its chunks are in), loaded.
                Assert.That(log[0], Is.EqualTo("loading"));
                Assert.That(log[log.Count - 1], Is.EqualTo("loaded"));
                Assert.That(log.IndexOf("chunk"), Is.EqualTo(1), "chunks follow loading");
                int area = log.IndexOf("area");
                Assert.That(area, Is.GreaterThan(1), "the watched area is ready after its first chunk");
                Assert.That(log.FindAll(e => e == "loaded").Count, Is.EqualTo(1));
                Assert.That(live.Count, Is.EqualTo(world.Streamer.CountInState(world.TerrainLayerIndex, Streaming.ChunkState.Active)),
                    "one loaded event per active terrain chunk");

                // The coarse lookup came with the world (read off the main thread).
                Assert.That(world.Terrain.HasCoarseData);
                Assert.That(float.IsNaN(world.Terrain.GetApproximateHeight(HalfSize - 20f, HalfSize - 20f)), Is.False, "a height beyond the loaded area");

                // Unload: unloading, every loaded chunk, unloaded last.
                int loadedCount = live.Count;
                int start = log.Count;
                world.Dispose();
                world = null;
                List<string> tail = log.GetRange(start, log.Count - start);
                Assert.That(tail[0], Is.EqualTo("unloading"));
                Assert.That(liveAtUnloading, Is.EqualTo(loadedCount), "everything is still loaded at OnUnloading");
                Assert.That(tail[tail.Count - 1], Is.EqualTo("unloaded"));
                Assert.That(unloadedChunks, Is.EqualTo(loadedCount), "every loaded chunk reports its unload");
                Assert.That(tail.FindAll(e => e == "chunk-").Count, Is.EqualTo(tail.Count - 2), "only chunk unloads in between");
                Debug.Log($"[Geoshift] T-33 events: loading, {loadedCount} chunk loads (area ready at #{area}), loaded; " +
                          $"unloading, {unloadedChunks} chunk unloads, unloaded.");
            }
            finally
            {
                WorldManager.OnWorldLoading -= Loading;
                WorldManager.OnWorldLoaded -= Loaded;
                WorldManager.OnWorldUnloaded -= Unloaded;
                world?.Dispose();
                test.Dispose();
            }
        }
    }
}
