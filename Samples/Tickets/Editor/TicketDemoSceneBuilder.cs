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
            LowPolyWorldbuilder.Editor.Brushes.BrushLibrary.CreateDefaultAssets();
            Build("T-08", "FieldPicking", ConfigureT08, typeof(T08PickingDemo));
            Build("T-09", "ScriptedSculpt", typeof(T09SculptDemo));
            Build("T-09", "SculptSandbox", ConfigureT09Sandbox);
            Build("T-10", "CliffWall", ConfigureT10CliffWall);
            foreach (T10View view in new[] { T10View.Overview, T10View.Extrude, T10View.Undercut, T10View.Flatten, T10View.Level })
            {
                Build("T-10", "Scripted" + view, demo => demo.GetComponent<T10TerraformDemo>().View = view, typeof(T10TerraformDemo));
            }

            Build("T-11", "CaveMountain", ConfigureT11CaveMountain);
            foreach (T11View view in new[] { T11View.Outside, T11View.Tunnel, T11View.Chamber })
            {
                Build("T-11", "Scripted" + view, demo => demo.GetComponent<T11CaveDemo>().View = view, typeof(T11CaveDemo));
            }

            Build("T-12", "GentleHills", ConfigureT12GentleHills);
            foreach (T12View view in new[] { T12View.Overview, T12View.Face, T12View.Plateau })
            {
                Build("T-12", "Scripted" + view, demo => demo.GetComponent<T12CliffDemo>().View = view, typeof(T12CliffDemo));
            }

            AssetDatabase.SaveAssets();
        }

        /// <summary>Creates a scene with a camera, a directional light and one object carrying the given components.</summary>
        /// <param name="ticket">Ticket id, for example <c>T-00</c>.</param>
        /// <param name="title">Short title used in the scene and object names.</param>
        /// <param name="components">Demo components to add.</param>
        /// <returns>The created scene's asset path.</returns>
        public static string Build(string ticket, string title, params Type[] components) => Build(ticket, title, (Action<GameObject>)null, components);

        /// <summary>Like <see cref="Build(string, string, Type[])"/>, with a callback that adjusts the scene before it is saved.</summary>
        /// <param name="ticket">Ticket id, for example <c>T-00</c>.</param>
        /// <param name="title">Short title used in the scene and object names.</param>
        /// <param name="configure">Called with the demo object after the components are added; may be null.</param>
        /// <param name="components">Demo components to add.</param>
        /// <returns>The created scene's asset path.</returns>
        public static string Build(string ticket, string title, Action<GameObject> configure, params Type[] components)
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

            configure?.Invoke(demo);

            EditorSceneManager.SaveScene(scene, path);
            Debug.Log("[LPW] Built demo scene " + path);
            return path;
        }

        private static void ConfigureT09Sandbox(GameObject demo)
        {
            WorldAsset asset = T09SandboxBuilder.Build(PackagePaths.GetToolPath("Samples/Tickets/T-09"));
            var world = new GameObject("World").AddComponent<WorldAuthoring>();
            world.Asset = asset;
            world.ShowBounds = true;
            UnityEngine.Object.DestroyImmediate(demo);

            Camera camera = UnityEngine.Object.FindAnyObjectByType<Camera>();
            camera.farClipPlane = 2000f;
            camera.transform.position = new Vector3(-55f, 45f, -75f);
            camera.transform.LookAt(new Vector3(0f, 4f, 0f));
        }

        private static void ConfigureT12GentleHills(GameObject demo)
        {
            WorldAsset asset = T12GentleHillsBuilder.Build(PackagePaths.GetToolPath("Samples/Tickets/T-12"));
            var world = new GameObject("World").AddComponent<WorldAuthoring>();
            world.Asset = asset;
            world.ShowBounds = true;
            UnityEngine.Object.DestroyImmediate(demo);

            Camera camera = UnityEngine.Object.FindAnyObjectByType<Camera>();
            camera.farClipPlane = 2000f;
            camera.transform.position = new Vector3(-40f, 45f, -110f);
            camera.transform.LookAt(new Vector3(0f, 8f, 0f));
        }

        private static void ConfigureT11CaveMountain(GameObject demo)
        {
            WorldAsset asset = T11CaveMountainBuilder.Build(PackagePaths.GetToolPath("Samples/Tickets/T-11"));
            var world = new GameObject("World").AddComponent<WorldAuthoring>();
            world.Asset = asset;
            world.ShowBounds = true;
            UnityEngine.Object.DestroyImmediate(demo);

            Camera camera = UnityEngine.Object.FindAnyObjectByType<Camera>();
            camera.farClipPlane = 2000f;
            camera.transform.position = new Vector3(-70f, 40f, -80f);
            camera.transform.LookAt(new Vector3(0f, 10f, 0f));
        }

        private static void ConfigureT10CliffWall(GameObject demo)
        {
            WorldAsset asset = T10CliffWallBuilder.Build(PackagePaths.GetToolPath("Samples/Tickets/T-10"));
            var world = new GameObject("World").AddComponent<WorldAuthoring>();
            world.Asset = asset;
            world.ShowBounds = true;
            UnityEngine.Object.DestroyImmediate(demo);

            Camera camera = UnityEngine.Object.FindAnyObjectByType<Camera>();
            camera.farClipPlane = 2000f;
            camera.transform.position = new Vector3(-6f, 40f, -70f);
            camera.transform.LookAt(new Vector3(0f, 12f, 10f));
        }

        private static void ConfigureT08(GameObject demo)
        {
            WorldAsset asset = T08DemoWorldBuilder.Build(PackagePaths.GetToolPath("Samples/Tickets/T-08"));
            var world = new GameObject("World").AddComponent<WorldAuthoring>();
            world.Asset = asset;
            world.ShowBounds = true;
            demo.GetComponent<T08PickingDemo>().World = world;

            Camera camera = UnityEngine.Object.FindAnyObjectByType<Camera>();
            camera.farClipPlane = 2000f;
            camera.transform.position = new Vector3(-12f, 3f, -62f);
            camera.transform.LookAt(new Vector3(18f, 11f, -24f));
        }
    }
}
