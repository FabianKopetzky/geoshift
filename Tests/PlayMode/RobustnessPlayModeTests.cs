using System.Collections;
using System.IO;
using System.Text.RegularExpressions;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-43 (NF-Q03): a damaged chunk blob logs one clear error and is skipped while the rest of the world loads; a
    /// damaged or missing archive fails the load with a clear exception instead of crashing.
    /// </summary>
    public class RobustnessPlayModeTests
    {
        private static IEnumerator Load(StreamingTestWorld test, WorldLoadOptions options, System.Action<WorldInstance> done)
        {
            options.ArchivePath = test.ArchivePath;
            Awaitable<WorldInstance> load = WorldManager.LoadAsync(test.Asset, options);
            int frames = 0;
            while (!load.GetAwaiter().IsCompleted)
            {
                Assert.That(++frames, Is.LessThan(2000), "load timed out");
                yield return null;
            }

            done(load.GetAwaiter().GetResult());
        }

        private static void Damage(string path, ChunkArchiveEntry entry)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
            {
                long at = entry.Offset + entry.Length / 2;
                stream.Position = at;
                int b = stream.ReadByte();
                stream.Position = at;
                stream.WriteByte((byte)(b ^ 0x5A));
            }
        }

        [UnityTest]
        public IEnumerator ADamagedChunkIsSkippedWithOneClearErrorAndTheWorldStillLoads()
        {
            using (StreamingTestWorld test = StreamingTestWorld.Create(new float2(256f, 256f)))
            {
                ChunkArchive archive = ChunkArchive.Open(test.ArchivePath);
                Assert.That(archive.HasBlobChecksums, "new archives carry blob checksums");
                var damaged = new ChunkCoord(0, 0);
                Assert.That(archive.TryGetEntry(damaged, BakeLayers.Terrain, out ChunkArchiveEntry entry));
                Damage(test.ArchivePath, entry);

                LogAssert.Expect(LogType.Error, new Regex(@"Chunk\(0, 0\) \(terrain\) cannot be loaded: its data is damaged \(checksum mismatch\)\. The chunk is skipped"));
                WorldInstance world = null;
                yield return Load(test, new WorldLoadOptions
                {
                    InitialPosition = new float3(10f, 0f, 10f),
                    ReadyRadius = 120f,
                    Prewarm = false,
                    Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 200f, TerrainCollision = 64f } },
                }, w => world = w);

                try
                {
                    Assert.That(world, Is.Not.Null, "the world loads although one chunk is damaged");
                    Assert.That(world.Streamer.GetState(world.TerrainLayerIndex, damaged), Is.EqualTo(ChunkState.Unloaded), "the damaged chunk is skipped");
                    Assert.That(world.Streamer.GetState(world.TerrainLayerIndex, new ChunkCoord(1, 0)), Is.EqualTo(ChunkState.Active), "its neighbour loads");
                    Assert.That(world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Active), Is.GreaterThan(10));
                    // Visual and collision both read the blob; the error is logged once per chunk and archive layer.
                    Assert.That(((BakedChunkSource)world.Source).FailureCount, Is.InRange(1, 2));

                    // Streaming on does not repeat the error for the same chunk.
                    int errors = 0;
                    Application.LogCallback count = (message, trace, type) => errors += type == LogType.Error ? 1 : 0;
                    Application.logMessageReceived += count;
                    for (int i = 0; i < 30; i++)
                    {
                        yield return null;
                    }

                    Application.logMessageReceived -= count;
                    Assert.That(errors, Is.Zero, "the error is logged once");
                    Debug.Log("[Geoshift] T-43 robustness: a damaged terrain blob was skipped with one error; " +
                              world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Active) + " chunks loaded.");
                }
                finally
                {
                    world?.Dispose();
                }
            }
        }

        [UnityTest]
        public IEnumerator ADamagedOrMissingArchiveFailsTheLoadWithAClearException()
        {
            int before = WorldManager.Instances.Count;
            using (StreamingTestWorld test = StreamingTestWorld.Create(new float2(128f, 128f)))
            {
                // Damage the index (the last bytes of the file).
                using (var stream = new FileStream(test.ArchivePath, FileMode.Open, FileAccess.ReadWrite))
                {
                    stream.Position = stream.Length - 8;
                    stream.WriteByte(0xEE);
                }

                Awaitable<WorldInstance> load = WorldManager.LoadAsync(test.Asset, new WorldLoadOptions { ArchivePath = test.ArchivePath });
                while (!load.GetAwaiter().IsCompleted)
                {
                    yield return null;
                }

                var damaged = Assert.Throws<InvalidDataException>(() => load.GetAwaiter().GetResult());
                StringAssert.Contains("bake the world again", damaged.Message);

                File.Delete(test.ArchivePath);
                var missing = Assert.Throws<FileNotFoundException>(() => WorldManager.LoadAsync(test.Asset, new WorldLoadOptions { ArchivePath = test.ArchivePath }).GetAwaiter().GetResult());
                StringAssert.Contains("Bake it first", missing.Message);
                Assert.That(WorldManager.Instances.Count, Is.EqualTo(before), "nothing stays registered");
            }
        }
    }
}
