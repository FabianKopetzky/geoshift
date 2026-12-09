using System.Collections;
using System.Collections.Generic;
using LowPolyWorldbuilder.Debugging;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Layers;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-22 review gate (RT-53, UX-05): while flying through a world, the debug overlay's numbers match the streamer and
    /// every chunk of its state map has the colour of that chunk's state.
    /// </summary>
    public class DebugOverlayPlayModeTests
    {
        [UnityTest]
        public IEnumerator OverlayShowsCorrectChunkStatesWhileFlying()
        {
            using (StreamingTestWorld test = StreamingTestWorld.Create(new float2(1600f, 256f), hills: 40f, lodLevels: 3, farTileChunks: 4))
            {
                var options = new WorldLoadOptions
                {
                    ArchivePath = test.ArchivePath,
                    InitialPosition = new float3(-1400f, 0f, 0f),
                    ReadyRadius = 100f,
                    Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 400f, TerrainCollision = 64f } },
                };
                Awaitable<WorldInstance> load = WorldManager.LoadAsync(test.Asset, options);
                for (int f = 0; !load.GetAwaiter().IsCompleted; f++)
                {
                    Assert.That(f, Is.LessThan(4000), "load timed out");
                    yield return null;
                }

                WorldInstance world = load.GetAwaiter().GetResult();
                var stats = new WorldDebugStats();
                var map = new ChunkStateMap(33);
                var entries = new List<ChunkEntry>();
                var seen = new HashSet<string>();
                int checkedPixels = 0;
                try
                {
                    world.Runner.enabled = false;
                    var source = (PointInterestSource)world.Interests[0];
                    source.Forward = new float3(1f, 0f, 0f);
                    for (float x = -1400f; x <= 1400f; x += 24f)
                    {
                        source.Position = new float3(x, 0f, 0f);
                        world.Tick();
                        yield return null;

                        Assert.That(stats.Gather(world), Is.True);
                        ChunkStreamer s = world.Streamer;
                        int t = world.TerrainLayerIndex;
                        Assert.That(stats.Terrain.Active, Is.EqualTo(s.CountInState(t, ChunkState.Active)));
                        Assert.That(stats.Terrain.Loading, Is.EqualTo(s.CountInState(t, ChunkState.Loading)));
                        Assert.That(stats.Terrain.Ready, Is.EqualTo(s.CountInState(t, ChunkState.Ready)));
                        Assert.That(stats.Terrain.Queued, Is.EqualTo(s.GetQueueLength(t)));
                        Assert.That(stats.Collision.Active, Is.EqualTo(s.CountInState(world.CollisionLayerIndex, ChunkState.Active)));
                        Assert.That(stats.Triangles, Is.EqualTo(world.TerrainLayer.TriangleCount));
                        long lodTriangles = 0;
                        int lodChunks = 0;
                        for (int lod = 0; lod < stats.LodTriangles.Length; lod++)
                        {
                            lodTriangles += stats.LodTriangles[lod];
                            lodChunks += stats.LodChunks[lod];
                        }

                        Assert.That(lodTriangles, Is.EqualTo(stats.Triangles), "per-LOD triangles add up");
                        Assert.That(lodChunks, Is.LessThanOrEqualTo(stats.Terrain.Active), "chunks with a mesh are active");
                        Assert.That(stats.NativeBytes, Is.GreaterThan(0));
                        Assert.That(stats.MeshBytes, Is.GreaterThan(0));

                        // Every pixel of the map: the colour of the chunk there, or empty.
                        map.Update(world, source.Position);
                        Color32[] pixels = map.Texture.GetPixels32();
                        int half = map.Size / 2;
                        int2 center = world.Grid.WorldToChunk(source.Position).Value;
                        var expected = new Color32[pixels.Length];
                        for (int i = 0; i < expected.Length; i++)
                        {
                            expected[i] = ChunkStateMap.EmptyColor;
                        }

                        s.GetEntries(t, entries);
                        foreach (ChunkEntry e in entries)
                        {
                            int2 p = e.Chunk.Value - center + half;
                            if (math.all(p >= 0) && math.all(p < map.Size))
                            {
                                expected[p.y * map.Size + p.x] = ChunkStateMap.ColorOf(e);
                            }

                            seen.Add(e.State == ChunkState.Active
                                ? (e.IsPendingRelease ? "releasing" : "active LOD" + TerrainVisualLayer.GetLod(e))
                                : e.State.ToString());
                        }

                        expected[half * map.Size + half] = ChunkStateMap.CenterColor;
                        for (int i = 0; i < pixels.Length; i++)
                        {
                            Assert.That(pixels[i], Is.EqualTo(expected[i]), "map pixel " + i + " at x " + x);
                        }

                        checkedPixels += pixels.Length;
                    }

                    string text = WorldDebugOverlay.Format(world, stats, 12);
                    Debug.Log("[T-22] Overlay states seen while flying: " + string.Join(", ", seen) + "; " + checkedPixels + " pixels checked\n" + text);
                    Assert.That(seen, Does.Contain("active LOD0").And.Contain("active LOD1").And.Contain("active LOD2"));
                    Assert.That(seen, Does.Contain("Loading").Or.Contain("Ready"), "chunks seen while loading");
                    Assert.That(text, Does.Contain("Terrain: " + stats.Terrain.Active + " active"));
                    Assert.That(text, Does.Contain("Draw calls 12"));
                }
                finally
                {
                    map.Dispose();
                    WorldManager.UnloadAsync(world); // completes over the next frames (no yield inside finally)
                }

                for (int i = 0; i < 600 && !world.IsDisposed; i++)
                {
                    yield return null;
                }

                // Leave nothing behind for the timing and GC measurements of later tests.
                AsyncOperation unused = Resources.UnloadUnusedAssets();
                while (!unused.isDone)
                {
                    yield return null;
                }

                System.GC.Collect();
            }
        }
    }
}
