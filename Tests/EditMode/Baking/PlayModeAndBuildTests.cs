using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Benchmarks;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Streaming;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-22: command-line bake, archive validation, bake processors, Play Mode bridge, build processing, Streaming Preview.</summary>
    public class PlayModeAndBuildTests
    {
        private const string Folder = "Assets/LPW_T22_Temp";
        private const string WorldName = "LPW_T22_World";
        private WorldAsset _world;

        [OneTimeSetUp]
        public void CreateWorld()
        {
            if (AssetDatabase.IsValidFolder(Folder))
            {
                AssetDatabase.DeleteAsset(Folder);
            }

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            _world = PlayerStreamingCheck.CreateHillyWorld(Folder, WorldName, new int2(4, 4), 25f, 7u, lodLevels: 2, farTileChunks: 2);
        }

        [OneTimeTearDown]
        public void DeleteWorld()
        {
            StreamingPreview.instance.StopPreview();
            if (_world != null)
            {
                BakeService.Clean(_world);
            }

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(Folder);
        }

        private WorldAsset World => _world != null ? _world : (_world = AssetDatabase.LoadAssetAtPath<WorldAsset>(Folder + "/" + WorldName + ".asset"));

        [Test]
        public void CommandLineBakeProducesAValidArchive()
        {
            string output = Path.Combine(Path.GetTempPath(), "LPW_T22_Out_" + System.Guid.NewGuid().ToString("N"));
            try
            {
                int code = BakeCommand.RunWithArgs(new[] { "Unity.exe", "-batchmode", "-lpwWorld", WorldName, "-lpwClean", "-lpwOut", output });
                Assert.That(code, Is.EqualTo(0));
                string archive = ArchivePaths.EditorArchive(World.Guid);
                Assert.That(BakeCommand.Validate(archive, out int entries), Is.Null);
                Assert.That(entries, Is.GreaterThan(16), "terrain LOD0, LOD1 and far tiles");
                string copy = Path.Combine(output, World.Guid + ".lpwa");
                Assert.That(File.ReadAllBytes(copy), Is.EqualTo(File.ReadAllBytes(archive)), "-lpwOut copies the archive");

                // A damaged blob is found.
                ChunkArchive opened = ChunkArchive.Open(copy);
                ChunkArchiveEntry e = opened.Entries[opened.EntryCount / 2];
                byte[] bytes = File.ReadAllBytes(copy);
                for (int i = 0; i < 16; i++)
                {
                    bytes[e.Offset + i] = 0xFF;
                }

                File.WriteAllBytes(copy, bytes);
                Assert.That(BakeCommand.Validate(copy, out _), Is.Not.Null, "corrupt blob detected");
                Assert.That(BakeCommand.Validate(copy + ".missing", out _), Does.StartWith("no archive"));
                UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("no world found for NoSuchWorld_T22"));
                Assert.That(BakeCommand.RunWithArgs(new[] { "-lpwWorld", "NoSuchWorld_T22" }), Is.EqualTo(2));
            }
            finally
            {
                if (Directory.Exists(output))
                {
                    Directory.Delete(output, true);
                }
            }
        }

        [Test]
        public void PlayModeBakeOfAnUnchangedWorldTakesUnderThreeSeconds()
        {
            Assert.That(WorldPlayModeBridge.BakeChanged(new[] { World }, false, out double first), Is.True);
            var clock = Stopwatch.StartNew();
            BakeStatistics stats = BakeService.BakeNow(World);
            double direct = clock.Elapsed.TotalSeconds;
            Assert.That(stats.DirtyChunks, Is.EqualTo(0), "nothing changed");
            Assert.That(WorldPlayModeBridge.BakeChanged(new[] { World }, false, out double second), Is.True);
            Assert.That(second, Is.LessThan(3.0), "BK-05");
            Assert.That(WorldPlayModeBridge.LastBakeSeconds, Is.EqualTo(second).Within(0.01));
            Debug.Log($"[T-22] Play Mode bake check: first {first:0.00} s, unchanged {second:0.000} s (direct {direct:0.000} s) for {stats.TotalChunks} chunks");
        }

        [Test]
        public void FingerprintSkipsUnchangedWorldsAndNoticesChanges()
        {
            Assert.That(WorldPlayModeBridge.BakeChanged(new[] { World }, false, out _), Is.True);
            string stored = SourceFingerprint.Read(World);
            Assert.That(stored, Is.Not.Null.And.EqualTo(SourceFingerprint.Compute(World)));
            Assert.That(WorldPlayModeBridge.BakeChanged(new[] { World }, false, out double skipped), Is.True);
            Assert.That(skipped, Is.LessThan(0.5), "unchanged: metadata only");

            // A changed source file, a changed setting or another bake each invalidate it.
            string tile = Directory.GetFiles(World.GetDataFolderPath(), "*.lpwt", SearchOption.AllDirectories)[0];
            File.SetLastWriteTimeUtc(tile, File.GetLastWriteTimeUtc(tile).AddSeconds(5));
            Assert.That(SourceFingerprint.Compute(World), Is.Not.EqualTo(stored));
            Assert.That(WorldPlayModeBridge.BakeChanged(new[] { World }, false, out _), Is.True);
            stored = SourceFingerprint.Read(World);
            int lod = World.LodLevels;
            World.LodLevels = lod == 1 ? 2 : 1;
            Assert.That(SourceFingerprint.Compute(World), Is.Not.EqualTo(stored), "settings");
            World.LodLevels = lod;
            Assert.That(SourceFingerprint.Compute(World), Is.EqualTo(stored));
            BakeService.Clean(World);
            Assert.That(SourceFingerprint.Compute(World), Is.Null, "no archive");
        }

        [Test]
        public void BakeProcessorsSeeEveryRebakedChunk()
        {
            var processor = new CountingProcessor();
            using (BakeSource source = BakeSource.Open(World))
            using (var baker = new WorldBaker(source.CreateContext(), Path.Combine(Path.GetTempPath(), "LPW_T22_Proc_" + System.Guid.NewGuid().ToString("N")), null,
                       new IWorldBakeProcessor[] { processor }))
            {
                BakeStatistics stats = baker.RunToCompletion();
                Assert.That(processor.Started, Is.EqualTo(1));
                Assert.That(processor.Finished, Is.EqualTo(1));
                Assert.That(processor.Chunks, Is.EqualTo(stats.DirtyChunks));
                Assert.That(processor.Triangles, Is.EqualTo(stats.Triangles));
                Assert.That(processor.Steps, Does.Contain("Terrain").And.Contain("Terrain LOD1"));
                Assert.That(processor.BlobBytes, Is.EqualTo(stats.CompressedBytes), "the blob is readable during the call");
                WorldBaker.Clean(baker.CacheFolder);
            }

            // Discovery: the sample processor runs only when switched on.
            if (!TypeCache.GetTypesDerivedFrom<IWorldBakeProcessor>().Any(t => t.Name == "ChunkStatisticsBakeProcessor"))
            {
                Assert.Ignore("The bake processor sample is not imported.");
            }

            bool before = EditorPrefs.GetBool("LowPolyWorldbuilder.Samples.ChunkStatisticsBakeProcessor", false);
            try
            {
                var context = new BakeContext { Name = "x" };
                EditorPrefs.SetBool("LowPolyWorldbuilder.Samples.ChunkStatisticsBakeProcessor", false);
                Assert.That(WorldBakeProcessors.CreateActive(context).Exists(p => p.GetType().Name == "ChunkStatisticsBakeProcessor"), Is.False);
                EditorPrefs.SetBool("LowPolyWorldbuilder.Samples.ChunkStatisticsBakeProcessor", true);
                Assert.That(WorldBakeProcessors.CreateActive(context).Exists(p => p.GetType().Name == "ChunkStatisticsBakeProcessor"), Is.True);
            }
            finally
            {
                EditorPrefs.SetBool("LowPolyWorldbuilder.Samples.ChunkStatisticsBakeProcessor", before);
            }
        }

        [Test]
        public void BuildFindsWorldsStripsAuthoringAndAddsBootstraps()
        {
            BakeService.BakeNow(World);
            Scene scene = WorldCreator.CreateScene(World, Folder + "/T22Scene.unity");
            try
            {
                List<WorldAsset> worlds = WorldBuildProcessor.WorldsUsedBy(new[] { Folder + "/T22Scene.unity" });
                Assert.That(worlds, Is.EquivalentTo(new[] { World }));
                Assert.That(WorldBuildProcessor.PlayerArchivePath(World), Is.EqualTo("LowPolyWorldbuilder/" + World.Guid + ".lpwa"));
                Assert.That(WorldBuildProcessor.PrepareArchive(World, false), Is.EqualTo(ArchivePaths.EditorArchive(World.Guid)));

                // Edit Mode: the bridge adds one bootstrap per World Scene, once; it streams only in Play Mode.
                Assert.That(WorldPlayModeBridge.WorldsInOpenScenes(), Has.Member(World));
                Assert.That(WorldPlayModeBridge.AddBootstraps(), Is.EqualTo(1));
                Assert.That(WorldPlayModeBridge.AddBootstraps(), Is.EqualTo(0), "not twice");
                Assert.That(WorldPlayModeBridge.StreamsInPlayMode(World), Is.False, "Edit Mode");
                Object.DestroyImmediate(GameObject.Find(WorldPlayModeBridge.BootstrapObjectName));

                // Build processing: authoring stripped (RT-05), a bootstrap added in its place.
                Assert.That(WorldBuildProcessor.ProcessForBuild(scene, true), Is.EqualTo(1));
                Assert.That(Object.FindAnyObjectByType<WorldAuthoring>(), Is.Null);
                var bootstrap = Object.FindAnyObjectByType<WorldBootstrap>();
                Assert.That(bootstrap, Is.Not.Null);
                Assert.That(bootstrap.World, Is.EqualTo(World));
                Assert.That(bootstrap.gameObject.name, Is.EqualTo(WorldCreator.RootName));
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(Folder + "/T22Scene.unity");
            }

            // A world that was never baked fails the build when baking on build is off.
            BakeService.Clean(World);
            Assert.Throws<BuildFailedException>(() => WorldBuildProcessor.PrepareArchive(World, false));
            Assert.That(WorldBuildProcessor.PrepareArchive(World, true), Is.EqualTo(ArchivePaths.EditorArchive(World.Guid)), "bake on build");
        }

        [Test]
        public void StreamingPreviewStreamsTheBakeInEditModeWithoutSavingAnything()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var target = new GameObject("Preview Target");
            target.transform.position = new Vector3(40f, 30f, -20f);
            EditorSceneManager.SaveScene(scene, Folder + "/T22Preview.unity");
            StreamingPreview preview = StreamingPreview.instance;
            try
            {
                Assert.That(preview.StartPreview(World, target.transform, false), Is.True);
                Assert.That(StreamingPreview.IsPreviewing(World), Is.True);
                WorldInstance world = preview.World;
                Assert.That(WorldManager.Instances, Has.Member(world));
                var clock = Stopwatch.StartNew();
                while (!world.IsAreaReady(new float3(40f, 30f, -20f), 120f, ReadyFlags.All) && clock.Elapsed.TotalSeconds < 20)
                {
                    preview.Tick();
                    System.Threading.Thread.Sleep(2);
                }

                Assert.That(world.IsAreaReady(new float3(40f, 30f, -20f), 120f, ReadyFlags.All), Is.True, "streams around the target");
                Assert.That(world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Active), Is.GreaterThan(4));
                Assert.That(world.Root.scene, Is.EqualTo(scene));
                foreach (Transform t in world.Root.GetComponentsInChildren<Transform>(true))
                {
                    Assert.That((t.gameObject.hideFlags & HideFlags.DontSave) != 0, Is.True, t.name + " is not saved");
                }

                Assert.That(scene.isDirty, Is.False, "the preview does not modify the scene");

                // Moving the target streams elsewhere.
                target.transform.position = new Vector3(-200f, 30f, 200f);
                clock.Restart();
                while (!world.IsAreaReady(new float3(-200f, 30f, 200f), 60f, ReadyFlags.Visual) && clock.Elapsed.TotalSeconds < 20)
                {
                    preview.Tick();
                    System.Threading.Thread.Sleep(2);
                }

                Assert.That(world.IsAreaReady(new float3(-200f, 30f, 200f), 60f, ReadyFlags.Visual), Is.True);
                GameObject root = world.Root;
                preview.StopPreview();
                Assert.That(preview.IsRunning, Is.False);
                Assert.That(world.IsDisposed, Is.True);
                Assert.That(root == null, Is.True, "everything removed");
                Assert.That(WorldManager.Instances, Has.No.Member(world));
            }
            finally
            {
                preview.StopPreview();
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(Folder + "/T22Preview.unity");
            }
        }

        private sealed class CountingProcessor : IWorldBakeProcessor
        {
            public int Started, Finished, Chunks;
            public long Triangles, BlobBytes;
            public readonly HashSet<string> Steps = new HashSet<string>();

            public bool IsActive(BakeContext context) => false; // only when passed explicitly

            public void OnBakeStarted(BakeContext context, BakeStatistics statistics) => Started++;

            public void OnChunkBaked(in ChunkBakeReport report)
            {
                Chunks++;
                Triangles += report.Stats.Triangles;
                BlobBytes += report.Blob.Length;
                Steps.Add(report.StepName);
            }

            public void OnBakeFinished(BakeContext context, BakeStatistics statistics) => Finished++;
        }
    }
}
