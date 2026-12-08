using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor.ShortcutManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    public class BrushTests
    {
        private static BrushShape Shape(BrushShapeKind kind, float3 extents, float3 center = default, quaternion rotation = default)
        {
            var shape = new BrushShape
            {
                Kind = kind,
                Center = center,
                Rotation = rotation.Equals(default(quaternion)) ? quaternion.identity : rotation,
                Extents = extents,
            };
            var table = new float[BrushShape.FalloffResolution];
            for (int i = 0; i < table.Length; i++)
            {
                table[i] = 1f - i / (float)(table.Length - 1); // linear
            }

            shape.SetFalloff(table);
            return shape;
        }

        [Test]
        public void SphereWeightFollowsTheFalloff()
        {
            BrushShape s = Shape(BrushShapeKind.Sphere, new float3(4f));
            Assert.That(BrushMath.BrushWeight(float3.zero, s), Is.EqualTo(1f).Within(1e-5f));
            Assert.That(BrushMath.BrushWeight(new float3(2f, 0f, 0f), s), Is.EqualTo(0.5f).Within(0.01f));
            Assert.That(BrushMath.BrushWeight(new float3(0f, 0f, -3f), s), Is.EqualTo(0.25f).Within(0.01f));
            Assert.That(BrushMath.BrushWeight(new float3(0f, 4f, 0f), s), Is.EqualTo(0f));
            Assert.That(BrushMath.BrushWeight(new float3(3f, 3f, 0f), s), Is.EqualTo(0f), "Outside the sphere");
            Assert.That(BrushMath.FalloffRadiusAt(s, 0.5f), Is.EqualTo(0.5f).Within(0.01f));
        }

        [Test]
        public void ShapesUseTheirOwnNormalisedDistance()
        {
            var corner = new float3(3.9f, 3.9f, 3.9f);
            Assert.That(BrushMath.NormalizedDistance(corner, Shape(BrushShapeKind.Box, new float3(4f))), Is.EqualTo(0.975f).Within(1e-4f));
            Assert.That(BrushMath.NormalizedDistance(corner, Shape(BrushShapeKind.Sphere, new float3(4f))), Is.GreaterThan(1f));
            Assert.That(BrushMath.NormalizedDistance(new float3(0f, 3.9f, 0f), Shape(BrushShapeKind.Cylinder, new float3(4f))), Is.EqualTo(0.975f).Within(1e-4f));
            Assert.That(BrushMath.NormalizedDistance(new float3(2.8f, 0f, 2.8f), Shape(BrushShapeKind.Cylinder, new float3(4f))), Is.EqualTo(0.99f).Within(0.01f));

            // Ellipsoid proportions (the Ridge brush).
            BrushShape ridge = Shape(BrushShapeKind.Sphere, new float3(1f, 4f, 4f));
            Assert.That(BrushMath.BrushWeight(new float3(1.2f, 0f, 0f), ridge), Is.EqualTo(0f));
            Assert.That(BrushMath.BrushWeight(new float3(0f, 0f, 3f), ridge), Is.GreaterThan(0.2f));
        }

        [Test]
        public void RotationAndCentreArePartOfThePlacement()
        {
            quaternion q = quaternion.AxisAngle(new float3(0f, 0f, 1f), math.PI * 0.5f); // local Y becomes world -X
            BrushShape s = Shape(BrushShapeKind.Cylinder, new float3(1f, 5f, 1f), new float3(10f, 0f, 0f), q);
            Assert.That(BrushMath.BrushWeightWorld(new float3(6f, 0f, 0f), s), Is.GreaterThan(0f), "Along the rotated axis");
            Assert.That(BrushMath.BrushWeightWorld(new float3(10f, 4f, 0f), s), Is.EqualTo(0f), "World Y is now across the cylinder");
            Assert.That(s.WorldBounds.Contains(new float3(10f, 0f, 0f) + math.mul(q, new float3(1f, 5f, 1f)) * 0.99f), Is.True);
        }

        [Test]
        public unsafe void ImageMaskIsProjectedOntoTheFootprint()
        {
            // 4 × 4 mask: left half white, right half black.
            var mask = new NativeArray<byte>(16, Allocator.Persistent);
            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    mask[y * 4 + x] = (byte)(x < 2 ? 255 : 0);
                }
            }

            try
            {
                BrushShape s = Shape(BrushShapeKind.Image, new float3(4f, 2f, 4f));
                s.SetConstantFalloff(1f);
                s.ImageMask = (System.IntPtr)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(mask);
                s.ImageSize = 4;
                Assert.That(BrushMath.BrushWeight(new float3(-3f, 0f, 0f), s), Is.EqualTo(1f).Within(1e-4f));
                Assert.That(BrushMath.BrushWeight(new float3(3f, 0f, 0f), s), Is.EqualTo(0f).Within(1e-4f));
                Assert.That(BrushMath.BrushWeight(new float3(-3f, 2.5f, 0f), s), Is.EqualTo(0f), "Beyond the axial reach");
                Assert.That(BrushMath.BrushWeight(new float3(0f, 0f, 0f), s), Is.InRange(0.3f, 0.7f), "Bilinear across the edge");
            }
            finally
            {
                mask.Dispose();
            }
        }

        [Test]
        public void NoiseOnlyReducesTheWeight()
        {
            BrushShape s = Shape(BrushShapeKind.Sphere, new float3(8f));
            s.NoiseAmount = 0.8f;
            s.NoiseFrequency = 0.5f;
            s.NoiseSeed = 42u;
            var rng = new Rng(3u, 3);
            float min = 1f;
            float max = 0f;
            for (int i = 0; i < 500; i++)
            {
                float3 p = rng.NextInsideUnitSphere() * 8f;
                float plain = BrushMath.BrushWeight(p, Shape(BrushShapeKind.Sphere, new float3(8f)));
                float noisy = BrushMath.BrushWeight(p, s);
                Assert.That(noisy, Is.LessThanOrEqualTo(plain + 1e-6f));
                Assert.That(noisy, Is.GreaterThanOrEqualTo(plain * 0.2f - 1e-6f));
                if (plain > 0.5f)
                {
                    float ratio = noisy / plain;
                    min = math.min(min, ratio);
                    max = math.max(max, ratio);
                }
            }

            Assert.That(max - min, Is.GreaterThan(0.3f), "Noise varies over the brush");
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct WeightJob : IJobParallelFor
        {
            public BrushShape Shape;
            [ReadOnly] public NativeArray<float3> Points;
            public NativeArray<float> Weights;

            public void Execute(int index) => Weights[index] = BrushMath.BrushWeightWorld(Points[index], Shape);
        }

        [Test]
        public void BurstEvaluationMatchesManaged()
        {
            BrushShape s = Shape(BrushShapeKind.Sphere, new float3(6f, 3f, 5f), new float3(1f, 2f, 3f), quaternion.Euler(0.3f, 1.1f, -0.4f));
            s.NoiseAmount = 0.5f;
            s.NoiseFrequency = 0.3f;
            s.NoiseSeed = 7u;
            var points = new NativeArray<float3>(2000, Allocator.TempJob);
            var weights = new NativeArray<float>(2000, Allocator.TempJob);
            try
            {
                var rng = new Rng(11u, 1);
                for (int i = 0; i < points.Length; i++)
                {
                    points[i] = new float3(1f, 2f, 3f) + rng.NextInsideUnitSphere() * 7f;
                }

                new WeightJob { Shape = s, Points = points, Weights = weights }.Schedule(points.Length, 64).Complete();
                for (int i = 0; i < points.Length; i++)
                {
                    Assert.That(weights[i], Is.EqualTo(BrushMath.BrushWeightWorld(points[i], s)).Within(1e-4f));
                }
            }
            finally
            {
                points.Dispose();
                weights.Dispose();
            }
        }

        private static List<BrushDab> SamplePath(float3[] points, int subdivisions, float spacing)
        {
            var sampler = new BrushStrokeSampler();
            var dabs = new List<BrushDab>();
            var up = new float3(0f, 1f, 0f);
            sampler.Begin(points[0], up, spacing, dabs);
            for (int i = 1; i < points.Length; i++)
            {
                for (int k = 1; k <= subdivisions; k++)
                {
                    sampler.MoveTo(math.lerp(points[i - 1], points[i], k / (float)subdivisions), up, dabs);
                }
            }

            sampler.End();
            return dabs;
        }

        [Test]
        public void DabPositionsDoNotDependOnMouseSpeed()
        {
            float3[] path = { new float3(0f, 0f, 0f), new float3(10f, 0f, 0f), new float3(10f, 0f, 7f), new float3(3f, 2f, 12f) };
            List<BrushDab> fast = SamplePath(path, 1, 0.7f);
            List<BrushDab> slow = SamplePath(path, 50, 0.7f);
            List<BrushDab> medium = SamplePath(path, 7, 0.7f);
            Assert.That(fast.Count, Is.GreaterThan(30));
            Assert.That(slow.Count, Is.EqualTo(fast.Count));
            Assert.That(medium.Count, Is.EqualTo(fast.Count));
            for (int i = 0; i < fast.Count; i++)
            {
                Assert.That(math.distance(fast[i].Position, slow[i].Position), Is.LessThan(1e-4f), $"Dab {i}");
                Assert.That(math.distance(fast[i].Position, medium[i].Position), Is.LessThan(1e-4f), $"Dab {i}");
                Assert.That(fast[i].Index, Is.EqualTo(i));
            }

            Assert.That(fast[0].Position, Is.EqualTo(path[0]), "First dab at the stroke start");
        }

        [Test]
        public void CurvedPathsGiveTheSameDabsAtDifferentSampleRates()
        {
            float3[] Circle(int n)
            {
                var points = new float3[n + 1];
                for (int i = 0; i <= n; i++)
                {
                    float a = i * 2f * math.PI / n;
                    points[i] = new float3(math.cos(a), 0f, math.sin(a)) * 10f;
                }

                return points;
            }

            List<BrushDab> dense = SamplePath(Circle(720), 1, 1.5f);
            List<BrushDab> sparse = SamplePath(Circle(90), 4, 1.5f);
            Assert.That(math.abs(dense.Count - sparse.Count), Is.LessThanOrEqualTo(1));
            for (int i = 0; i < math.min(dense.Count, sparse.Count); i++)
            {
                Assert.That(math.distance(dense[i].Position, sparse[i].Position), Is.LessThan(0.05f), $"Dab {i}");
            }
        }

        [Test]
        public void DabsAreSpacedEvenly()
        {
            List<BrushDab> dabs = SamplePath(new[] { float3.zero, new float3(0f, 0f, 9.99f) }, 13, 1f);
            Assert.That(dabs.Count, Is.EqualTo(10));
            for (int i = 1; i < dabs.Count; i++)
            {
                Assert.That(math.distance(dabs[i].Position, dabs[i - 1].Position), Is.EqualTo(1f).Within(1e-4f));
                Assert.That(dabs[i].StrokeDistance, Is.EqualTo(i).Within(1e-4f));
            }
        }

        [Test]
        public void JitterIsDeterministicPerDab()
        {
            var brush = ScriptableObject.CreateInstance<BrushDefinition>();
            try
            {
                brush.SizeJitter = 0.5f;
                brush.RotationJitter = 90f;
                brush.StrengthJitter = 0.5f;
                var state = new BrushState { Brush = brush, Size = 10f, Strength = 1f };
                var dab = new BrushDab { Position = new float3(1f, 2f, 3f), Normal = new float3(0f, 1f, 0f), Index = 5 };
                BrushShape a = state.CreateShape(dab, new float3(0f, 0f, 1f), 99u, out float sa);
                BrushShape b = state.CreateShape(dab, new float3(0f, 0f, 1f), 99u, out float sb);
                Assert.That(a.Extents, Is.EqualTo(b.Extents));
                Assert.That(a.Rotation, Is.EqualTo(b.Rotation));
                Assert.That(sa, Is.EqualTo(sb));
                Assert.That(sa, Is.InRange(0.5f, 1f));
                Assert.That(a.Extents.x, Is.InRange(5f, 10f));

                dab.Index = 6;
                BrushShape c = state.CreateShape(dab, new float3(0f, 0f, 1f), 99u, out float sc);
                Assert.That(c.Extents.x != a.Extents.x || sc != sa, Is.True, "Another dab, another jitter");

                BrushShape preview = state.CreateShape(dab, new float3(0f, 0f, 1f), 99u, out float sp, false);
                Assert.That(preview.Extents.x, Is.EqualTo(10f));
                Assert.That(sp, Is.EqualTo(1f));
            }
            finally
            {
                Object.DestroyImmediate(brush);
            }
        }

        [Test]
        public void BrushFrameFollowsTheAlignment()
        {
            var brush = ScriptableObject.CreateInstance<BrushDefinition>();
            try
            {
                var state = new BrushState { Brush = brush };
                float3 normal = math.normalize(new float3(1f, 1f, 0f));
                brush.Alignment = BrushAlignment.SurfaceNormal;
                Assert.That(math.dot(math.mul(state.Frame(normal, new float3(0f, 0f, 1f)), new float3(0f, 1f, 0f)), normal), Is.EqualTo(1f).Within(1e-4f));
                brush.Alignment = BrushAlignment.WorldUp;
                Assert.That(math.mul(state.Frame(normal, new float3(0f, 0f, 1f)), new float3(0f, 1f, 0f)).y, Is.EqualTo(1f).Within(1e-4f));
                brush.Alignment = BrushAlignment.ViewDirection;
                Assert.That(math.mul(state.Frame(normal, new float3(0f, 0f, 1f)), new float3(0f, 1f, 0f)).z, Is.EqualTo(-1f).Within(1e-4f));
            }
            finally
            {
                Object.DestroyImmediate(brush);
            }
        }

        [Test]
        public void DefaultLibraryHasTheEightBrushes()
        {
            List<BrushDefinition> all = BrushLibrary.FindAll();
            Assert.That(all.Count, Is.GreaterThanOrEqualTo(BrushLibrary.DefaultNames.Length), "Run Rebuild Default Brushes");
            for (int i = 0; i < BrushLibrary.DefaultNames.Length; i++)
            {
                BrushDefinition brush = all[i];
                Assert.That(brush.name, Is.EqualTo(BrushLibrary.DefaultNames[i]));
                BrushShape shape = brush.CreateShape(float3.zero, quaternion.identity, 4f);
                float centre = BrushMath.BrushWeight(float3.zero, shape);
                float edge = BrushMath.BrushWeight(new float3(0f, 0f, 3.99f), shape);
                Assert.That(math.abs(edge), Is.LessThan(0.1f), brush.name + " fades out at the edge");
                if (brush.name == "Crater")
                {
                    Assert.That(centre, Is.LessThan(0f), "Crater pushes the centre the other way");
                    Assert.That(BrushMath.BrushWeight(new float3(0f, 0f, 2.8f), shape), Is.GreaterThan(0.3f), "Crater rim");
                }
                else
                {
                    Assert.That(centre, Is.GreaterThan(0.2f), brush.name + " centre weight");
                }
            }

            Assert.That(BrushLibrary.LoadDefault(), Is.SameAs(all[0]));
        }

        [Test]
        public void ImageBrushesReadNonReadableTextures()
        {
            var texture = new Texture2D(8, 8, TextureFormat.RGBA32, false, true);
            var brush = ScriptableObject.CreateInstance<BrushDefinition>();
            try
            {
                var pixels = new Color32[64];
                for (int i = 0; i < 64; i++)
                {
                    pixels[i] = (i % 8) < 4 ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 255);
                }

                texture.SetPixels32(pixels);
                texture.Apply(false, true); // no longer readable
                Assert.That(texture.isReadable, Is.False);
                brush.Shape = BrushShapeKind.Image;
                brush.Image = texture;
                brush.Falloff = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 1f));
                BrushShape shape = brush.CreateShape(float3.zero, quaternion.identity, 4f);
                Assert.That(shape.ImageSize, Is.EqualTo(8));
                Assert.That(BrushMath.BrushWeight(new float3(-3f, 0f, 0f), shape), Is.GreaterThan(0.9f));
                Assert.That(BrushMath.BrushWeight(new float3(3f, 0f, 0f), shape), Is.LessThan(0.1f));
            }
            finally
            {
                Object.DestroyImmediate(brush);
                Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void BrushShortcutsAreRegisteredAndRebindable()
        {
            var ids = new List<string>(ShortcutManager.instance.GetAvailableShortcutIds());
            foreach (string name in new[] { "Decrease Size", "Increase Size", "Decrease Strength", "Increase Strength", "Toggle Invert" })
            {
                Assert.That(ids, Does.Contain(BrushShortcuts.Prefix + name));
            }

            ShortcutBinding size = ShortcutManager.instance.GetShortcutBinding(BrushShortcuts.Prefix + "Increase Size");
            bool bracket = false;
            foreach (KeyCombination key in size.keyCombinationSequence)
            {
                bracket |= key.keyCode == KeyCode.RightBracket;
            }

            Assert.That(bracket, Is.True, "Default binding ]");
        }

        private sealed class ProbeTool : WorldTool
        {
            public int Dabs;

            protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength) => Dabs++;
        }

        [Test]
        public void WorldToolPicksTheTerrainInsideTheExtent()
        {
            var asset = ScriptableObject.CreateInstance<WorldAsset>();
            asset.name = "PickTest";
            asset.TileSize = 64;
            asset.GroundBrickY = -1;
            asset.SetTileRect(new int2(0, 0), new int2(0, 0));
            string folder = Path.Combine(Application.temporaryCachePath, "LPW_PickTest", asset.DataFolderName);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }

            using (var scope = new NativeScope("PickTestSetup"))
            using (var storage = new WorldStorage(asset, new WorldDataStore(folder)))
            {
                TerrainField field = storage.CreateField(scope);
                TileOperations.FillFlat(field, new int2(0, 0), asset.TileSizeBricks, 3.5f, 1);
                TileOperations.FillFlat(field, new int2(1, 0), asset.TileSizeBricks, 3.5f, 1);
                storage.SaveAll(field);
                field.Dispose();
            }

            var parent = new GameObject("PickTestRoot");
            var tool = ScriptableObject.CreateInstance<ProbeTool>();
            var context = new AuthoringContext(asset, folder, parent.transform, WorldResources.Load().TerrainShader);
            try
            {
                Assert.That(tool.Pick(context, new Ray(new Vector3(20f, 40f, 20f), Vector3.down), out FieldHit hit), Is.True);
                Assert.That(hit.Position.y, Is.EqualTo(3.5f).Within(0.05f));
                Assert.That(tool.Pick(context, new Ray(new Vector3(90f, 40f, 20f), Vector3.down), out _), Is.False, "Tile (1, 0) has data but is not in the extent");
            }
            finally
            {
                context.Dispose();
                Object.DestroyImmediate(tool);
                Object.DestroyImmediate(parent);
                Object.DestroyImmediate(asset);
            }
        }
    }
}
