#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// Loads every ticket demo scene, runs it for a few frames (any error log fails the test) and saves a camera
    /// capture to <c>Logs/LPW/Screens/</c> for review.
    /// </summary>
    public class DemoSceneSmokeTests
    {
        /// <summary>Where the Package Manager imports the samples (T-45).</summary>
        private const string ImportedSamples = "Assets/Samples/Geoshift";

        private static IEnumerable<string> DemoScenes()
        {
            foreach (string folder in new[] { PackagePaths.ToolRoot + "/Samples/Tickets", ImportedSamples })
            {
                if (!PackagePaths.IsPackage != (folder != ImportedSamples) || !Directory.Exists(folder))
                {
                    continue;
                }

                foreach (string file in Directory.GetFiles(folder, "T-*.unity", SearchOption.AllDirectories))
                {
                    yield return file.Replace('\\', '/');
                }
            }
        }

        /// <summary>Path of a demo scene, in the tool folder or among the imported package samples; null if it is not there.</summary>
        internal static string FindScene(string name)
        {
            foreach (string path in DemoScenes())
            {
                if (Path.GetFileNameWithoutExtension(path) == name)
                {
                    return path;
                }
            }

            return null;
        }

        [UnityTest]
        public IEnumerator DemoSceneRunsWithoutErrors([ValueSource(nameof(DemoScenes))] string scenePath)
        {
            yield return UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(
                scenePath, new LoadSceneParameters(LoadSceneMode.Single));
            for (int i = 0; i < 10; i++)
            {
                yield return null;
            }

            Camera camera = Camera.main;
            Assert.That(camera, Is.Not.Null, "Demo scenes need a main camera.");
            Capture(camera, Path.GetFileNameWithoutExtension(scenePath));
        }

        private static void Capture(Camera camera, string name)
        {
            const int width = 960;
            const int height = 540;
            var rt = new RenderTexture(width, height, 24);
            RenderTexture previousTarget = camera.targetTexture;
            RenderTexture previousActive = RenderTexture.active;
            try
            {
                camera.targetTexture = rt;
                camera.Render();
                RenderTexture.active = rt;
                var texture = new Texture2D(width, height, TextureFormat.RGB24, false);
                texture.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                texture.Apply();
                string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "LPW", "Screens"));
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, name + ".png"), texture.EncodeToPNG());
                Object.Destroy(texture);
            }
            finally
            {
                camera.targetTexture = previousTarget;
                RenderTexture.active = previousActive;
                rt.Release();
                Object.Destroy(rt);
            }
        }
    }
}
#endif
