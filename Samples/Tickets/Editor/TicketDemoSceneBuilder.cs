using System;
using System.IO;
using LowPolyWorldbuilder.Core;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// Creates the per-ticket demo scenes under <c>Samples/Tickets/T-XX/</c>. Run from the menu or headless with
    /// <c>-executeMethod LowPolyWorldbuilder.Samples.Tickets.TicketDemoSceneBuilder.BuildAll</c>.
    /// Existing scenes are overwritten, so the scenes are reproducible from code.
    /// </summary>
    public static class TicketDemoSceneBuilder
    {
        /// <summary>Builds every ticket demo scene.</summary>
        [MenuItem("Window/Low Poly Worldbuilder/Development/Rebuild Ticket Demo Scenes")]
        public static void BuildAll()
        {
            Build("T-00", "Foundation", typeof(T00FoundationDemo));
            Build("T-01", "NoisePreview", typeof(T01NoisePreview));
            Build("T-02", "SparseField", typeof(T02BrickVisualizer));
            Build("T-03", "SurfaceNets", typeof(T03MesherDemo));
            Build("T-04", "IncrementalRemesh", typeof(T04RemeshDemo));
            Build("T-05", "TerrainShader", typeof(T05ShadingDemo));
            Build("T-06", "WorldDataStore", typeof(T06StorageDemo));
            Build("T-07", "WorldExtent", typeof(T07ExtentDemo));
            AssetDatabase.SaveAssets();
        }

        /// <summary>Creates a scene with a camera, a directional light and one object carrying the given components.</summary>
        /// <param name="ticket">Ticket id, for example <c>T-00</c>.</param>
        /// <param name="title">Short title used in the scene and object names.</param>
        /// <param name="components">Demo components to add.</param>
        /// <returns>The created scene's asset path.</returns>
        public static string Build(string ticket, string title, params Type[] components)
        {
            string folder = PackagePaths.GetToolPath("Samples/Tickets/" + ticket);
            Directory.CreateDirectory(folder);
            string path = folder + "/" + ticket + "_" + title + ".unity";

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var cameraGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var camera = cameraGo.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.55f, 0.7f, 0.85f);
            cameraGo.transform.SetPositionAndRotation(new Vector3(0f, 30f, -60f), Quaternion.Euler(25f, 0f, 0f));

            var lightGo = new GameObject("Directional Light");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            var demo = new GameObject(ticket + " " + title + " Demo");
            foreach (Type component in components)
            {
                demo.AddComponent(component);
            }

            EditorSceneManager.SaveScene(scene, path);
            Debug.Log("[LPW] Built demo scene " + path);
            return path;
        }
    }
}
