using System;
using System.Collections;
using System.Globalization;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Materials;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-18 review gate: terrain collision streaming, readiness API and surface lookup.</summary>
    public sealed class CollisionPlayModeTests
    {
        private const float HalfSize = 192f;
        private const float Hills = 6f;
        private const float TunnelY = -30f;
        private const float TunnelZ = 10f;
        private const float TunnelRadius = 4f;
        private const byte Sand = 4;
        private static readonly float3 Patch = new float3(40f, 0f, -40f);

        private static StreamingTestWorld CreateWorld()
        {
            return StreamingTestWorld.Create(new float2(HalfSize, HalfSize), 64f, Hills, 0, (field, scope) =>
            {
                // A straight tunnel deep in the ground (implicit solid) and a sand patch on the surface.
                var shape = new CaveShapeSettings { RadiusNoise = 0f, Wobble = 0f, NoiseScale = 10f, Floor = 0.4f, Seed = 3u, Blend = 0.5f };
                float3[] nodes = { new float3(-60f, TunnelY, TunnelZ), new float3(0f, TunnelY, TunnelZ), new float3(60f, TunnelY, TunnelZ) };
                float[] radii = { TunnelRadius, TunnelRadius, TunnelRadius };
                using (var ops = new FieldOpRunner(scope))
                {
                    ops.Apply(field, CapsuleSweepOp.Create(nodes, radii, shape, CaveOpMode.Subtract, 1f));
                }

                var box = new BrushShape { Kind = BrushShapeKind.Box, Center = Patch, Rotation = quaternion.identity, Extents = new float3(8f, 20f, 8f) };
                box.SetConstantFalloff(1f);
                using (var paint = new PaintRunner(scope))
                {
                    paint.Apply(field, PaintOp.CreateSurfaceClasses(box, Sand, Sand, Sand, 40f, 40f, 0f, 1f));
                }
            });
        }

        private static IEnumerator Load(StreamingTestWorld test, WorldLoadOptions options, Action<WorldInstance> done)
        {
            options.ArchivePath = test.ArchivePath;
            Awaitable<WorldInstance> load = WorldManager.LoadAsync(test.Asset, options);
            int frames = 0;
            while (!load.GetAwaiter().IsCompleted)
            {
                Assert.That(++frames, Is.LessThan(2000), "load timed out");
                yield return null;
            }

            done(load.GetAwaiter().GetResult());
        }

        private static float SurfaceHeight(float2 xz)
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

        [UnityTest]
        public IEnumerator RaycastGridHitsTerrainEverywhereIncludingCaveFloorsAndCeilings()
        {
            using (StreamingTestWorld test = CreateWorld())
            {
                WorldInstance world = null;
                yield return Load(test, new WorldLoadOptions
                {
                    InitialPosition = float3.zero,
                    ReadyRadius = 150f,
                    Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 300f, TerrainCollision = 150f } },
                }, w => world = w);
                try
                {
                    Assert.That(world.IsAreaReady(float3.zero, 150f, ReadyFlags.Collision), Is.True, "load waits for collision");
                    Assert.That(world.CollisionLayer.ActiveColliderCount, Is.GreaterThan(0));
                    Physics.SyncTransforms();

                    // Downward rays every 3 m over the collision radius: every column has ground.
                    int rays = 0, worst = 0;
                    float worstError = 0f;
                    for (float z = -140f; z <= 140f; z += 3f)
                    {
                        for (float x = -140f; x <= 140f; x += 3f)
                        {
                            if (math.length(new float2(x, z)) > 140f)
                            {
                                continue;
                            }

                            rays++;
                            bool hit = Physics.Raycast(new Vector3(x, 100f, z), Vector3.down, out RaycastHit h, 200f);
                            Assert.That(hit, Is.True, $"hole at ({x}, {z})");
                            Assert.That(SurfaceLookup.TryGetSurface(h, out _), Is.True, "hit is terrain");
                            float error = math.abs(h.point.y - SurfaceHeight(new float2(x, z)));
                            if (error > worstError)
                            {
                                worstError = error;
                                worst = rays;
                            }
                        }
                    }

                    Assert.That(worstError, Is.LessThan(1.5f), "collision follows the surface within the voxel (ray " + worst + ")");

                    // Inside the tunnel: the floor below and the ceiling above, every 4 m.
                    int caveRays = 0;
                    for (float x = -44f; x <= 44f; x += 4f)
                    {
                        var inside = new Vector3(x, TunnelY, TunnelZ);
                        Assert.That(Physics.Raycast(inside, Vector3.down, out RaycastHit floor, 10f), Is.True, $"cave floor at x {x}");
                        Assert.That(Physics.Raycast(inside, Vector3.up, out RaycastHit ceiling, 10f), Is.True, $"cave ceiling at x {x}");
                        Assert.That(floor.normal.y, Is.GreaterThan(0.5f), "floor faces up");
                        Assert.That(ceiling.normal.y, Is.LessThan(-0.3f), "ceiling faces down");
                        Assert.That(ceiling.distance + floor.distance, Is.InRange(4f, 2f * TunnelRadius + 1f), "tunnel height");
                        caveRays += 2;
                    }

                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[Geoshift] Collision grid: {0} downward rays over 140 m all hit terrain, worst height error {1:F2} m; {2} cave rays hit floor and ceiling; " +
                        "{3} colliders active.", rays, worstError, caveRays, world.CollisionLayer.ActiveColliderCount));
                }
                finally
                {
                    WorldManager.Unload(world);
                }

                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator RigidbodyLandsOnFreshlyLoadedCollisionAndReadinessFollowsTheColliders()
        {
            using (StreamingTestWorld test = CreateWorld())
            {
                WorldInstance world = null;
                yield return Load(test, new WorldLoadOptions
                {
                    InitialPosition = new float3(-150f, 0f, 0f),
                    ReadyRadius = 50f,
                    Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 300f, TerrainCollision = 80f } },
                }, w => world = w);
                GameObject ball = null;
                try
                {
                    var target = new float3(110f, 0f, 30f);
                    for (int i = 0; i < 600 && !world.IsAreaReady(target, 10f, ReadyFlags.Visual); i++)
                    {
                        yield return null;
                    }

                    Assert.That(world.IsAreaReady(target, 10f, ReadyFlags.Visual), Is.True, "visual terrain is there");
                    Assert.That(world.IsAreaReady(target, 10f, ReadyFlags.Collision), Is.False, "no collision yet (outside the collision radius)");

                    // A ball held still until the collision beneath it is ready (the DY-05 pattern).
                    ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    ball.transform.position = new Vector3(target.x, 20f, target.z);
                    var body = ball.AddComponent<Rigidbody>();
                    body.isKinematic = true;
                    int readyEvents = 0;
                    AreaWatch watch = world.WatchArea(target, 10f, ReadyFlags.Collision);
                    watch.OnAreaReady += w => readyEvents++;

                    // Teleport the interest to the target: collision streams in.
                    var source = (Streaming.PointInterestSource)world.Interests[0];
                    source.Position = target;
                    Awaitable<bool> wait = world.WaitUntilReadyAsync(target, 10f, ReadyFlags.Collision);
                    double worstActivate = 0;
                    int frames = 0;
                    while (!wait.GetAwaiter().IsCompleted)
                    {
                        Assert.That(world.IsAreaReady(target, 10f, ReadyFlags.Collision) || readyEvents == 0, "event not before ready");
                        Assert.That(++frames, Is.LessThan(600), "collision timed out");
                        yield return null;
                        worstActivate = math.max(worstActivate, world.CollisionLayer.LastActivateMilliseconds);
                    }

                    Assert.That(wait.GetAwaiter().GetResult(), Is.True);
                    yield return null; // the watch is evaluated in the next streaming tick at the latest
                    Assert.That(world.IsAreaReady(target, 10f, ReadyFlags.Collision), Is.True, "ready once colliders exist");
                    Assert.That(readyEvents, Is.EqualTo(1), "OnAreaReady raised once");
                    Assert.That(watch.IsReady, Is.True);
                    watch.Dispose();

                    Physics.SyncTransforms();
                    Assert.That(Physics.Raycast(new Vector3(target.x, 19f, target.z), Vector3.down, out RaycastHit probe, 100f), Is.True, "collider under the ball");
                    Assert.That(SurfaceLookup.TryGetSurface(probe, out _), Is.True);
                    body.isKinematic = false;
                    for (int i = 0; i < 200; i++)
                    {
                        yield return new WaitForFixedUpdate();
                    }

                    float ground = SurfaceHeight(target.xz);
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[Geoshift] Rigidbody drop: collision ready after {0} frames, ball rests at y {1:F2} over ground {2:F2}, speed {3:F3} m/s; " +
                        "worst collision activation {4:F2} ms per frame.", frames, ball.transform.position.y, ground, body.linearVelocity.magnitude, worstActivate));
                    Assert.That(ball.transform.position.y, Is.InRange(ground - 0.5f, ground + 2f), "landed on the terrain, not through it");
                    Assert.That(worstActivate, Is.LessThan(StreamingSettings.Default.FrameBudgetMilliseconds), "cooking never spikes the main thread");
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
        }

        [UnityTest]
        public IEnumerator SurfaceLookupReturnsThePaintedPaletteMaterial()
        {
            using (StreamingTestWorld test = CreateWorld())
            {
                MaterialPalette palette = MaterialPalette.CreateDefault();
                test.Asset.Palette = palette;
                WorldInstance world = null;
                yield return Load(test, new WorldLoadOptions
                {
                    InitialPosition = float3.zero,
                    ReadyRadius = 100f,
                    Settings = new WorldSettingsValues { Radii = new LayerRadii { TerrainVisual = 200f, TerrainCollision = 120f } },
                }, w => world = w);
                GameObject cube = null;
                try
                {
                    Physics.SyncTransforms();
                    for (float dz = -4f; dz <= 4f; dz += 2f)
                    {
                        for (float dx = -4f; dx <= 4f; dx += 2f)
                        {
                            Assert.That(Physics.Raycast(new Vector3(Patch.x + dx, 100f, Patch.z + dz), Vector3.down, out RaycastHit hit, 200f), Is.True);
                            SurfaceInfo s = SurfaceLookup.GetMaterial(hit);
                            Assert.That(s.IsTerrain, Is.True);
                            Assert.That(s.MaterialIndex, Is.EqualTo(Sand), "painted patch");
                            Assert.That(s.Tag, Is.EqualTo("Sand"));
                            Assert.That(s.Entry, Is.SameAs(palette[Sand]));
                            Assert.That(s.World, Is.SameAs(world));
                        }
                    }

                    Assert.That(Physics.Raycast(new Vector3(-60f, 100f, 60f), Vector3.down, out RaycastHit outside, 200f), Is.True);
                    SurfaceInfo ground = SurfaceLookup.GetMaterial(outside);
                    Assert.That(ground.MaterialIndex, Is.Not.EqualTo(Sand), "unpainted ground keeps its material");
                    Assert.That(ground.Tag, Is.EqualTo(palette.SurfaceTagOf(ground.MaterialIndex)));

                    cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    cube.transform.position = new Vector3(0f, 60f, 0f);
                    Physics.SyncTransforms();
                    Assert.That(Physics.Raycast(new Vector3(0f, 100f, 0f), Vector3.down, out RaycastHit onCube, 200f), Is.True);
                    Assert.That(SurfaceLookup.TryGetSurface(onCube, out SurfaceInfo none), Is.False, "other colliders are not terrain");
                    Assert.That(none.IsTerrain, Is.False);
                }
                finally
                {
                    if (cube != null)
                    {
                        UnityEngine.Object.Destroy(cube);
                    }

                    WorldManager.Unload(world);
                    UnityEngine.Object.Destroy(palette);
                }

                yield return null;
            }
        }
    }
}
