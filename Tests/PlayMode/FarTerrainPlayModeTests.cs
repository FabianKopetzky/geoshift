using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-20 review gate: the distant terrain proxy shows the whole world silhouette up to 3 km with no gaps toward the
    /// loaded area, costs fewer than 30 draw calls, and never draws over loaded chunks (no z-fighting).
    /// </summary>
    /// <remarks>
    /// The world is 6.4 km across at 4 m voxels with 64 m chunks, so far tiles are 512 m as with the defaults
    /// (1 m voxels, 64 m chunks) at a size a test can bake.
    /// </remarks>
    public sealed class FarTerrainPlayModeTests
    {
        private const int W = TerrainLodPlayModeTests.Width, H = TerrainLodPlayModeTests.Height;
        private StreamingTestWorld _test;

        private bool _asyncShaders;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
#if UNITY_EDITOR
            // The editor compiles a new shader variant (the proxy's LPW_FAR_TERRAIN) in the background and skips the
            // object until it is ready; the captures need it in the first frame. Builds precompile it.
            _asyncShaders = UnityEditor.ShaderUtil.allowAsyncCompilation;
            UnityEditor.ShaderUtil.allowAsyncCompilation = false;
#endif
            _test = StreamingTestWorld.Create(new float2(3200f, 3200f), 64f, 60f, lodLevels: 2, hillWavelength: 400f, farTileChunks: 8, voxelSize: 4f,
                brickCapacity: 1 << 18);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            _test?.Dispose();
#if UNITY_EDITOR
            UnityEditor.ShaderUtil.allowAsyncCompilation = _asyncShaders;
#endif
        }

        private IEnumerator Load(WorldLoadOptions options, Action<WorldInstance> done)
        {
            options.ArchivePath = _test.ArchivePath;
            Awaitable<WorldInstance> load = WorldManager.LoadAsync(_test.Asset, options);
            int frames = 0;
            while (!load.GetAwaiter().IsCompleted)
            {
                Assert.That(++frames, Is.LessThan(6000), "load timed out");
                yield return null;
            }

            done(load.GetAwaiter().GetResult());
        }

        private static IEnumerator Settle(WorldInstance world)
        {
            int quiet = 0;
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 60f && quiet < 10)
            {
                bool busy = world.TerrainLayer.SwitchesInFlight > 0 ||
                            world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Queued) > 0 ||
                            world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Loading) > 0 ||
                            world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Ready) > 0 ||
                            (world.FarLayer != null && !world.FarLayer.IsReady);
                quiet = busy ? 0 : quiet + 1;
                yield return null;
            }

            Assert.That(quiet, Is.GreaterThanOrEqualTo(10), "streaming settles");
        }

        private static WorldLoadOptions Options(float3 viewer, float visualRadius, float farDistance) => new WorldLoadOptions
        {
            InitialPosition = viewer,
            ReadyRadius = 300f,
            Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = visualRadius, TerrainCollision = 64f }, FarDistance = farDistance },
        };

        private static Camera CreateCamera()
        {
            Camera camera = new GameObject("Far Terrain Camera", typeof(Camera)).GetComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.magenta;
            camera.fieldOfView = 60f;
            camera.nearClipPlane = 0.5f;
            camera.farClipPlane = 4000f;
            camera.aspect = (float)W / H;
            return camera;
        }

        /// <summary>
        /// Renders once so the editor requests the proxy's shader variant, then waits until no shader is compiling (a
        /// cold shader cache, e.g. after a reimport, may still compile in the background). Builds precompile it.
        /// </summary>
        private static IEnumerator WarmUpShaders(Camera camera)
        {
            TerrainLodPlayModeTests.Capture(camera, "T20_WarmUp", false);
#if UNITY_EDITOR
            for (int i = 0; i < 600 && UnityEditor.ShaderUtil.anythingCompiling; i++)
            {
                yield return null;
            }
#endif
            yield return null;
        }

        private static bool IsBackground(Color32 c) => c.r > 250 && c.g < 5 && c.b > 250;

        /// <summary>Per column, the topmost terrain row (-1 if the column is all background).</summary>
        private static int[] Silhouette(Color32[] pixels)
        {
            var top = new int[W];
            for (int x = 0; x < W; x++)
            {
                top[x] = -1;
                for (int y = H - 1; y >= 0; y--)
                {
                    if (!IsBackground(pixels[y * W + x]))
                    {
                        top[x] = y;
                        break;
                    }
                }
            }

            return top;
        }

        private static float GroundHeight(float2 xz)
        {
            Assert.That(Physics.Raycast(new Vector3(xz.x, 1000f, xz.y), Vector3.down, out RaycastHit hit, 2000f), Is.True, "terrain collision under the viewer");
            return hit.point.y;
        }

        /// <summary>Draw groups of the proxy that are enabled and inside the camera's frustum.</summary>
        private static int GroupsInView(WorldInstance world, Camera camera, out long triangles)
        {
            Plane[] planes = GeometryUtility.CalculateFrustumPlanes(camera);
            int n = 0;
            triangles = 0;
            for (int i = 0; i < world.FarLayer.GroupCount; i++)
            {
                MeshRenderer r = world.FarLayer.GetGroupRenderer(i);
                if (r != null && r.enabled && !r.forceRenderingOff && GeometryUtility.TestPlanesAABB(planes, r.bounds))
                {
                    n++;
                    triangles += r.GetComponent<MeshFilter>().sharedMesh.GetIndexCount(0) / 3;
                }
            }

            return n;
        }

        private static void ForceProxyOff(WorldInstance world, bool off)
        {
            for (int i = 0; i < world.FarLayer.GroupCount; i++)
            {
                MeshRenderer r = world.FarLayer.GetGroupRenderer(i);
                if (r != null)
                {
                    r.forceRenderingOff = off;
                }
            }
        }

        [UnityTest]
        public IEnumerator HorizonShowsTheWholeSilhouetteWithFewDrawCalls()
        {
            var yaws = new[] { 0f, 45f, 90f, 135f, 180f, 225f, 270f, 315f };
            var proxyTops = new List<int[]>();
            var noProxyTops = new List<int[]>();
            var report = new StringBuilder("[Geoshift] T-20 horizon:");
            float eye = 0f;
            WorldInstance world = null;
            yield return Load(Options(float3.zero, 600f, 3000f), w => world = w);
            Camera camera = CreateCamera();
            try
            {
                Assert.That(world.FarLayer, Is.Not.Null, "the archive has a distant terrain proxy");
                Assert.That(world.FarLayer.IsReady, Is.True, "far tiles in range load with the world");
                Assert.That(world.FarLayer.TileChunks, Is.EqualTo(8));
                int loadedAtStart = world.FarLayer.LoadedTileCount;
                Assert.That(loadedAtStart, Is.GreaterThan(80), "every tile within 3 km");
                yield return Settle(world);
                yield return WarmUpShaders(camera);
                eye = GroundHeight(float2.zero) + 40f;
                // Overviews from far above the loaded area (the camera is not the interest source).
                int overviewHoles = 0;
                foreach (float yaw in new[] { 0f, 90f, 180f, 270f })
                {
                    Quaternion rotation = Quaternion.Euler(50f, yaw, 0f);
                    camera.transform.SetPositionAndRotation(rotation * new Vector3(0f, 0f, -2900f), rotation);
                    overviewHoles += TerrainLodPlayModeTests.CountHoles(TerrainLodPlayModeTests.Capture(camera, $"T20_Overview{yaw:0}", yaw == 0f), out _);
                }

                ForceProxyOff(world, true);
                TerrainLodPlayModeTests.Capture(camera, "T20_OverviewNoProxy");
                ForceProxyOff(world, false);
                report.AppendFormat(CultureInfo.InvariantCulture, " 4 overviews from 2.9 km: {0} background pixels below terrain;", overviewHoles);
                Assert.That(overviewHoles, Is.Zero, "no gap at the border seen from far above");

                int worstGroups = 0;
                long worstTriangles = 0;
                int holes = 0;
                foreach (float yaw in yaws)
                {
                    camera.transform.SetPositionAndRotation(new Vector3(0f, eye, 0f), Quaternion.Euler(4f, yaw, 0f));
                    Color32[] with = TerrainLodPlayModeTests.Capture(camera, $"T20_Horizon{yaw:0}", yaw % 90f == 0f);
                    holes += TerrainLodPlayModeTests.CountHoles(with, out _);
                    proxyTops.Add(Silhouette(with));
                    worstGroups = math.max(worstGroups, GroupsInView(world, camera, out long triangles));
                    worstTriangles = math.max(worstTriangles, triangles);
                    ForceProxyOff(world, true);
                    noProxyTops.Add(Silhouette(TerrainLodPlayModeTests.Capture(camera, $"T20_HorizonNoProxy{yaw:0}", yaw == 0f)));
                    ForceProxyOff(world, false);
                }

                report.AppendFormat(CultureInfo.InvariantCulture,
                    " {0} far tiles loaded at start ({1} groups, {2} drawn, {3:N0} triangles loaded); per view at most {4} proxy draw groups, {5:N0} triangles;" +
                    " {6} background pixels below terrain;", loadedAtStart, world.FarLayer.GroupCount, world.FarLayer.DrawnGroupCount,
                    world.FarLayer.LoadedTriangleCount, worstGroups, worstTriangles, holes);
                Assert.That(holes, Is.Zero, "no gap between the loaded area and the proxy");
                Assert.That(worstGroups, Is.LessThan(30), "far terrain costs fewer than 30 draw calls");

                // The viewer moves 1.5 km: tiles that come within range load, and the rest stays resident.
                ((PointInterestSource)world.Interests[0]).Position = new float3(1500f, 0f, 0f);
                yield return Settle(world);
                Assert.That(world.FarLayer.LoadedTileCount, Is.GreaterThan(loadedAtStart), "new tiles in range load");
                camera.transform.SetPositionAndRotation(new Vector3(1500f, GroundHeight(new float2(1500f, 0f)) + 40f, 0f), Quaternion.Euler(4f, 270f, 0f));
                int movedHoles = TerrainLodPlayModeTests.CountHoles(TerrainLodPlayModeTests.Capture(camera, "T20_HorizonMoved"), out _);
                report.AppendFormat(CultureInfo.InvariantCulture, " after moving 1.5 km {0} tiles loaded, {1} background pixels below terrain;",
                    world.FarLayer.LoadedTileCount, movedHoles);
                Assert.That(movedHoles, Is.Zero);
            }
            finally
            {
                Object.Destroy(camera.gameObject);
                WorldManager.Unload(world);
            }

            yield return null;

            // Reference: every chunk within 3.4 km loaded (no proxy). The proxy's silhouette must match it.
            world = null;
            yield return Load(Options(float3.zero, 3400f, 0f), w => world = w);
            camera = CreateCamera();
            try
            {
                yield return Settle(world);
                Assert.That(world.FarLayer == null || (world.FarLayer.LoadedTileCount == 0 && world.FarLayer.DrawnGroupCount == 0), Is.True,
                    "far distance 0 turns the proxy off (T-21: the layer stays so the distance can be raised at runtime)");
                Quaternion overview = Quaternion.Euler(50f, 0f, 0f);
                camera.transform.SetPositionAndRotation(overview * new Vector3(0f, 0f, -2900f), overview);
                TerrainLodPlayModeTests.Capture(camera, "T20_OverviewReference");
                var differences = new List<int>();
                int missingNoProxy = 0;
                for (int v = 0; v < yaws.Length; v++)
                {
                    camera.transform.SetPositionAndRotation(new Vector3(0f, eye, 0f), Quaternion.Euler(4f, yaws[v], 0f));
                    int[] reference = Silhouette(TerrainLodPlayModeTests.Capture(camera, $"T20_HorizonReference{yaws[v]:0}", yaws[v] == 0f));
                    for (int x = 0; x < W; x++)
                    {
                        differences.Add(math.abs(proxyTops[v][x] - reference[x]));
                        missingNoProxy += math.max(0, reference[x] - noProxyTops[v][x]);
                    }
                }

                differences.Sort();
                int p99 = differences[(int)(differences.Count * 0.99f)];
                double mean = 0;
                foreach (int d in differences)
                {
                    mean += d;
                }

                mean /= differences.Count;
                report.AppendFormat(CultureInfo.InvariantCulture,
                    " silhouette against all chunks loaded to 3.4 km: mean {0:0.00} px, 99th percentile {1} px, worst {2} px (of {3}); without the proxy {4:N0} pixel rows of terrain are missing",
                    mean, p99, differences[differences.Count - 1], H, missingNoProxy);
                Debug.Log(report.ToString());
                Assert.That(mean, Is.LessThan(1.5), "the proxy shows the world's silhouette");
                Assert.That(p99, Is.LessThanOrEqualTo(6));
                Assert.That(missingNoProxy, Is.GreaterThan(W * yaws.Length * 2), "control: without the proxy the horizon is missing");
            }
            finally
            {
                Object.Destroy(camera.gameObject);
                WorldManager.Unload(world);
            }

            yield return null;
        }

        [UnityTest]
        public IEnumerator ProxyNeverDrawsOverLoadedChunks()
        {
            WorldInstance world = null;
            yield return Load(Options(float3.zero, 600f, 3000f), w => world = w);
            Camera camera = CreateCamera();
            try
            {
                yield return Settle(world);
                yield return WarmUpShaders(camera);
                Assert.That(world.FarLayer.DrawnGroupCount, Is.LessThan(world.FarLayer.GroupCount), "groups under the loaded area are not drawn");
                long over = 0;
                long filled = 0;
                int holes = 0;
                int views = 0;
                foreach (float yaw in new[] { 0f, 60f, 120f, 180f, 240f, 300f })
                {
                    foreach (float pitch in new[] { 10f, 30f, 60f })
                    {
                        // From inside the loaded area, looking out across its border (~600 m from the centre).
                        Vector3 dir = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                        Vector3 pos = dir * 420f;
                        pos.y = GroundHeight(float2.zero) + 150f;
                        camera.transform.SetPositionAndRotation(pos, Quaternion.Euler(pitch, yaw, 0f));
                        Color32[] with = TerrainLodPlayModeTests.Capture(camera, $"T20_Border{yaw:0}_{pitch:0}", pitch == 30f && yaw == 0f);
                        ForceProxyOff(world, true);
                        Color32[] without = TerrainLodPlayModeTests.Capture(camera, "T20_BorderNoProxy", false);
                        ForceProxyOff(world, false);
                        holes += TerrainLodPlayModeTests.CountHoles(with, out _);
                        for (int i = 0; i < with.Length; i++)
                        {
                            if (IsBackground(without[i]))
                            {
                                filled += IsBackground(with[i]) ? 0 : 1;
                            }
                            else if (math.abs(with[i].r - without[i].r) > 12 || math.abs(with[i].g - without[i].g) > 12 || math.abs(with[i].b - without[i].b) > 12)
                            {
                                over++;
                            }
                        }

                        views++;
                    }
                }

                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[Geoshift] T-20 border: {0} views, proxy fills {1:N0} pixels beyond the loaded area, {2} pixels of loaded terrain changed by the proxy, {3} background pixels below terrain; {4} of {5} groups drawn",
                    views, filled, over, holes, world.FarLayer.DrawnGroupCount, world.FarLayer.GroupCount));
                // Control: without the mask and the drop, the proxy shows through loaded terrain and the check sees it.
                Material material = world.FarLayer.Material;
                Texture mask = material.GetTexture("_LPW_FarMask");
                float drop = world.FarLayer.Drop;
                material.SetTexture("_LPW_FarMask", Texture2D.blackTexture);
                world.FarLayer.Drop = 0f;
                long controlOver = 0;
                foreach (float yaw in new[] { 0f, 120f, 240f })
                {
                    Vector3 pos = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * 420f;
                    pos.y = GroundHeight(float2.zero) + 150f;
                    camera.transform.SetPositionAndRotation(pos, Quaternion.Euler(30f, yaw, 0f));
                    Color32[] with = TerrainLodPlayModeTests.Capture(camera, $"T20_BorderControl{yaw:0}", yaw == 0f);
                    ForceProxyOff(world, true);
                    Color32[] without = TerrainLodPlayModeTests.Capture(camera, "T20_BorderNoProxy", false);
                    ForceProxyOff(world, false);
                    for (int i = 0; i < with.Length; i++)
                    {
                        if (!IsBackground(without[i]) && (math.abs(with[i].r - without[i].r) > 12 || math.abs(with[i].g - without[i].g) > 12 ||
                                                         math.abs(with[i].b - without[i].b) > 12))
                        {
                            controlOver++;
                        }
                    }
                }

                material.SetTexture("_LPW_FarMask", mask);
                world.FarLayer.Drop = drop;
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "[Geoshift] T-20 border control without mask and drop: {0:N0} pixels of loaded terrain changed in 3 views", controlOver));
                Assert.That(controlOver, Is.GreaterThan(3000), "control: the check sees a proxy drawn over loaded terrain");
                Assert.That(filled, Is.GreaterThan(10000), "the views see the proxy");
                Assert.That(holes, Is.Zero, "no gap at the border");
                Assert.That(over, Is.LessThan(views * 20), "the proxy never shows over loaded chunks (no z-fighting)");
            }
            finally
            {
                Object.Destroy(camera.gameObject);
                WorldManager.Unload(world);
            }

            yield return null;
        }
    }
}
