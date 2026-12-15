using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Dynamics;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Assets;
using LowPolyWorldbuilder.Terrain.Fields;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>Test component: counts freeze callbacks and keeps a persistent value (T-32).</summary>
    public sealed class DynamicsTestProbe : MonoBehaviour, IWorldFreezable, IWorldPersistent
    {
        /// <summary>The persistent value.</summary>
        public int Value;

        /// <summary>Freeze callbacks received.</summary>
        public int Freezes;

        /// <summary>Resume callbacks received.</summary>
        public int Resumes;

        /// <inheritdoc/>
        public bool ReplacesGenericFreeze => false;

        /// <inheritdoc/>
        public void OnWorldFreeze() => Freezes++;

        /// <inheritdoc/>
        public void OnWorldResume() => Resumes++;

        /// <inheritdoc/>
        public string CaptureState() => Value.ToString(CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        public void RestoreState(string state) => Value = int.Parse(state, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// T-32 review gate: 1,000 spawns and teleports of rigidbodies without falling through, a patrol across ten chunk
    /// borders under Keep Chunk Loaded and Freeze, a platform whose chunk stays loaded across a border, and a Spawned
    /// object that despawns and respawns with its state.
    /// </summary>
    public sealed class DynamicsPlayModeTests
    {
        private const float HalfSize = 384f;
        private const float Hills = 6f;
        private StreamingTestWorld _test;
        private SimulationMode _simulation;

        [OneTimeSetUp]
        public void CreateWorld()
        {
            _test = StreamingTestWorld.Create(new float2(HalfSize, HalfSize), 64f, Hills);
        }

        [OneTimeTearDown]
        public void DeleteWorld() => _test?.Dispose();

        [SetUp]
        public void SetUp()
        {
            _simulation = Physics.simulationMode;
            Physics.simulationMode = SimulationMode.Script;
        }

        [TearDown]
        public void TearDown()
        {
            Physics.simulationMode = _simulation;
            _test.Asset.PrefabRegistry = null;
        }

        [UnityTest]
        public IEnumerator AThousandSpawnsAndTeleportsNeverFallThrough()
        {
            WorldInstance world = null;
            yield return Load(new LayerRadii { TerrainVisual = 150f, TerrainCollision = 90f }, float3.zero, w => world = w);
            var source = (PointInterestSource)world.Interests[0];
            var rng = new Unity.Mathematics.Random(0x7E1E7u);
            GameObject ball = null;
            int teleports = 0, spawns = 0, far = 0, held = 0, worstStep = 0;
            float worstDepth = 0f;
            try
            {
                for (int i = 0; i < 1000; i++)
                {
                    float3 at = rng.NextFloat() < 0.8f
                        ? math.clamp((float3)source.Position + new float3(rng.NextFloat(-60f, 60f), 0f, rng.NextFloat(-60f, 60f)), -330f, 330f)
                        : new float3(rng.NextFloat(-330f, 330f), 0f, rng.NextFloat(-330f, 330f));
                    far += math.distance(at.xz, source.Position.xz) > 90f ? 1 : 0;
                    at.y = Surface(at.xz) + rng.NextFloat(0.5f, 6f);
                    source.Position = new float3(at.x, 0f, at.z);
                    if (ball == null || i % 4 == 0)
                    {
                        // Spawn: a new rigidbody registered at once (DY-05 after spawn).
                        if (ball != null)
                        {
                            UnityEngine.Object.Destroy(ball);
                        }

                        ball = Ball(at);
                        world.Dynamics.Register(ball, DynamicMode.Tracked, UnloadPolicy.Freeze);
                        spawns++;
                    }
                    else if (i % 2 == 0)
                    {
                        world.Dynamics.Teleport(ball.GetComponent<WorldDynamic>(), at, Quaternion.identity); // explicit teleport
                        teleports++;
                    }
                    else
                    {
                        ball.transform.position = at; // a plain move the tracker detects as a teleport
                        ball.GetComponent<Rigidbody>().position = at;
                        teleports++;
                    }

                    ball.GetComponent<Rigidbody>().linearVelocity = new Vector3(0f, -rng.NextFloat(0f, 15f), 0f);
                    int released = world.Guard().ReleasedCount;
                    bool stillHeld = Run(world, ball, 600, 40, out float depth, out int step);
                    held += stillHeld || world.Guard().ReleasedCount > released ? 1 : 0;
                    if (depth > worstDepth)
                    {
                        worstDepth = depth;
                        worstStep = i;
                    }
                }

                Assert.That(worstDepth, Is.LessThan(1.5f), "no rigidbody sank through the ground (collision follows the surface within the voxel) (worst cycle " + worstStep + ")");
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[Geoshift] T-32 guard: {0} spawns + {1} teleports ({2} into unloaded areas), {3} held until collision was ready, worst depth {4:F2} m.",
                    spawns, teleports, far, held, worstDepth));
                Assert.That(spawns + teleports, Is.EqualTo(1000));
                Assert.That(held, Is.GreaterThan(50), "teleports into unloaded areas were held");
            }
            finally
            {
                if (ball != null)
                {
                    UnityEngine.Object.Destroy(ball);
                }

                WorldManager.Unload(world);
            }

            yield return null;
        }

        [UnityTest]
        public IEnumerator PatrolAcrossTenBordersKeepsItsChunkOrFreezesAndPlatformsStayLoaded()
        {
            WorldInstance world = null;
            yield return Load(new LayerRadii { TerrainVisual = 120f, TerrainCollision = 70f }, float3.zero, w => world = w);
            GameObject keeper = Enemy("Keeper", new Vector3(-350f, 0f, 20f));
            GameObject freezer = Enemy("Freezer", new Vector3(-350f, 0f, -100f));
            GameObject platform = Enemy("Platform", new Vector3(150f, 0f, -20f));
            try
            {
                WorldDynamic keep = world.Dynamics.Register(keeper, DynamicMode.Tracked, UnloadPolicy.KeepChunkLoaded);
                WorldDynamic freeze = world.Dynamics.Register(freezer, DynamicMode.Tracked, UnloadPolicy.Freeze);
                WorldDynamic plat = world.Dynamics.Register(platform, DynamicMode.Tracked, UnloadPolicy.KeepChunkLoaded);
                plat.PinDetail = PinDetail.Full;
                freeze.NeedsTerrainCollision = false; // its rigidbody keeps a set velocity: no guard in this test
                plat.NeedsTerrainCollision = false;
                world.Guard().Forget(freezer, true);
                world.Guard().Forget(platform, true);
                var body = freezer.GetComponent<Rigidbody>();
                body.isKinematic = false;
                body.useGravity = false;
                body.linearVelocity = new Vector3(0f, 0f, 0.25f); // before the first freeze, which saves it
                Settle(world, keeper);
                var probe = freezer.GetComponent<DynamicsTestProbe>();
                int borders = 0, frozenSteps = 0, platformSteps = 0;
                ChunkCoord last = world.Grid.WorldToChunk((float3)keeper.transform.position);
                for (float x = -350f; x <= 350f; x += 1f)
                {
                    var p = new Vector3(x, Surface(new float2(x, 20f)) + 1f, 20f);
                    keeper.transform.position = p;
                    freezer.transform.position = new Vector3(x, Surface(new float2(x, -100f)) + 1f, -100f); // another chunk row: the keeper's pins do not hold it
                    if (x > 150f && x <= 330f)
                    {
                        // The platform rides from 150 m to 330 m, across borders at 192, 256 and 320 m, outside every radius.
                        platform.transform.position = new Vector3(x, Surface(new float2(x, -20f)) + 1f, -20f);
                        platformSteps++;
                    }

                    for (int k = 0; k < 4; k++)
                    {
                        world.Tick();
                        System.Threading.Thread.Sleep(1);
                    }

                    ChunkCoord now = world.Grid.WorldToChunk((float3)p);
                    if (!now.Equals(last))
                    {
                        borders++;
                        last = now;
                    }

                    // Keep Chunk Loaded: never frozen or despawned, and the ground under it has collision.
                    Assert.That(keeper.activeInHierarchy && !world.Dynamics.IsFrozen(keep) && !world.Dynamics.IsDespawned(keep), "keeper alive at x " + x);
                    Assert.That(world.Streamer.GetState(world.CollisionLayerIndex, now), Is.EqualTo(ChunkState.Active), "keeper's chunk has collision at x " + x);
                    Assert.That(world.Guard().IsHeld(keeper), Is.False, "keeper never waits for ground at x " + x);

                    // Platform: its chunk stays loaded (visual and collision) at every step.
                    ChunkCoord platformChunk = world.Grid.WorldToChunk((float3)platform.transform.position);
                    Assert.That(world.Streamer.GetState(world.CollisionLayerIndex, platformChunk), Is.EqualTo(ChunkState.Active), "platform collision at x " + x);
                    Assert.That(world.Streamer.GetState(world.TerrainLayerIndex, platformChunk), Is.EqualTo(ChunkState.Active), "platform visuals at x " + x);

                    bool beyond = world.Grid.DistanceToChunk(new float2(0f, 0f), world.Dynamics.TryGetChunk(freeze, out ChunkCoord fc) ? fc : now) >
                                  70f + StreamingSettings.Default.UnloadMargin + 4f;
                    if (beyond)
                    {
                        Assert.That(world.Dynamics.IsFrozen(freeze), "freezer frozen far from the player at x " + x);
                        Assert.That(freezer.GetComponent<Renderer>().enabled, Is.False, "renderer off while frozen");
                        Assert.That(body.isKinematic, "physics paused");
                        frozenSteps++;
                    }
                }

                Assert.That(borders, Is.GreaterThanOrEqualTo(10), "the patrol crossed ten borders");
                Assert.That(world.Dynamics.DespawnCount, Is.Zero, "nothing was despawned");
                Assert.That(frozenSteps, Is.GreaterThan(100));
                Assert.That(probe.Freezes, Is.GreaterThanOrEqualTo(2), "frozen on the way out at both ends");

                // Back home: the freezer resumes with its velocity and scripts.
                freezer.transform.position = new Vector3(10f, Surface(new float2(10f, -100f)) + 1f, -100f);
                Settle(world, freezer);
                Assert.That(world.Dynamics.IsFrozen(freeze), Is.False, "resumed near the player");
                Assert.That(probe.Resumes, Is.EqualTo(probe.Freezes), "every freeze resumed");
                Assert.That(freezer.GetComponent<Renderer>().enabled, "renderer back");
                Assert.That(body.isKinematic, Is.False, "physics back");
                Assert.That((Vector3)body.linearVelocity, Is.EqualTo(new Vector3(0f, 0f, 0.25f)), "velocity restored");
                Debug.Log($"[Geoshift] T-32 patrol: {borders} borders crossed, 0 despawns, freezer frozen on {frozenSteps} steps ({probe.Freezes} freezes, {probe.Resumes} resumes); platform loaded on all {platformSteps} steps; {world.Streamer.PinnedChunkCount} chunks pinned at the end.");
            }
            finally
            {
                UnityEngine.Object.Destroy(keeper);
                UnityEngine.Object.Destroy(freezer);
                UnityEngine.Object.Destroy(platform);
                WorldManager.Unload(world);
            }

            yield return null;
        }

        [UnityTest]
        public IEnumerator ASpawnedObjectDespawnsAndRespawnsWithItsState()
        {
            var template = new GameObject("Spawned Crate");
            template.SetActive(false);
            template.AddComponent<BoxCollider>();
            template.AddComponent<MeshRenderer>();
            var dynamic = template.AddComponent<WorldDynamic>();
            dynamic.Mode = DynamicMode.Spawned;
            dynamic.NeedsTerrainCollision = false;
            template.AddComponent<DynamicsTestProbe>();
            var registry = ScriptableObject.CreateInstance<WorldPrefabRegistry>();
            var home = new Vector3(40f, Surface(new float2(40f, 40f)) + 0.5f, 40f);
            registry.SetContent(new List<GameObject> { template }, new List<string>(), new List<GlobalPlacement>(), "t32");
            registry.SetSpawns(new List<SpawnRecord>
            {
                new SpawnRecord { Guid = "crate", Prefab = 0, LocalToWorld = Matrix4x4.TRS(home, Quaternion.identity, Vector3.one), Tag = -1, Parameters = "7" },
            });
            _test.Asset.PrefabRegistry = registry;
            WorldInstance world = null;
            yield return Load(new LayerRadii { TerrainVisual = 150f, TerrainCollision = 90f }, float3.zero, w => world = w);
            try
            {
                Assert.That(world.SpawnLayer, Is.Not.Null);
                Settle(world, null);
                GameObject crate = world.Dynamics.SpawnedInstance(0);
                Assert.That(crate, Is.Not.Null, "spawned with its home chunk");
                Assert.That(Vector3.Distance(crate.transform.position, home), Is.LessThan(0.01f), "at home");
                Assert.That(crate.GetComponent<DynamicsTestProbe>().Value, Is.EqualTo(7), "the authored parameters");
                crate.GetComponent<DynamicsTestProbe>().Value = 42;
                crate.transform.position = home + new Vector3(3f, 0f, 0f); // it moved during play

                var source = (PointInterestSource)world.Interests[0];
                source.Position = new float3(-330f, 0f, -330f);
                Settle(world, null);
                Assert.That(world.Dynamics.SpawnedInstance(0), Is.Null, "despawned when its chunk unloaded");
                Assert.That(crate.activeSelf, Is.False, "back in the pool");
                Assert.That(world.Dynamics.GetState("crate"), Is.EqualTo("42"), "state captured");

                source.Position = float3.zero;
                Settle(world, null);
                GameObject again = world.Dynamics.SpawnedInstance(0);
                Assert.That(again, Is.Not.Null, "respawned when the home chunk loaded again");
                Assert.That(again.GetComponent<DynamicsTestProbe>().Value, Is.EqualTo(42), "state restored through IWorldPersistent");
                Assert.That(Vector3.Distance(again.transform.position, home), Is.LessThan(0.01f), "at its home position");
                Assert.That(world.Dynamics.SpawnCount, Is.EqualTo(2));
                Assert.That(world.Dynamics.DespawnCount, Is.EqualTo(1));
                Debug.Log($"[Geoshift] T-32 spawned: spawned with 7, despawned holding 42, respawned with {again.GetComponent<DynamicsTestProbe>().Value} at home; pool created {world.PrefabPool.CreatedCount}.");
            }
            finally
            {
                WorldManager.Unload(world);
                UnityEngine.Object.Destroy(template);
                UnityEngine.Object.Destroy(registry);
            }

            yield return null;
        }

        private IEnumerator Load(LayerRadii radii, float3 at, Action<WorldInstance> done)
        {
            Awaitable<WorldInstance> load = WorldManager.LoadAsync(_test.Asset, new WorldLoadOptions
            {
                ArchivePath = _test.ArchivePath,
                InitialPosition = at,
                ReadyRadius = math.min(60f, radii.TerrainCollision),
                Settings = new WorldSettingsValues { Radii = radii },
            });
            int frames = 0;
            while (!load.GetAwaiter().IsCompleted)
            {
                Assert.That(++frames, Is.LessThan(3000), "load timed out");
                yield return null;
            }

            done(load.GetAwaiter().GetResult());
        }

        private static void Settle(WorldInstance world, GameObject subject)
        {
            for (int i = 0; i < 400; i++)
            {
                world.Tick();
                System.Threading.Thread.Sleep(1);
                bool busy = false;
                for (int l = 0; l < world.Streamer.LayerCount; l++)
                {
                    busy |= world.Streamer.GetQueueLength(l) > 0 || world.Streamer.CountInState(l, ChunkState.Loading) > 0 ||
                            world.Streamer.CountInState(l, ChunkState.Ready) > 0 || world.Streamer.GetPendingReleaseCount(l) > 0;
                }

                if (!busy && i > 20 && (subject == null || !world.Guard().IsHeld(subject)))
                {
                    return;
                }
            }
        }

        /// <summary>Ticks the world and the physics until the ball was released and rested; returns true if it was held.</summary>
        private static bool Run(WorldInstance world, GameObject ball, int maxSteps, int afterRelease, out float depth, out int steps)
        {
            bool wasHeld = false;
            int sinceRelease = 0;
            depth = 0f;
            steps = 0;
            var body = ball.GetComponent<Rigidbody>();
            for (; steps < maxSteps && sinceRelease < afterRelease; steps++)
            {
                world.Tick();
                bool held = world.Guard().IsHeld(ball);
                wasHeld |= held;
                if (held)
                {
                    System.Threading.Thread.Sleep(1); // let chunk loads finish
                    continue;
                }

                Physics.Simulate(0.02f);
                sinceRelease++;
                Vector3 p = body.position;
                depth = math.max(depth, Surface(new float2(p.x, p.z)) - (p.y - 0.5f));
            }

            return wasHeld;
        }

        private static GameObject Ball(float3 at)
        {
            GameObject ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            ball.name = "Guarded ball";
            ball.transform.position = at;
            var body = ball.AddComponent<Rigidbody>();
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            return ball;
        }

        private static GameObject Enemy(string name, Vector3 at)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = name;
            go.transform.position = at;
            var body = go.AddComponent<Rigidbody>();
            body.isKinematic = true;
            go.AddComponent<DynamicsTestProbe>();
            return go;
        }

        private static float Surface(float2 xz)
        {
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(17u, HalfSize, 0, Allocator.Temp);
            try
            {
                source.HillAmplitude = Hills;
                return source.Height(xz);
            }
            finally
            {
                source.Dispose();
            }
        }
    }

    internal static class DynamicsTestExtensions
    {
        public static CollisionGuard Guard(this WorldInstance world) => world.Dynamics.Guard;
    }
}
