using System.Collections;
using System.IO;
using LowPolyWorldbuilder.Debugging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-22 review gate (RT-18): the check World Scene streams identically in Editor Play Mode and in a Windows player.
    /// Needs <c>PlayerStreamingCheck.RunFromCommandLine</c> first (it builds and runs the player); ignored otherwise.
    /// </summary>
    public class PlayerParityPlayModeTests
    {
        private const string ScenePath = "Assets/_WorldData/LPW Player Check/PlayerCheckWorld.unity";

        private static string OutputFolder => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", "LPW", "PlayerCheck");

        [UnityTest]
        public IEnumerator EditorPlayModeStreamsLikeThePlayer()
        {
            string playerTrace = Path.Combine(OutputFolder, "player_trace.txt");
            if (!File.Exists(ScenePath) || !File.Exists(playerTrace))
            {
                Assert.Ignore("Run PlayerStreamingCheck.RunFromCommandLine first (builds and runs the Windows player).");
            }

#if UNITY_EDITOR
            AsyncOperation load = UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            while (!load.isDone)
            {
                yield return null;
            }

#endif
            // The World Scene has no World Bootstrap. Entering Play Mode adds one (WorldPlayModeBridge), the build did the
            // same; this scene was loaded after entering, so add it the same way here.
            var authoring = Object.FindAnyObjectByType<WorldAuthoring>();
            Assert.That(authoring, Is.Not.Null);
            new GameObject("LPW Play Mode Streaming").AddComponent<WorldBootstrap>().World = authoring.Asset;
            var recorder = Object.FindAnyObjectByType<StreamingTraceRecorder>();
            Assert.That(recorder, Is.Not.Null);
            recorder.QuitWhenDone = false;
            recorder.OutputPath = Path.Combine(OutputFolder, "editor_trace.txt");
            float start = Time.realtimeSinceStartup;
            while (!recorder.IsDone)
            {
                Assert.That(Time.realtimeSinceStartup - start, Is.LessThan(600f), "the editor run timed out");
                yield return null;
            }

            string editor = recorder.Trace;
            string player = File.ReadAllText(playerTrace);
            Assert.That(editor, Does.Not.Contain("ERROR").And.Not.Contain("TIMEOUT"));
            string[] lines = editor.Split('\n');
            Debug.Log($"[T-22] Editor trace {lines.Length} lines, {editor.Length} chars; player trace {player.Length} chars; identical: {editor == player}");
            Assert.That(editor, Is.EqualTo(player), "Play Mode and the player settle on the same chunks, LODs, colliders and far tiles at every checkpoint");

            // Leave nothing behind for the next tests (their GC and timing measurements): the world, the check scene, assets.
            while (WorldManager.Instances.Count > 0)
            {
                Awaitable unload = WorldManager.UnloadAsync(WorldManager.Instances[0]);
                for (int i = 0; i < 600 && !unload.GetAwaiter().IsCompleted; i++)
                {
                    yield return null;
                }
            }

            Scene empty = SceneManager.CreateScene("LPW Parity Cleanup");
            SceneManager.SetActiveScene(empty);
            Scene check = SceneManager.GetSceneByPath(ScenePath);
            if (check.IsValid() && check.isLoaded)
            {
                AsyncOperation close = SceneManager.UnloadSceneAsync(check);
                while (close != null && !close.isDone)
                {
                    yield return null;
                }
            }

            AsyncOperation unused = Resources.UnloadUnusedAssets();
            while (!unused.isDone)
            {
                yield return null;
            }

            System.GC.Collect();
        }
    }
}
