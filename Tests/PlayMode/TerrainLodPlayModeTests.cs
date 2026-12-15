using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Layers;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-19 review gate: LOD rings at runtime, cross-fade on level changes, and no cracks in rendered images.</summary>
    public sealed class TerrainLodPlayModeTests
    {
        private const int Levels = 4;

        private static IEnumerator Load(StreamingTestWorld test, WorldLoadOptions options, Action<WorldInstance> done)
        {
            options.ArchivePath = test.ArchivePath;
            Awaitable<WorldInstance> load = WorldManager.LoadAsync(test.Asset, options);
            int frames = 0;
            while (!load.GetAwaiter().IsCompleted)
            {
                Assert.That(++frames, Is.LessThan(3000), "load timed out");
                yield return null;
            }

            done(load.GetAwaiter().GetResult());
        }

        /// <summary>Waits until no chunk is queued, loading or switching level.</summary>
        private static IEnumerator Settle(WorldInstance world)
        {
            int quiet = 0;
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 30f && quiet < 10)
            {
                bool busy = world.TerrainLayer.SwitchesInFlight > 0 ||
                            world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Queued) > 0 ||
                            world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Loading) > 0 ||
                            world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Ready) > 0;
                quiet = busy ? 0 : quiet + 1;
                yield return null;
            }

            Assert.That(quiet, Is.GreaterThanOrEqualTo(10), string.Format(CultureInfo.InvariantCulture,
                "streaming settles (switches {0}, queued {1}, loading {2}, ready {3}, active {4}) ", world.TerrainLayer.SwitchesInFlight,
                world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Queued), world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Loading),
                world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Ready), world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Active)));
        }

        /// <summary>Checks every active chunk shows the level its distance asks for; returns chunks per level.</summary>
        private static int[] CheckRings(WorldInstance world, LodPolicy policy, float2 half)
        {
            var counts = new int[Levels];
            int2 max = (int2)math.ceil(half / world.Grid.ChunkWorldSize);
            for (int z = -max.y; z < max.y; z++)
            {
                for (int x = -max.x; x < max.x; x++)
                {
                    if (!world.Streamer.TryGetEntry(world.TerrainLayerIndex, new ChunkCoord(x, z), out ChunkEntry entry) || entry.State != ChunkState.Active)
                    {
                        continue;
                    }

                    int lod = TerrainVisualLayer.GetLod(entry);
                    Assert.That(lod, Is.InRange(0, Levels - 1));
                    Assert.That(policy.Select(entry.Distance, lod, Levels), Is.EqualTo(lod),
                        $"chunk ({x}, {z}) at {entry.Distance:F0} m shows LOD{lod} and wants no other level");
                    counts[lod]++;
                }
            }

            return counts;
        }

        [UnityTest]
        public IEnumerator ChunksShowTheirRingLevelAndCrossFadeWhenTheViewerMoves()
        {
            var half = new float2(448f, 448f);
            var policy = new LodPolicy
            {
                Lod1Distance = 96f, Lod2Distance = 192f, Lod3Distance = 320f, Lod4Distance = 2000f, Lod5Distance = 3000f,
                Hysteresis = 8f, Bias = 1f, CrossFadeSeconds = 0.25f,
            };
            using (StreamingTestWorld test = StreamingTestWorld.Create(half, 64f, 30f, lodLevels: Levels))
            {
                WorldInstance world = null;
                yield return Load(test, new WorldLoadOptions
                {
                    InitialPosition = float3.zero,
                    ReadyRadius = 100f,
                    Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 440f, TerrainCollision = 64f }, Lod = policy },
                }, w => world = w);
                try
                {
                    yield return Settle(world);
                    int[] before = CheckRings(world, policy, half);
                    TerrainVisualLayer layer = world.TerrainLayer;
                    var report = new StringBuilder("[Geoshift] LOD rings at the origin:");
                    long sum = 0;
                    for (int lod = 0; lod < Levels; lod++)
                    {
                        Assert.That(before[lod], Is.GreaterThan(0), $"some chunks at LOD{lod}");
                        Assert.That(layer.GetChunkCount(lod), Is.EqualTo(before[lod]), "layer statistics match");
                        report.AppendFormat(CultureInfo.InvariantCulture, " LOD{0} {1} chunks {2:N0} triangles;", lod, before[lod], layer.GetTriangleCount(lod));
                        sum += layer.GetTriangleCount(lod);
                    }

                    Assert.That(sum, Is.EqualTo(layer.TriangleCount), "per-ring triangles add up");
                    report.AppendFormat(CultureInfo.InvariantCulture, " total {0:N0}.", layer.TriangleCount);

                    // Move 256 m east over 2 s: chunks change level; each change loads, uploads and fades.
                    var source = (PointInterestSource)world.Interests[0];
                    int maxSwitches = 0, maxLoads = 0, fadingFrames = 0;
                    float start = Time.unscaledTime;
                    while (Time.unscaledTime - start < 2f)
                    {
                        float t = math.saturate((Time.unscaledTime - start) / 2f);
                        source.Position = new float3(256f * t, 0f, 0f);
                        yield return null;
                        maxSwitches = math.max(maxSwitches, layer.SwitchesInFlight);
                        maxLoads = math.max(maxLoads, layer.SwitchLoadsInFlight);
                        fadingFrames += layer.SwitchesInFlight > 0 ? 1 : 0;
                    }

                    source.Position = new float3(256f, 0f, 0f);
                    yield return Settle(world);
                    int[] after = CheckRings(world, policy, half);
                    Assert.That(maxSwitches, Is.GreaterThan(0), "chunks switched level");
                    Assert.That(maxLoads, Is.LessThanOrEqualTo(layer.MaxConcurrentSwitches), "switch loads are bounded");
                    Assert.That(layer.Renderers.CountActive, Is.EqualTo(CountRenderers(world)), "no renderer left behind by a switch");
                    report.AppendFormat(CultureInfo.InvariantCulture, " After moving 256 m: LOD0..3 = {0}/{1}/{2}/{3} chunks, {4:N0} triangles; up to {5} switches at once, " +
                                                                      "{6} frames with switches in flight.", after[0], after[1], after[2], after[3], layer.TriangleCount, maxSwitches, fadingFrames);
                    Debug.Log(report.ToString());
                }
                finally
                {
                    WorldManager.Unload(world);
                }

                yield return null;
            }
        }

        private static int CountRenderers(WorldInstance world)
        {
            // Every active renderer belongs to a visible section: count the enabled renderers under the world root.
            int count = 0;
            foreach (MeshRenderer r in world.Container.Root.GetComponentsInChildren<MeshRenderer>(false))
            {
                count += r.enabled ? 1 : 0;
            }

            return count;
        }

        [UnityTest]
        public IEnumerator RenderedSeamsBetweenLevelsShowNoBackground()
        {
            // Steep hills (50 m wavelength) and narrow rings, so LOD0 to LOD3 seams are all in view.
            var half = new float2(320f, 320f);
            var policy = new LodPolicy
            {
                Lod1Distance = 40f, Lod2Distance = 100f, Lod3Distance = 170f, Lod4Distance = 2000f, Lod5Distance = 3000f,
                Hysteresis = 4f, Bias = 1f, CrossFadeSeconds = 0f,
            };
            using (StreamingTestWorld test = StreamingTestWorld.Create(half, 64f, 30f, lodLevels: Levels, hillWavelength: 50f))
            {
                WorldInstance world = null;
                var viewer = new float3(32f, 0f, 32f);
                yield return Load(test, new WorldLoadOptions
                {
                    InitialPosition = viewer,
                    ReadyRadius = 300f,
                    Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 600f, TerrainCollision = 32f }, Lod = policy },
                }, w => world = w);
                var cameraObject = new GameObject("LOD Seam Camera", typeof(Camera));
                try
                {
                    yield return Settle(world);
                    int[] rings = CheckRings(world, policy, half);
                    Assert.That(rings[1] > 0 && rings[2] > 0 && rings[3] > 0, Is.True, "all levels in view");


                    Camera camera = cameraObject.GetComponent<Camera>();
                    camera.clearFlags = CameraClearFlags.SolidColor;
                    camera.backgroundColor = Color.magenta;
                    camera.fieldOfView = 60f;
                    camera.farClipPlane = 3000f;
                    camera.aspect = (float)Width / Height;

                    // Four overview shots (saved to Logs/LPW/Screens), then grazing views along every border near the
                    // viewer: a slot between two levels is only seen from above or along its length.
                    var views = new System.Collections.Generic.List<(string name, Vector3 position, Vector3 euler, bool save)>
                    {
                        ("T19_SeamsEast", new Vector3(-20f, 70f, 40f), new Vector3(28f, 90f, 0f), true),
                        ("T19_SeamsAlong", new Vector3(128f, 60f, -60f), new Vector3(22f, 0f, 0f), true),
                        ("T19_SeamsDiagonal", new Vector3(-30f, 80f, -30f), new Vector3(30f, 45f, 0f), true),
                        ("T19_SeamsLow", new Vector3(32f, 45f, 32f), new Vector3(12f, 70f, 0f), true),
                    };
                    foreach (float border in new[] { -64f, 64f, 128f, 192f, 256f })
                    {
                        foreach (float offset in new[] { -2f, 2f })
                        {
                            foreach (float pitch in new[] { 20f, 45f })
                            {
                                views.Add(($"T19_AlongX{border}_{offset}_{pitch}", new Vector3(border + offset, 50f, -250f), new Vector3(pitch, 0f, 0f), false));
                                views.Add(($"T19_AlongZ{border}_{offset}_{pitch}", new Vector3(-250f, 50f, border + offset), new Vector3(pitch, 90f, 0f), false));
                            }
                        }
                    }

                    var report = new StringBuilder("[Geoshift] Seam renders:");
                    var failed = new System.Collections.Generic.List<string>();
                    long total = 0;
                    foreach (var view in views)
                    {
                        camera.transform.SetPositionAndRotation(view.position, Quaternion.Euler(view.euler));
                        Color32[] pixels = Capture(camera, view.name, view.save);
                        int holes = CountHoles(pixels, out int background);
                        total += Width * Height - background;
                        if (view.save)
                        {
                            report.AppendFormat(CultureInfo.InvariantCulture, " {0}: {1} background pixels, {2} below terrain;", view.name, background, holes);
                        }

                        if (holes > 0)
                        {
                            Capture(camera, view.name, true);
                            failed.Add($"{view.name}: {holes} pixels");
                        }
                    }

                    report.AppendFormat(CultureInfo.InvariantCulture, " {0} views, {1:N0} terrain pixels, {2} views with background below the terrain.",
                        views.Count, total, failed.Count);
                    Debug.Log(report.ToString());
                    Assert.That(failed, Is.Empty, "background shows through below the terrain (images in Logs/LPW/Screens)");
                }
                finally
                {
                    Object.Destroy(cameraObject);
                    WorldManager.Unload(world);
                }

                yield return null;
            }
        }

        internal const int Width = 640, Height = 360;

        /// <summary>
        /// Background pixels with terrain above them in the same column. The terrain is a heightfield seen from above, so
        /// in every column the background (sky or beyond the world) can only be on top; anything else is a crack.
        /// </summary>
        internal static int CountHoles(Color32[] pixels, out int background)
        {
            int holes = 0;
            background = 0;
            for (int x = 0; x < Width; x++)
            {
                bool terrainAbove = false;
                for (int y = Height - 1; y >= 0; y--)
                {
                    Color32 c = pixels[y * Width + x];
                    bool isBackground = c.r > 250 && c.g < 5 && c.b > 250;
                    if (isBackground)
                    {
                        background++;
                        holes += terrainAbove ? 1 : 0;
                    }
                    else
                    {
                        terrainAbove = true;
                    }
                }
            }

            return holes;
        }

        internal static Color32[] Capture(Camera camera, string name, bool save = true)
        {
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
                if (save)
                {
                    string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "LPW", "Screens"));
                    Directory.CreateDirectory(folder);
                    File.WriteAllBytes(Path.Combine(folder, name + ".png"), texture.EncodeToPNG());
                }
                Color32[] pixels = texture.GetPixels32();
                Object.Destroy(texture);
                return pixels;
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                rt.Release();
                Object.Destroy(rt);
            }
        }
    }
}
