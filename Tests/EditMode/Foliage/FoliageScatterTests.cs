using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Benchmarks;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Inspectors;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Streaming.Instancing;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Wind;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-28: scatter by rules, exclusion volumes and ground colour blending.</summary>
    public class FoliageScatterTests
    {
        private NativeScope _scope;
        private FoliagePainter _painter;
        private readonly List<UnityEngine.Object> _destroy = new List<UnityEngine.Object>();
        private readonly List<IDisposable> _dispose = new List<IDisposable>();

        private static readonly Aabb Everywhere = new Aabb(new float3(-1e6f), new float3(1e6f));

        // One step of the stored positions (128 m tiles): an instance on a region's edge may be rounded just outside. The layout
        // depends on the type's GUID, which is new in every run.
        private const float PositionStep = 128f / 65535f;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("T28Test");
            _painter = new FoliagePainter { WorldSeed = 0xF0BEu };
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _dispose.Count - 1; i >= 0; i--)
            {
                _dispose[i].Dispose();
            }

            _dispose.Clear();
            _painter.Dispose();
            foreach (UnityEngine.Object o in _destroy)
            {
                if (o != null)
                {
                    UnityEngine.Object.DestroyImmediate(o);
                }
            }

            _destroy.Clear();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak: " + _scope.Report());
            _scope.Dispose();
        }

        [Test]
        public void ForestFloorOverOneSquareKilometreIsDeterministicAndExclusionsStayClear()
        {
            TerrainField field = Hills(500f);
            FoliageSet set = ForestFloor(out FoliageType[] types);
            List<FoliageBrushType> brush = SetTypes(set, types);
            var region = new FoliageVolumeShape { Kind = FoliageVolumeKind.Box, Center = Vector3.zero, Size = new Vector3(1000f, 400f, 1000f) };
            var rules = new FoliageScatterRules { Seed = 7, Clumping = 0.5f, ClumpSize = 15f };

            // A rotated box (a house) and a polygon (a yard) block the scatter.
            var house = new FoliageVolumeShape { Kind = FoliageVolumeKind.Box, Size = new Vector3(30f, 300f, 20f) };
            Matrix4x4 houseAt = Matrix4x4.TRS(new Vector3(120f, 0f, 80f), Quaternion.Euler(0f, 30f, 0f), Vector3.one);
            var yard = new FoliageVolumeShape
            {
                Kind = FoliageVolumeKind.Polygon, MinY = -200f, MaxY = 200f,
                Points = new List<Vector2> { new Vector2(-250f, -200f), new Vector2(-180f, -210f), new Vector2(-190f, -150f), new Vector2(-230f, -120f) },
            };
            _painter.Exclusions.Add(house, houseAt);
            _painter.Exclusions.Add(yard, Matrix4x4.identity);

            FoliageGrid grid = Grid(types);
            int first = _painter.ScatterRegion(field, grid, region, Matrix4x4.identity, Everywhere, default, brush, rules);
            float firstSeconds = _painter.LastScatterMilliseconds / 1000f;
            ulong hashA = HashOf(grid);
            int[] perType = new int[types.Length];
            ForEach(grid, (p, inst) => perType[inst.TypeId]++);

            int second = _painter.ScatterRegion(field, grid, region, Matrix4x4.identity, Everywhere, default, brush, rules);
            float secondSeconds = _painter.LastScatterMilliseconds / 1000f;
            Assert.That(_painter.LastScatterRemoved, Is.EqualTo(first), "the rerun replaces the region's instances");
            Assert.That(second, Is.EqualTo(first));
            Assert.That(HashOf(grid), Is.EqualTo(hashA), "the same seed twice gives identical results");

            FoliageGrid fresh = Grid(types);
            _painter.ScatterRegion(field, fresh, region, Matrix4x4.identity, Everywhere, default, brush, rules);
            Assert.That(HashOf(fresh), Is.EqualTo(hashA), "a fresh grid gives the same hash");

            FoliageGrid other = Grid(types);
            rules.Seed = 8;
            int otherCount = _painter.ScatterRegion(field, other, region, Matrix4x4.identity, Everywhere, default, brush, rules);
            Assert.That(HashOf(other), Is.Not.EqualTo(hashA), "another seed gives another layout");
            Assert.That(otherCount, Is.InRange(first * 0.9f, first * 1.1f), "of about the same density");

            // Exclusions keep their area clear, the ground around them is covered.
            FoliageVolumeSet volumes = _painter.Exclusions.AsSet();
            int inside = 0, nearHouse = 0;
            ForEach(grid, (p, inst) =>
            {
                inside += volumes.ContainsAny(p) ? 1 : 0;
                float d = math.distance(p.xz, new float2(120f, 80f));
                nearHouse += d > 25f && d < 40f ? 1 : 0;
            });

            Debug.Log($"T-28 Forest Floor over 1 km²: {first:N0} instances (grass {perType[0]:N0}, plants {perType[1]:N0}/{perType[2]:N0}/{perType[3]:N0}), " +
                      $"first scatter {firstSeconds:0.00} s, rerun {secondSeconds:0.00} s; hash {hashA:X16}; seed 8: {otherCount:N0}; inside exclusions {inside}, " +
                      $"ring around the house {nearHouse}.");
            Assert.That(first, Is.GreaterThan(500000), "the region is filled");
            Assert.That(inside, Is.Zero, "exclusion volumes stay clear");
            Assert.That(nearHouse, Is.GreaterThan(100), "the ground around the house is covered");
            for (int t = 0; t < types.Length; t++)
            {
                Assert.That(perType[t], Is.GreaterThan(0), "every type of the set is placed: " + types[t].name);
            }
        }

        [Test]
        public void AZoneIsAScatterRegion()
        {
            TerrainField field = Flat(80, 0.3f, 1);
            FoliageType[] types = Types(1);
            types[0].Density = 1f;
            types[0].MinSpacing = 0.05f;
            var zone = new LowPolyWorldbuilder.Zones.ZoneDefinition { Name = "Meadow" };
            zone.Shapes.Add(LowPolyWorldbuilder.Zones.ZoneShape.CreatePolygon(new[] { new float2(-60f, -60f), new float2(-20f, -60f), new float2(-20f, -20f), new float2(-60f, -20f) }, -20f, 20f));
            zone.Shapes.Add(LowPolyWorldbuilder.Zones.ZoneShape.CreateBox(new float3(30f, 0f, 30f), new float3(20f, 40f, 10f), 40f));
            var regions = FoliageScatterCommands.RegionsOf(zone);
            Assert.That(regions.Count, Is.EqualTo(2));

            FoliageGrid grid = Grid(types);
            var brush = new List<FoliageBrushType> { FoliageBrushType.Of(types[0], 0) };
            int placed = 0;
            foreach ((FoliageVolumeShape shape, Matrix4x4 toWorld) in regions)
            {
                placed += _painter.ScatterRegion(field, grid, shape, toWorld, Everywhere, default, brush, new FoliageScatterRules());
            }

            var buffer = new FoliageVolumeBuffer(_scope);
            _dispose.Add(buffer);
            foreach ((FoliageVolumeShape shape, Matrix4x4 toWorld) in regions)
            {
                buffer.Add(shape, toWorld);
            }

            int outside = 0, inPolygon = 0, inBox = 0;
            ForEach(grid, (p, inst) =>
            {
                outside += buffer.AsSet().ContainsAnyNear(p, PositionStep) ? 0 : 1;
                inPolygon += p.x < -19f && p.z < -19f ? 1 : 0;
                inBox += p.x > 10f ? 1 : 0;
            });
            float target = 1f * (40f * 40f + 20f * 10f);
            Debug.Log($"T-35 zone as scatter region: {placed} placed (target {target}), {outside} outside, {inPolygon} in the polygon, {inBox} in the rotated box");
            Assert.That(outside, Is.Zero, "only inside the zone's shapes");
            Assert.That(inPolygon, Is.GreaterThan(1000), "the polygon shape is filled");
            Assert.That(inBox, Is.GreaterThan(100), "the rotated box shape is filled");
            Assert.That(placed, Is.InRange(target * 0.85f, target * 1.15f), "at the type's density over both shapes");
        }

        [Test]
        public void PolygonRegionsRulesAndClumpingShapeTheScatter()
        {
            TerrainField field = Flat(80, 0.3f, 1);
            FoliageType[] types = Types(1);
            types[0].Density = 2f;
            types[0].MinSpacing = 0.05f;
            FoliageGrid grid = Grid(types);
            var brush = new List<FoliageBrushType> { FoliageBrushType.Of(types[0], 0) };
            var polygon = new FoliageVolumeShape
            {
                Kind = FoliageVolumeKind.Polygon, MinY = -20f, MaxY = 20f,
                Points = new List<Vector2> { new Vector2(-50f, -50f), new Vector2(50f, -50f), new Vector2(50f, 0f), new Vector2(0f, 0f), new Vector2(0f, 50f), new Vector2(-50f, 50f) },
            };

            int placed = _painter.ScatterRegion(field, grid, polygon, Matrix4x4.identity, Everywhere, default, brush, new FoliageScatterRules());
            var buffer = new FoliageVolumeBuffer(_scope);
            _dispose.Add(buffer);
            buffer.Add(polygon, Matrix4x4.identity);
            int outside = 0;
            ForEach(grid, (p, inst) => outside += buffer.AsSet().ContainsAnyNear(p, PositionStep) ? 0 : 1);
            float target = 2f * 7500f;
            Debug.Log($"T-28 L-shaped polygon: {placed} placed (target {target}), {outside} outside");
            Assert.That(outside, Is.Zero, "only inside the polygon");
            Assert.That(placed, Is.InRange(target * 0.9f, target * 1.1f), "at the type's density");

            // Rules filter on top of the type's own filters.
            var high = new FoliageScatterRules { AltitudeRange = new Vector2(5f, 100f) };
            Assert.That(_painter.ScatterRegion(field, Grid(types), polygon, Matrix4x4.identity, Everywhere, default, brush, high), Is.Zero, "altitude rule");
            var rock = new FoliageScatterRules { AllowedMaterials = 1u << 2 };
            Assert.That(_painter.ScatterRegion(field, Grid(types), polygon, Matrix4x4.identity, Everywhere, default, brush, rock), Is.Zero, "material rule");
            var steep = new FoliageScatterRules { SlopeRange = new Vector2(30f, 90f) };
            Assert.That(_painter.ScatterRegion(field, Grid(types), polygon, Matrix4x4.identity, Everywhere, default, brush, steep), Is.Zero, "slope rule");
            var half = new FoliageScatterRules { DensityScale = 0.5f };
            int halfCount = _painter.ScatterRegion(field, Grid(types), polygon, Matrix4x4.identity, Everywhere, default, brush, half);
            Assert.That(halfCount, Is.InRange(placed * 0.45f, placed * 0.55f), "density scale");

            // Clumping: the same mean area, patchier. Count per 5 m cell and compare the spread.
            var box = new FoliageVolumeShape { Kind = FoliageVolumeKind.Box, Size = new Vector3(150f, 40f, 150f) };
            FoliageGrid even = Grid(types), clumped = Grid(types);
            _painter.ScatterRegion(field, even, box, Matrix4x4.identity, Everywhere, default, brush, new FoliageScatterRules());
            _painter.ScatterRegion(field, clumped, box, Matrix4x4.identity, Everywhere, default, brush, new FoliageScatterRules { Clumping = 1f, ClumpSize = 12f });
            float evenSpread = CellSpread(even, out float evenMean, out int evenEmpty);
            float clumpSpread = CellSpread(clumped, out float clumpMean, out int clumpEmpty);
            Debug.Log($"T-28 clumping: even mean {evenMean:0.0}/cell cv {evenSpread:0.00} empty {evenEmpty}; clumped mean {clumpMean:0.0}/cell cv {clumpSpread:0.00} empty {clumpEmpty}");
            Assert.That(clumpSpread, Is.GreaterThan(evenSpread * 3f), "clumping makes patches");
            Assert.That(clumpEmpty, Is.GreaterThan(evenEmpty + 50), "with bare ground between");
            Assert.That(clumpMean, Is.GreaterThan(evenMean * 0.3f), "but still a good share of the density");
        }

        [Test]
        public void ExclusionsBlockPaintingAndClearInsideAndScatterUndo()
        {
            TerrainField field = Flat(60, 0.3f, 1);
            FoliageType[] types = Types(2);
            FoliageGrid grid = Grid(types);
            var undo = new FoliageUndoStack(grid);
            _dispose.Add(undo);
            _painter.Recorder = undo;
            var both = new List<FoliageBrushType> { FoliageBrushType.Of(types[0], 0), FoliageBrushType.Of(types[1], 1) };
            string empty = Snapshot(grid);

            // Scatter both types, then scatter type 0 again with another seed: type 1 is untouched.
            undo.BeginRecording();
            _painter.ScatterRegion(field, grid, null, Matrix4x4.identity, new Aabb(new float3(-40f, -50f, -40f), new float3(40f, 50f, 40f)), default, both, new FoliageScatterRules());
            Assert.That(undo.EndRecording(FoliageScatterCommands.ScatterUndoName), Is.True);
            string scattered = Snapshot(grid);
            int type1 = Count(grid, 1);
            undo.BeginRecording();
            _painter.ScatterRegion(field, grid, null, Matrix4x4.identity, new Aabb(new float3(-40f, -50f, -40f), new float3(40f, 50f, 40f)), default,
                new List<FoliageBrushType> { both[0] }, new FoliageScatterRules { Seed = 99 });
            Assert.That(undo.EndRecording(FoliageScatterCommands.ScatterUndoName), Is.True);
            string rescattered = Snapshot(grid);
            Assert.That(Count(grid, 1), Is.EqualTo(type1), "other types stay");
            Assert.That(rescattered, Is.Not.EqualTo(scattered));

            // Clear inside an exclusion box (both types), as one step.
            var shape = new FoliageVolumeShape { Kind = FoliageVolumeKind.Box, Size = new Vector3(16f, 20f, 10f) };
            Matrix4x4 at = Matrix4x4.TRS(new Vector3(-10f, 0f, 5f), Quaternion.Euler(0f, 45f, 0f), Vector3.one);
            _painter.Exclusions.Add(shape, at);
            long before = grid.Count;
            undo.BeginRecording();
            int removed = _painter.RemoveInside(grid, _painter.Exclusions.AsSet(), -1, _painter.Exclusions[0].WorldBounds, null);
            Assert.That(undo.EndRecording(FoliageScatterCommands.ClearUndoName), Is.True);
            string cleared = Snapshot(grid);
            Assert.That(removed, Is.InRange(2f * 160f * 2f * 0.8f, 2f * 160f * 2f * 1.2f), "both types inside the 160 m² box");
            Assert.That(grid.Count, Is.EqualTo(before - removed));
            Assert.That(CountInside(grid, _painter.Exclusions.AsSet()), Is.Zero);

            // Painting over the volume places nothing inside it, but fills the rest of the brush.
            _painter.Recorder = null;
            FoliageGrid painted = Grid(types);
            var dab = new BrushShape { Kind = BrushShapeKind.Sphere, Center = new float3(-10f, 0.3f, 5f), Rotation = quaternion.identity, Extents = 15f };
            dab.SetConstantFalloff(1f);
            int paintedCount = _painter.Paint(field, painted, dab, 1f, both);
            Assert.That(paintedCount, Is.GreaterThan(1000));
            Assert.That(CountInside(painted, _painter.Exclusions.AsSet()), Is.Zero, "painting is blocked inside");

            // Undo walks back clear, rescatter and scatter; redo restores them.
            var states = new[] { empty, scattered, rescattered, cleared };
            for (int i = 3; i >= 1; i--)
            {
                Undo.PerformUndo();
                undo.Synchronize();
                Assert.That(Snapshot(grid), Is.EqualTo(states[i - 1]), "undo step " + i);
            }

            for (int i = 1; i <= 3; i++)
            {
                Undo.PerformRedo();
                undo.Synchronize();
                Assert.That(Snapshot(grid), Is.EqualTo(states[i]), "redo step " + i);
            }
        }

        [Test]
        public void GroundColourMaterialsCarryTheTypeSettingsAndTheGroundIndex()
        {
            Shader shader = WorldResources.Load().FoliageShader;
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, "LPWFoliageLit compiles");
            var renderer = new InstanceBatchRenderer(64, _scope);
            _dispose.Add(renderer);
            var set = new FoliageRenderSet(renderer, shader);
            _dispose.Add(set);
            var source = Track(new Material(Shader.Find("Universal Render Pipeline/Lit")));
            Material plain = set.ConvertMaterial(source, default, default);
            Material ground = set.ConvertMaterial(source, default, new FoliageMaterialGround(0.6f, 0.25f));
            Assert.That(plain.GetFloat("_GroundBlend"), Is.Zero);
            Assert.That(ground.GetFloat("_GroundBlend"), Is.EqualTo(0.6f).Within(1e-4f));
            Assert.That(ground.GetFloat("_GroundBlendTop"), Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(set.ConvertMaterial(source, default, new FoliageMaterialGround(0.601f, 0.25f)), Is.SameAs(ground), "near settings share");
            var own = Track(new Material(shader));
            Assert.That(set.ConvertMaterial(own, default, default), Is.SameAs(own));
            Assert.That(set.ConvertMaterial(own, default, new FoliageMaterialGround(1f, 1f)), Is.Not.SameAs(own), "ground blending needs its own material");

            FoliageType type = Types(1)[0];
            type.GroundBlend = 0.7f;
            type.GroundBlendHeight = 0.5f;
            FoliageMaterialGround g = FoliageRenderSet.GroundOf(type, type.Variants[0].Meshes);
            Assert.That(g.Strength, Is.EqualTo(0.7f).Within(1e-4f));
            Assert.That(g.Height, Is.EqualTo(type.Variants[0].Meshes.Bounds.max.y * 0.5f).Within(0.01f));
            type.GroundBlend = 0f;
            Assert.That(FoliageRenderSet.GroundOf(type, type.Variants[0].Meshes).IsActive, Is.False);

            var instance = new FoliageInstance { TypeVariant = FoliageInstance.MakeTypeVariant(0, 0) };
            instance.SetScale(new float3(1f));
            instance.GroundMaterial = 13;
            FoliageRenderSet.Convert(instance, float3.zero, 0, new FoliageGroupInfo { BaseTint = new float4(1f), TintColor = new float4(1f), BoundsRadius = 1f }, out _, out _, out float4 tint);
            Assert.That(tint.w, Is.EqualTo(13f), "the tint's alpha carries the ground index");
        }

        [Test]
        public void RepaintingTheGroundUnderGrassChangesItsTint()
        {
            GameObject prefab = FoliagePackAssets.Available ? FoliagePackAssets.Grass : null;
            FoliageType grass = prefab != null ? Track(FoliageTypeCreator.CreateFromPrefab(prefab)) : Types(1)[0];
            grass.GroundBlend = 0.85f;
            grass.GroundBlendHeight = 0.7f;
            grass.WindMode = WindMode.None;
            var types = new[] { grass };

            MaterialPalette palette = Track(MaterialPalette.CreateDefault());
            palette[1].Side.Tint = new Color(0.9f, 0.1f, 0.05f); // red soil
            palette[2].Side.Tint = new Color(0.05f, 0.2f, 0.95f); // blue ice
            palette[1].Side.Albedo = palette[2].Side.Albedo = null;
            palette[1].UseTopSurface = palette[2].UseTopSurface = false;
            palette.MarkChanged();
            var binder = new PaletteBinder(palette);
            _dispose.Add(binder);
            binder.Sync(palette, MaterialBlendMode.Blended);

            TerrainField red = Flat(12, 0f, 1);
            TerrainField blue = Flat(12, 0f, 2);
            FoliageGrid grid = Grid(types);
            for (int i = 0; i < 3; i++)
            {
                grid.Add(new float3(-3f + 3f * i, 0f, 0f), 0, 0, quaternion.identity, new float3(prefab != null ? 6f : 1f), new float3(0f, 1f, 0f), (uint)(i + 1));
            }

            var conformer = new FoliageConformer();
            _dispose.Add(conformer);
            var bounds = new Aabb(new float3(-10f), new float3(10f));
            conformer.Conform(red, grid, bounds);
            ForEach(grid, (p, inst) => Assert.That(inst.GroundMaterial, Is.EqualTo(1), "on red soil"));

            var renderer = new InstanceBatchRenderer(64, _scope);
            _dispose.Add(renderer);
            Assert.That(renderer.Supported, Is.True);
            var set = new FoliageRenderSet(renderer, WorldResources.Load().FoliageShader);
            _dispose.Add(set);
            set.Build(types);
            int alloc = -1;
            Upload(grid, set, renderer, ref alloc);

            var camera = Track(new GameObject("T28 Camera")).AddComponent<Camera>();
            camera.transform.SetPositionAndRotation(new Vector3(0f, prefab != null ? 1.6f : 0.8f, -9f), Quaternion.Euler(4f, 0f, 0f));
            camera.fieldOfView = 40f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            var light = Track(new GameObject("T28 Sun")).AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.None;
            light.transform.rotation = Quaternion.Euler(40f, -20f, 0f);

            renderer.Update();
            bool wasAsync = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            Color32[] before, after;
            try
            {
                Capture(camera, "T-28_Ground_Red");
                before = Capture(camera, "T-28_Ground_Red");

                // The ground is repainted: the stroke end refreshes the instances' ground material (T-26 hook), the view
                // re-uploads the changed tile.
                conformer.Conform(blue, grid, bounds);
                ForEach(grid, (p, inst) => Assert.That(inst.GroundMaterial, Is.EqualTo(2), "on blue ice"));
                Upload(grid, set, renderer, ref alloc);
                renderer.Update();
                after = Capture(camera, "T-28_Ground_Blue");
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = wasAsync;
            }

            Tint(before, out int coveredBefore, out float redBefore, out float blueBefore);
            Tint(after, out int coveredAfter, out float redAfter, out float blueAfter);
            Debug.Log($"T-28 ground colour: {coveredBefore} grass pixels on red soil (mean r {redBefore:0.000}, b {blueBefore:0.000}); " +
                      $"{coveredAfter} on blue ice (mean r {redAfter:0.000}, b {blueAfter:0.000}).");
            Assert.That(coveredBefore, Is.GreaterThan(500), "the grass is in view");
            Assert.That(coveredAfter, Is.EqualTo(coveredBefore).Within(coveredBefore / 50), "the same grass");
            Assert.That(redBefore - blueBefore, Is.GreaterThan(0.05f), "reddish on red soil");
            Assert.That(blueAfter - redAfter, Is.GreaterThan(0.05f), "bluish after repainting the ground");
        }

        // ---------- helpers ----------

        private static void Upload(FoliageGrid grid, FoliageRenderSet set, InstanceBatchRenderer renderer, ref int alloc)
        {
            if (alloc < 0)
            {
                alloc = renderer.Allocate((int)grid.Count);
            }

            var cull = new NativeList<InstanceCullData>(16, Allocator.Persistent);
            var all = new NativeList<InstanceCullData>(16, Allocator.Persistent);
            var allMatrices = new NativeList<PackedMatrix>(16, Allocator.Persistent);
            var allTints = new NativeList<float4>(16, Allocator.Persistent);
            var matrices = new NativeList<PackedMatrix>(16, Allocator.Persistent);
            var tints = new NativeList<float4>(16, Allocator.Persistent);
            var range = new NativeArray<float>(2, Allocator.Persistent);
            try
            {
                foreach (int2 t in grid.SortedTiles())
                {
                    FoliageTile tile = grid.GetTile(t);
                    new FoliageConvertJob
                    {
                        Instances = tile.Instances, Quantizer = tile.Quantizer, GroupOf = set.GroupOf, Info = set.Info, GroupDistance = set.GroupDrawDistance,
                        Cutoff = -1f, Cull = cull, Matrices = matrices, Tints = tints, Range = range,
                    }.Run();
                    all.AddRange(cull.AsArray());
                    allMatrices.AddRange(matrices.AsArray());
                    allTints.AddRange(tints.AsArray());
                }

                renderer.Write(alloc, all.AsArray(), allMatrices.AsArray(), allTints.AsArray());
            }
            finally
            {
                all.Dispose();
                allMatrices.Dispose();
                allTints.Dispose();
                cull.Dispose();
                matrices.Dispose();
                tints.Dispose();
                range.Dispose();
            }
        }

        private static void Tint(Color32[] pixels, out int covered, out float red, out float blue)
        {
            covered = 0;
            red = blue = 0f;
            foreach (Color32 c in pixels)
            {
                if (c.r + c.g + c.b > 20)
                {
                    covered++;
                    float sum = c.r + c.g + c.b;
                    red += c.r / sum;
                    blue += c.b / sum;
                }
            }

            red /= math.max(1, covered);
            blue /= math.max(1, covered);
        }

        private static Color32[] Capture(Camera camera, string name)
        {
            const int Width = 480, Height = 320;
            var rt = new RenderTexture(Width, Height, 24);
            RenderTexture previous = RenderTexture.active;
            try
            {
                camera.targetTexture = rt;
                camera.Render();
                RenderTexture.active = rt;
                var texture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                texture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                texture.Apply();
                string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "LPW", "Screens"));
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, name + ".png"), texture.EncodeToPNG());
                Color32[] pixels = texture.GetPixels32();
                UnityEngine.Object.DestroyImmediate(texture);
                return pixels;
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }

        private TerrainField Hills(float halfExtent)
        {
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(28u, halfExtent, 0, Allocator.Persistent);
            source.SolidGround = true;
            source.GroundY = -8f;
            source.HillAmplitude = 30f;
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1 << 16, source.GroundBrickY(1f, FieldConstants.BrickSize), SyntheticTerrainSource.RockMaterial);
            _dispose.Add(field);
            try
            {
                FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
            }
            finally
            {
                source.Dispose();
            }

            return field;
        }

        private TerrainField Flat(int half, float height, byte material)
        {
            TerrainField field = TestFields.FromSdf(_scope, p => p.y - height, new int3(-half, -9, -half), new int3(half, 6, half), -1, material);
            _dispose.Add(field);
            return field;
        }

        private FoliageGrid Grid(FoliageType[] types)
        {
            var grid = new FoliageGrid(_scope, 128f, new FoliageTypeTable(types));
            _dispose.Add(grid);
            return grid;
        }

        private FoliageType[] Types(int count)
        {
            var cube = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            var types = new FoliageType[count];
            for (int i = 0; i < count; i++)
            {
                types[i] = Track(ScriptableObject.CreateInstance<FoliageType>());
                types[i].name = "T28 Type " + i;
                types[i].AddVariant(cube);
                types[i].Density = 2f;
                types[i].MinSpacing = 0.05f;
                types[i].SlopeRange = new Vector2(0f, 60f);
                types[i].Variation = TransformVariation.Default;
            }

            return types;
        }

        // The Forest Floor set: pack grass and three plants (cube stand-ins without the pack), 4 : 1 : 1 : 1.
        private FoliageSet ForestFloor(out FoliageType[] types)
        {
            var set = Track(ScriptableObject.CreateInstance<FoliageSet>());
            set.name = "Forest Floor";
            string[] plants = { "Plant_01", "Plant_02", "Plant_03" };
            if (FoliagePackAssets.Available)
            {
                types = new FoliageType[4];
                types[0] = Track(FoliageTypeCreator.CreateFromPrefab(FoliagePackAssets.Grass));
                for (int i = 0; i < 3; i++)
                {
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FoliagePackAssets.PackFolder + "/Vegetation/" + plants[i] + ".prefab");
                    types[i + 1] = Track(FoliageTypeCreator.CreateFromPrefab(prefab));
                }
            }
            else
            {
                types = Types(4);
                types[0].Density = 4f;
                for (int i = 1; i < 4; i++)
                {
                    types[i].Density = 0.3f;
                }
            }

            for (int i = 0; i < types.Length; i++)
            {
                // Stable GUIDs: the candidate grid's salt includes the type GUID, so the hash repeats across runs.
                var so = new SerializedObject(types[i]);
                so.FindProperty("_guid").stringValue = "t28forestfloor" + i;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            set.Add(types[0], 4f);
            for (int i = 1; i < 4; i++)
            {
                set.Add(types[i], 1f);
            }

            return set;
        }

        private static List<FoliageBrushType> SetTypes(FoliageSet set, FoliageType[] types)
        {
            var result = new List<FoliageBrushType>();
            for (int i = 0; i < types.Length; i++)
            {
                FoliageBrushType bt = FoliageBrushType.Of(types[i], i);
                bt.Density *= set.ShareOf(types[i]);
                result.Add(bt);
            }

            return result;
        }

        private static void ForEach(FoliageGrid grid, Action<float3, FoliageInstance> visit)
        {
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                for (int i = 0; i < tile.Count; i++)
                {
                    visit(tile.GetPosition(i), tile[i]);
                }
            }
        }

        private static int Count(FoliageGrid grid, int type)
        {
            int n = 0;
            ForEach(grid, (p, inst) => n += inst.TypeId == type ? 1 : 0);
            return n;
        }

        private static int CountInside(FoliageGrid grid, FoliageVolumeSet volumes)
        {
            int n = 0;
            ForEach(grid, (p, inst) => n += volumes.ContainsAny(p) ? 1 : 0);
            return n;
        }

        // Coefficient of variation of the instance count per 5 m cell inside [-70, 70]².
        private static float CellSpread(FoliageGrid grid, out float mean, out int empty)
        {
            const int Cells = 28;
            var counts = new int[Cells * Cells];
            ForEach(grid, (p, inst) =>
            {
                var c = (int2)math.floor((p.xz + 70f) / 5f);
                if (math.all(c >= 0 & c < Cells))
                {
                    counts[c.y * Cells + c.x]++;
                }
            });

            double sum = 0, sq = 0;
            empty = 0;
            foreach (int c in counts)
            {
                sum += c;
                sq += (double)c * c;
                empty += c == 0 ? 1 : 0;
            }

            mean = (float)(sum / counts.Length);
            double variance = sq / counts.Length - mean * (double)mean;
            return (float)(math.sqrt(math.max(0.0, variance)) / math.max(1e-6, mean));
        }

        private static ulong HashOf(FoliageGrid grid)
        {
            ulong h = 14695981039346656037UL;
            void Mix(ulong v)
            {
                for (int b = 0; b < 8; b++)
                {
                    h ^= (v >> (8 * b)) & 0xFF;
                    h *= 1099511628211UL;
                }
            }

            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                Mix((ulong)(uint)t.x << 32 | (uint)t.y);
                Mix((ulong)BitConverter.SingleToInt32Bits(tile.BaseHeight));
                for (int i = 0; i < tile.Count; i++)
                {
                    FoliageInstance f = tile[i];
                    Mix(f.Seed);
                    Mix((ulong)f.PositionX | (ulong)f.PositionY << 16 | (ulong)f.PositionZ << 32);
                    Mix(f.Rotation);
                    Mix((ulong)f.TypeVariant << 32 | f.PackedNormal);
                    Mix((ulong)f.ScaleX | (ulong)f.ScaleY << 8 | (ulong)f.ScaleZ << 16 | (ulong)f.Flags << 24);
                }
            }

            return h;
        }

        private static string Snapshot(FoliageGrid grid)
        {
            var sb = new System.Text.StringBuilder();
            foreach (int2 t in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(t);
                sb.Append(t).Append(':').Append(tile.Count).Append(':');
                for (int i = 0; i < tile.Count; i++)
                {
                    FoliageInstance f = tile[i];
                    sb.Append(f.Seed).Append(',').Append(f.QuantizedPosition).Append(',').Append(f.TypeVariant).Append(';');
                }

                sb.Append('\n');
            }

            return sb.ToString();
        }

        private T Track<T>(T o) where T : UnityEngine.Object
        {
            _destroy.Add(o);
            return o;
        }
    }
}
