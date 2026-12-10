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
    /// T-24 reference numbers: the foliage benchmark scene in Editor Play Mode (the gate itself is the player run of
    /// <c>FoliageRenderBenchmark</c>). Appends the result to <c>Docs/Benchmarks/T-24_Foliage.md</c>. Explicit: needs the
    /// benchmark scene, and the numbers depend on the editor's state.
    /// </summary>
    [Explicit("Reference benchmark; run FoliageRenderBenchmark.RunFromCommandLine first.")]
    public class FoliageBenchmarkPlayModeTests
    {
        private const string ScenePath = "Assets/_WorldData/LPW Foliage Benchmark/FoliageBenchWorld.unity";
        private const string Heading = "## Editor Play Mode (reference)";

        [UnityTest]
        public IEnumerator EditorPlayModeReference()
        {
            string docs = Path.Combine(Application.dataPath, "LowPolyWorldbuilder", "Docs", "Benchmarks", "T-24_Foliage.md");
            if (!File.Exists(ScenePath) || !File.Exists(docs))
            {
                Assert.Ignore("Run FoliageRenderBenchmark.RunFromCommandLine first.");
            }

#if UNITY_EDITOR
            AsyncOperation load = UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            while (!load.isDone)
            {
                yield return null;
            }

#endif
            var authoring = Object.FindAnyObjectByType<WorldAuthoring>();
            Assert.That(authoring, Is.Not.Null);
            new GameObject("LPW Play Mode Streaming").AddComponent<WorldBootstrap>().World = authoring.Asset;
            var recorder = Object.FindAnyObjectByType<FoliageBenchmarkRecorder>();
            Assert.That(recorder, Is.Not.Null);
            recorder.QuitWhenDone = false;
            recorder.OutputPath = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", "LPW", "FoliageBenchmark", "editor_report.txt");
            float start = Time.realtimeSinceStartup;
            while (!recorder.Done)
            {
                Assert.That(Time.realtimeSinceStartup - start, Is.LessThan(300f), "the editor run timed out");
                yield return null;
            }

            Assert.That(recorder.Report, Does.Not.Contain("ERROR"));
            string text = File.ReadAllText(docs);
            int at = text.IndexOf(Heading, System.StringComparison.Ordinal);
            if (at >= 0)
            {
                text = text.Substring(0, at);
            }

            text = text.TrimEnd() + "\n\n" + Heading + "\n\nSame scene in Editor Play Mode (batch-mode editor, Game view resolution; editor overhead included), " +
                   "for reference only:\n\n```\n" + recorder.Report + "```\n";
            File.WriteAllText(docs, text);
            Debug.Log("[T-24] Editor Play Mode reference:\n" + recorder.Report);
        }
    }
}
