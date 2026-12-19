using System.Collections;
using System.Globalization;
using LowPolyWorldbuilder.Dynamics;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-43 review gate (WA-09): a world 20 km from Unity's origin, shifted by 20 km, has no vertex jitter (positions near
    /// the camera keep full precision) and stable physics; streaming, colliders, dynamic objects, interests and queries
    /// all follow the shift without reloading anything.
    /// </summary>
    public class FloatingOriginPlayModeTests
    {
        private const int CenterTiles = 160; // 160 × 128 m = 20,480 m
        private static readonly Vector3 Far = new Vector3(CenterTiles * 128f, 0f, 0f);

        private SimulationMode _simulation;

        [SetUp]
        public void SetUp()
        {
            _simulation = Physics.simulationMode;
            Physics.simulationMode = SimulationMode.Script;
        }

        [TearDown]
        public void TearDown() => Physics.simulationMode = _simulation;

        [UnityTest]
        public IEnumerator AWorldShiftedBy20KmHasNoVertexJitterAndStablePhysics()
        {
            using (StreamingTestWorld test = StreamingTestWorld.Create(new float2(192f, 192f), 64f, 20f, centerTiles: new int2(CenterTiles, 0)))
            {
                test.Asset.PrefabRegistry = null;
                var options = new WorldLoadOptions
                {
                    ArchivePath = test.ArchivePath, InitialPosition = (float3)Far, ReadyRadius = 100f, ReadyFlags = ReadyFlags.All, Prewarm = false,
                    Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 200f, TerrainCollision = 96f } },
                };
                Awaitable<WorldInstance> load = WorldManager.LoadAsync(test.Asset, options);
                for (int f = 0; !load.GetAwaiter().IsCompleted; f++)
                {
                    Assert.That(f, Is.LessThan(2000), "load timed out");
                    yield return null;
                }

                WorldInstance world = load.GetAwaiter().GetResult();
                GameObject ball = null, dropped = null;
                try
                {
                    // Beyond the ready radius the rest of the radius still streams: wait until nothing is left to do.
                    for (int f = 0; !world.Streamer.IsIdle; f++)
                    {
                        Assert.That(f, Is.LessThan(2000), "streaming did not settle");
                        yield return null;
                    }

                    // Unshifted: the terrain lies 20 km out in Unity space.
                    Vector3 home = new Vector3(-6.1f, 0f, 2.4f), probe = new Vector3(5.3f, 0f, 7.7f);
                    Assert.That(Physics.Raycast(Far + home + Vector3.up * 200f, Vector3.down, out RaycastHit atHome, 400f), "terrain collision at 20 km");
                    Assert.That(Physics.Raycast(Far + probe + Vector3.up * 200f, Vector3.down, out RaycastHit before, 400f));
                    float errorBefore = VertexError(world, out int samples);
                    ball = Ball(atHome.point + Vector3.up * 0.75f);
                    world.Dynamics.Register(ball, DynamicMode.Tracked, UnloadPolicy.Freeze);
                    Step(200);
                    Vector3 restBefore = ball.transform.position;
                    int activeBefore = world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Active);
                    int versionBefore = world.Streamer.StateVersion;
                    Vector3 delta = Vector3.zero;
                    world.Origin.OnShifted += d => delta = d;

                    // Shift by 20 km: the content comes to Unity's origin.
                    Vector3 applied = world.Origin.Shift(Far);
                    Assert.That(applied, Is.EqualTo(Far));
                    Assert.That(delta, Is.EqualTo(Far), "OnShifted reports the delta");
                    Assert.That(world.Origin.Offset, Is.EqualTo(Far));
                    Assert.That(world.Root.transform.position, Is.EqualTo(-Far), "the runtime root moved");
                    Assert.That(Vector3.Distance(ball.transform.position, restBefore - Far), Is.LessThan(1e-3f), "the registered rigidbody moved with the world");
                    Assert.That(((PointInterestSource)world.Interests[0]).Position, Is.EqualTo(float3.zero), "the point interest moved");

                    // Colliders: the same ground, now near the origin.
                    Assert.That(Physics.Raycast(probe + Vector3.up * 200f, Vector3.down, out RaycastHit after, 400f), "terrain collision after the shift");
                    Assert.That(math.abs(after.point.y - before.point.y), Is.LessThan(2e-3f), "the same ground height");
                    Assert.That(math.abs(after.point.x - probe.x), Is.LessThan(1e-4f));

                    // No vertex jitter: vertex positions in Unity space are exact to a few micrometres (about 2 mm at 20 km).
                    float errorAfter = VertexError(world, out _);
                    Assert.That(errorAfter, Is.LessThan(1e-4f), "vertex positions keep full precision near the origin");
                    Assert.That(errorBefore, Is.GreaterThan(errorAfter * 10f), "they did not at 20 km");

                    // Stable physics: the resting ball stays where it is; a dropped ball comes to rest on the ground.
                    Vector3 rest = ball.transform.position;
                    float drift = 0f;
                    dropped = Ball(new Vector3(1.5f, after.point.y + 10f, -6f));
                    for (int i = 0; i < 300; i++)
                    {
                        Step(1);
                        drift = math.max(drift, Vector3.Distance(ball.transform.position, rest));
                    }

                    Assert.That(drift, Is.LessThan(1e-3f), "the resting ball does not move");
                    Assert.That(dropped.transform.position.y - GroundBelow(dropped), Is.InRange(0.2f, 1f), "the dropped box rests on the ground (half size 0.5 m)");
                    Assert.That(dropped.GetComponent<Rigidbody>().linearVelocity.magnitude, Is.LessThan(0.05f), "and is still");

                    // Streaming did not notice: nothing unloaded or reloaded.
                    for (int i = 0; i < 20; i++)
                    {
                        yield return null;
                    }

                    Assert.That(world.Streamer.StateVersion, Is.EqualTo(versionBefore), "no chunk changed state");
                    Assert.That(world.Streamer.CountInState(world.TerrainLayerIndex, ChunkState.Active), Is.EqualTo(activeBefore));

                    // Unity-space queries.
                    Assert.That(world.IsAreaReady(float3.zero, 80f, ReadyFlags.All), "readiness in Unity space");
                    Assert.That(world.Terrain.GetChunkAt(Vector3.zero), Is.EqualTo(world.Grid.WorldToChunk((float3)Far)));
                    Assert.That(math.abs(world.Terrain.GetApproximateHeight(probe.x, probe.z) - after.point.y), Is.LessThan(1.5f), "coarse height in Unity space");
                    Assert.That(world.Terrain.TryGetGroundPosition(probe.x, probe.z, 300f, out Vector3 ground) && math.abs(ground.y - after.point.y) < 1e-3f);
                    Assert.That(((Vector4)Far - Origin(world)).sqrMagnitude, Is.LessThan(1e-6f), "the terrain material knows the origin");

                    // And back.
                    world.Origin.Shift(-Far);
                    Assert.That(world.Root.transform.position, Is.EqualTo(Vector3.zero));
                    Assert.That(Vector3.Distance(ball.transform.position, rest + Far), Is.LessThan(5e-3f));
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[Geoshift] T-43 floating origin: shifted by {0:F0} m; vertex error {1:E1} m at 20 km, {2:E1} m after the shift ({3} samples); " +
                        "resting ball drift {4:E1} m over 300 steps; {5} chunks stayed active, none reloaded.",
                        Far.x, errorBefore, errorAfter, samples, drift, activeBefore));
                }
                finally
                {
                    Object.Destroy(ball);
                    Object.Destroy(dropped);
                    world.Dispose();
                }
            }
        }

        private static Vector4 Origin(WorldInstance world)
        {
            var renderer = world.Root.GetComponentInChildren<MeshRenderer>();
            return renderer.sharedMaterial.GetVector("_LPW_Origin");
        }

        /// <summary>Ground height under an object (its own collider ignored).</summary>
        private static float GroundBelow(GameObject go)
        {
            var collider = go.GetComponent<Collider>();
            collider.enabled = false;
            Physics.SyncTransforms();
            bool hit = Physics.Raycast(go.transform.position + Vector3.up * 50f, Vector3.down, out RaycastHit ground, 200f);
            collider.enabled = true;
            Assert.That(hit, "ground below " + go.name);
            return ground.point.y;
        }

        private static void Step(int steps)
        {
            for (int i = 0; i < steps; i++)
            {
                Physics.Simulate(0.02f);
            }
        }

        private static GameObject Ball(Vector3 at)
        {
            // A box: it rests on the hills' slopes where a sphere would roll.
            GameObject ball = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ball.name = "T-43 box";
            ball.transform.position = at;
            ball.AddComponent<Rigidbody>().collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            return ball;
        }

        /// <summary>
        /// Largest error of single-precision Unity-space vertex positions (terrain section bounds corners through the
        /// transform chain) against the exact position computed in double precision.
        /// </summary>
        private static float VertexError(WorldInstance world, out int samples)
        {
            double3 offset = world.Origin.PreciseOffset;
            float worst = 0f;
            samples = 0;
            foreach (MeshFilter filter in world.Root.GetComponentsInChildren<MeshFilter>())
            {
                Mesh mesh = filter.sharedMesh;
                if (mesh == null || mesh.vertexCount == 0)
                {
                    continue;
                }

                Bounds b = mesh.bounds;
                Vector3 local = filter.transform.localPosition; // root-relative: absolute world coordinates
                foreach (Vector3 corner in new[] { b.min, b.max, b.center, b.min + b.size * 0.37f })
                {
                    Vector3 unity = filter.transform.localToWorldMatrix.MultiplyPoint3x4(corner);
                    double3 exact = (double3)(float3)local + (double3)(float3)corner - offset;
                    worst = math.max(worst, (float)math.cmax(math.abs((double3)(float3)unity - exact)));
                    samples++;
                }
            }

            Assert.That(samples, Is.GreaterThan(20), "terrain sections found");
            return worst;
        }
    }
}
