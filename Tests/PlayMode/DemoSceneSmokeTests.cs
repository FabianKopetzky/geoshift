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
        private static IEnumerable<string> DemoScenes()
        {
            string root = PackagePaths.ToolRoot;
            if (root == null)
            {
                yield break;
            }

            string folder = Path.Combine(PackagePaths.ToolRootFullPath, "Samples", "Tickets");
            if (!Directory.Exists(folder))
            {
                yield break;
            }

            foreach (string file in Directory.GetFiles(folder, "*.unity", SearchOption.AllDirectories))
            {
                yield return root + "/" + file.Replace('\\', '/').Substring(PackagePaths.ToolRootFullPath.Length + 1);
            }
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
