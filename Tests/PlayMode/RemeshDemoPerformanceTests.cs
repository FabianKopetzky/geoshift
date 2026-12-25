#if UNITY_EDITOR
using System.Collections;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-04 gate: the remesh demo (a sphere carved from the field every frame) keeps frames under 16.7 ms on average,
    /// measured over 240 frames after the initial build.
    /// </summary>
    public class RemeshDemoPerformanceTests
    {
        [UnityTest]
        public IEnumerator CarvingDemoHolds60Fps()
        {
            string scene = DemoSceneSmokeTests.FindScene("T-04_IncrementalRemesh");
            if (scene == null)
            {
                Assert.Ignore("The demo scenes sample is not imported.");
            }

            yield return UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(
                scene, new LoadSceneParameters(LoadSceneMode.Single));

            // Initial build of all sections.
            for (int i = 0; i < 30; i++)
            {
                yield return null;
            }

            const int frames = 240;
            var stopwatch = Stopwatch.StartNew();
            double worst = 0;
            double last = 0;
            for (int i = 0; i < frames; i++)
            {
                yield return null;
                double now = stopwatch.Elapsed.TotalMilliseconds;
                worst = System.Math.Max(worst, now - last);
                last = now;
            }

            double average = stopwatch.Elapsed.TotalMilliseconds / frames;
            UnityEngine.Debug.Log($"[Geoshift] T-04 carve demo: {average:F2} ms per frame on average, worst {worst:F2} ms ({frames} frames).");
            Assert.That(average, Is.LessThan(1000.0 / 60.0), "Average frame time in milliseconds");
        }
    }
}
#endif
