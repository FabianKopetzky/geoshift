using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-13: palette asset, binder globals and arrays, tint encoding, vertex material seams.</summary>
    public class MaterialPaletteTests
    {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (Object o in _created)
            {
                if (o != null)
                {
                    Object.DestroyImmediate(o);
                }
            }

            _created.Clear();
        }

        private T Track<T>(T o) where T : Object
        {
            _created.Add(o);
            return o;
        }

        private Texture2D SolidTexture(int width, int height, TextureFormat format, Color color)
        {
            var texture = Track(new Texture2D(width, height, format, false));
            var pixels = new Color[width * height];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = color;
            }

            texture.SetPixels(pixels);
            texture.Apply();
            return texture;
        }

        private MaterialPalette DefaultPalette() => Track(MaterialPalette.CreateDefault());

        // ---- Tint ---------------------------------------------------------------------------------------------------

        [Test]
        public void TintCodeRoundTripsEveryByte()
        {
            for (int code = 0; code < 256; code++)
            {
                int hue = TintCode.Hue((byte)code);
                int brightness = TintCode.Brightness((byte)code);
                Assert.That(hue, Is.InRange(0, TintCode.HueCount));
                Assert.That(brightness, Is.InRange(TintCode.MinBrightness, TintCode.MaxBrightness));
                Assert.That(TintCode.Encode(hue, brightness), Is.EqualTo((byte)code));
            }

            Assert.That(TintCode.Encode(0, 0), Is.EqualTo(TintCode.Neutral));
            Assert.That(TintCode.Neutral, Is.EqualTo(FieldConstants.NeutralTint));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => TintCode.Encode(16, 0));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => TintCode.Encode(0, 8));
        }

        [Test]
        public void TintMultiplierIsNeutralAtZeroAndMonotonicInBrightness()
        {
            Assert.That(TintCode.Multiplier(TintCode.Neutral), Is.EqualTo(Color.white));
            float previous = 0f;
            for (int b = TintCode.MinBrightness; b <= TintCode.MaxBrightness; b++)
            {
                float value = TintCode.Multiplier(TintCode.Encode(0, b)).r;
                Assert.That(value, Is.GreaterThan(previous));
                previous = value;
            }

            Color red = TintCode.Multiplier(TintCode.Encode(1, 0));
            Assert.That(red.r, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(red.g, Is.EqualTo(1f - TintCode.HueStrength).Within(1e-5f), "Hue 1 is red at the hue strength");
        }

        // ---- Palette asset -------------------------------------------------------------------------------------------

        [Test]
        public void DefaultPaletteKeepsToolIndices()
        {
            MaterialPalette palette = DefaultPalette();
            Assert.That(palette.Count, Is.EqualTo(8));
            Assert.That(palette.IndexOf("Grass"), Is.EqualTo(1));
            Assert.That(palette.IndexOf("Rock"), Is.EqualTo(2));
            Assert.That(palette.SurfaceTagOf(2), Is.EqualTo("Rock"));
            Assert.That(palette.Validate(), Is.Empty);
        }

        [Test]
        public void PaletteHoldsAtMost32Entries()
        {
            MaterialPalette palette = DefaultPalette();
            while (palette.Count < MaterialPalette.MaxEntries)
            {
                palette.Add(PaletteEntry.CreateSolid("x", Color.red));
            }

            Assert.Throws<System.InvalidOperationException>(() => palette.Add(PaletteEntry.CreateSolid("too many", Color.red)));
            int version = palette.Version;
            palette.RemoveLast();
            Assert.That(palette.Count, Is.EqualTo(31));
            Assert.That(palette.Version, Is.GreaterThan(version));
        }

        [Test]
        public void ValidationReportsTexturedEntryWithoutAlbedo()
        {
            MaterialPalette palette = DefaultPalette();
            palette.Add(new PaletteEntry { Name = "Broken", Type = PaletteEntryType.Textured });
            List<string> issues = palette.Validate();
            Assert.That(issues.Count, Is.EqualTo(1));
            StringAssert.Contains("Broken", issues[0]);
        }

        // ---- Binder --------------------------------------------------------------------------------------------------

        [Test]
        public void BinderSetsGlobals()
        {
            using (var binder = new PaletteBinder())
            {
                Assert.That(Shader.GetGlobalTexture(PaletteBinder.ParamsTextureName), Is.SameAs(binder.ParamsTexture));
                Assert.That(Shader.GetGlobalTexture(PaletteBinder.AlbedoArrayName), Is.SameAs(binder.AlbedoArray));
                Assert.That(Shader.GetGlobalTexture(PaletteBinder.NormalArrayName), Is.SameAs(binder.NormalArray));
                Assert.That(Shader.GetGlobalTexture(PaletteBinder.MaskArrayName), Is.SameAs(binder.MaskArray));
                Assert.That(Shader.GetGlobalFloat(PaletteBinder.BlendModeName), Is.EqualTo(0f));
                Assert.That(binder.ParamsTexture.width, Is.EqualTo(PaletteBinder.Size));
                Assert.That(binder.ParamsTexture.height, Is.EqualTo(PaletteBinder.ParamRows));
                Assert.That(binder.ParamsTexture.filterMode, Is.EqualTo(FilterMode.Point));

                // Entry 1 (grass): linear colour, no textures.
                Color grass = ((Color)new Color32(112, 160, 72, 255)).linear;
                Color p0 = binder.ParamsTexture.GetPixel(1, 0);
                Assert.That(p0.r, Is.EqualTo(grass.r).Within(1e-4f));
                Assert.That(p0.g, Is.EqualTo(grass.g).Within(1e-4f));
                Assert.That(p0.a, Is.EqualTo(-1f), "Solid entry has no albedo slice");
                Assert.That(binder.ParamsTexture.GetPixel(1, 4).b, Is.EqualTo(0f), "No top surface");
            }
        }

        [Test]
        public void BinderBuildsArraysFromMixedEntriesAndFormats()
        {
            MaterialPalette palette = DefaultPalette();
            palette.TextureSize = PaletteTextureSize.Size256;
            Texture2D red = SolidTexture(64, 64, TextureFormat.RGB24, new Color(1f, 0f, 0f));
            Texture2D blue = SolidTexture(300, 100, TextureFormat.RGBAHalf, new Color(0f, 0f, 1f));
            Texture2D normal = SolidTexture(32, 32, TextureFormat.RGBA32, new Color(0.5f, 0.5f, 1f));
            int a = palette.Add(new PaletteEntry { Name = "Red", Type = PaletteEntryType.Textured, Side = new PaletteSurface { Albedo = red, Normal = normal } });
            int b = palette.Add(new PaletteEntry
            {
                Name = "Blue top",
                Type = PaletteEntryType.Textured,
                Side = new PaletteSurface { Albedo = red },
                UseTopSurface = true,
                Top = new PaletteSurface { Albedo = blue, Scale = 8f },
            });

            using (var binder = new PaletteBinder(palette))
            {
                Assert.That(binder.AlbedoArray.depth, Is.EqualTo(2), "Red is shared, blue is the second slice");
                Assert.That(binder.AlbedoArray.width, Is.EqualTo(256));
                Assert.That(binder.AlbedoArray.mipmapCount, Is.EqualTo(9));
                Assert.That(binder.NormalArray.depth, Is.EqualTo(1));
                Assert.That(binder.MaskArray.depth, Is.EqualTo(1), "Empty kinds still bind a placeholder slice");

                Color32 redPixel = binder.AlbedoArray.GetPixels32(0, 0)[1000];
                Color32 bluePixel = binder.AlbedoArray.GetPixels32(1, 0)[1000];
                Assert.That(redPixel.r, Is.GreaterThan(250));
                Assert.That(redPixel.b, Is.LessThan(5));
                Assert.That(bluePixel.b, Is.GreaterThan(250), "RGBAHalf source converted");
                Assert.That(bluePixel.r, Is.LessThan(5));

                Assert.That(binder.GetParam(a, 0).a, Is.EqualTo(0f), "Red albedo slice");
                Assert.That(binder.GetParam(a, 1).b, Is.EqualTo(0f), "Normal slice");
                Assert.That(binder.GetParam(a, 1).a, Is.EqualTo(-1f), "No mask");
                Assert.That(binder.GetParam(b, 2).a, Is.EqualTo(1f), "Top uses the blue slice");
                Assert.That(binder.GetParam(b, 3).r, Is.EqualTo(1f / 8f).Within(1e-6f), "Top scale");
                Color top = binder.GetParam(b, 4);
                Assert.That(top.b, Is.EqualTo(1f), "Has top surface");
                Assert.That(top.r, Is.LessThan(top.g));
                Assert.That(top.g, Is.EqualTo(Mathf.Cos(32f * Mathf.Deg2Rad)).Within(1e-4f), "Default 40 deg - 8 deg softness");
            }
        }

        [Test]
        public void BinderRebuildsOnlyWhatChanged()
        {
            MaterialPalette palette = DefaultPalette();
            palette.TextureSize = PaletteTextureSize.Size256;
            using (var binder = new PaletteBinder(palette))
            {
                int paramsBuilds = binder.ParamsBuildCount;
                int arrayBuilds = binder.ArrayBuildCount;
                Assert.That(binder.Sync(palette, MaterialBlendMode.Blended), Is.False);
                Assert.That(binder.ParamsBuildCount, Is.EqualTo(paramsBuilds));

                // Colour change: parameters only, immediately.
                palette[1].Side.Tint = Color.red;
                palette.MarkChanged();
                Assert.That(binder.Sync(palette, MaterialBlendMode.Blended), Is.True);
                Assert.That(binder.ParamsBuildCount, Is.EqualTo(paramsBuilds + 1));
                Assert.That(binder.ArrayBuildCount, Is.EqualTo(arrayBuilds));
                Assert.That(binder.ParamsTexture.GetPixel(1, 0).r, Is.EqualTo(1f).Within(1e-4f));

                // Texture swap: arrays too.
                palette[1].Type = PaletteEntryType.Textured;
                palette[1].Side.Albedo = SolidTexture(16, 16, TextureFormat.RGBA32, Color.green);
                palette.MarkChanged();
                binder.Sync(palette, MaterialBlendMode.Blended);
                Assert.That(binder.ArrayBuildCount, Is.EqualTo(arrayBuilds + 1));
                Assert.That(binder.GetParam(1, 0).a, Is.EqualTo(0f));
            }
        }

        [Test]
        public void BlendModeSwitchesWithoutRebuildOrKeywords()
        {
            var material = Track(new Material(WorldResources.Load().TerrainShader));
            using (var binder = new PaletteBinder())
            {
                int paramsBuilds = binder.ParamsBuildCount;
                int arrayBuilds = binder.ArrayBuildCount;
                binder.Sync(null, MaterialBlendMode.HardEdged);
                Assert.That(Shader.GetGlobalFloat(PaletteBinder.BlendModeName), Is.EqualTo(1f));
                binder.Sync(null, MaterialBlendMode.Blended);
                Assert.That(Shader.GetGlobalFloat(PaletteBinder.BlendModeName), Is.EqualTo(0f));
                Assert.That(binder.ParamsBuildCount, Is.EqualTo(paramsBuilds));
                Assert.That(binder.ArrayBuildCount, Is.EqualTo(arrayBuilds));
                Assert.That(material.shaderKeywords, Is.Empty);
            }
        }

        // ---- Vertex materials ----------------------------------------------------------------------------------------

        private static uint Bits(uint a, uint b, uint blend, uint tint = 0) => a | (b << 8) | (blend << 16) | (tint << 24);

        [Test]
        public void CanonicalMaterialsCompareEqualWhenTheyLookEqual()
        {
            Assert.That(VertexMaterials.Canonical(Bits(1, 2, 0)), Is.EqualTo(Bits(1, 1, 0)));
            Assert.That(VertexMaterials.Canonical(Bits(1, 2, 255)), Is.EqualTo(Bits(2, 2, 0)));
            Assert.That(VertexMaterials.Canonical(Bits(3, 3, 90, 7)), Is.EqualTo(Bits(3, 3, 0, 7)));
            Assert.That(VertexMaterials.Canonical(Bits(1, 2, 100, 9)), Is.EqualTo(Bits(1, 2, 100, 9)));
            Assert.That(VertexMaterials.SameSurface(Bits(1, 1, 0, 5), Bits(1, 1, 0, 9)), Is.True, "Tint is not a seam");
        }

        [Test]
        public void MergeKeepsTheTwoStrongestMaterialsAndFlagsTheDominantOne()
        {
            // Grass, grass, rock: grass dominates.
            uint a = Bits(1, 1, 0, 3), b = Bits(1, 1, 0), c = Bits(2, 2, 0);
            VertexMaterials.MergeTriangle(ref a, ref b, ref c);
            Assert.That(a & 0xFF, Is.EqualTo(1u | VertexMaterials.DominantFlag));
            Assert.That(a, Is.EqualTo(Bits(1 | VertexMaterials.DominantFlag, 2, 0, 3)), "Tint kept");
            Assert.That(b, Is.EqualTo(Bits(1 | VertexMaterials.DominantFlag, 2, 0)));
            Assert.That(c, Is.EqualTo(Bits(1 | VertexMaterials.DominantFlag, 2, 255)));

            // Three materials: sand (weakest) is dropped; a sand corner shows the dominant material.
            a = Bits(2, 2, 0);
            b = Bits(1, 2, 128);
            c = Bits(4, 4, 0);
            VertexMaterials.MergeTriangle(ref a, ref b, ref c);
            Assert.That(a & 0x7F, Is.EqualTo(2u), "Rock has 255 + 128");
            Assert.That((a >> 8) & 0xFF, Is.EqualTo(4u), "Sand (255) beats grass (127)");
            Assert.That((b >> 16) & 0xFF, Is.EqualTo(0u), "Corner b: rock only of the pair");
            Assert.That((c >> 16) & 0xFF, Is.EqualTo(255u));
        }

        [Test]
        public void MaterialSeamTrianglesHaveConstantMaterialsAndStayWatertight()
        {
            using (var scope = new NativeScope("Seams"))
            {
                // A wavy surface: grass on one side of x = 10, rock on the other, a blended strip and a tint patch.
                var field = new TerrainField(scope, 1f);
                for (int z = -2; z < 22; z++)
                {
                    for (int y = -2; y < 14; y++)
                    {
                        for (int x = -2; x < 22; x++)
                        {
                            float d = y - (5.3f + math.sin(x * 0.4f) * 2f);
                            byte matA = (byte)(x < 10 ? 1 : 2);
                            byte blend = (byte)(x == 10 ? 128 : 0);
                            byte tint = (byte)(z > 15 ? TintCode.Encode(3, -2) : 0);
                            short q = Voxel.Quantize(d);
                            field.SetVoxel(new int3(x, y, z), new Voxel(q, matA, 4, blend, tint));
                        }
                    }
                }

                field.CommitEdits();
                MeshBuildResult mesh = SurfaceNetsMesher.Build(field.Snapshot, new int3(0, 0, 0), new int3(1, 1, 1), MeshSettings.Default, Allocator.TempJob);
                try
                {
                    NativeArray<uint> indices = mesh.Indices.AsArray();
                    int seamTriangles = 0;
                    int hardRock = 0;
                    for (int t = 0; t < indices.Length; t += 3)
                    {
                        uint ma = mesh.Vertices[(int)indices[t]].Materials;
                        uint mb = mesh.Vertices[(int)indices[t + 1]].Materials;
                        uint mc = mesh.Vertices[(int)indices[t + 2]].Materials;
                        Assert.That(ma & 0xFFFF, Is.EqualTo(mb & 0xFFFF), "Material indices constant across a triangle");
                        Assert.That(mb & 0xFFFF, Is.EqualTo(mc & 0xFFFF));
                        if ((ma & VertexMaterials.DominantFlag) != 0)
                        {
                            seamTriangles++;
                            hardRock += (ma & 0x7F) == 2 ? 1 : 0;
                        }
                        else
                        {
                            Assert.That(VertexMaterials.SameSurface(ma, mb) && VertexMaterials.SameSurface(mb, mc), Is.True, "Shared triangles agree");
                        }
                    }

                    Assert.That(seamTriangles, Is.GreaterThan(0));
                    Assert.That(hardRock, Is.GreaterThan(0).And.LessThan(seamTriangles), "Both materials dominate some seam triangles");
                    Assert.That(seamTriangles, Is.LessThan(mesh.TriangleCount / 4), "Only seam triangles are split");
                }
                finally
                {
                    mesh.Dispose();
                }

                TestFields.AssertWatertight(field);
                field.Dispose();
                scope.AssertNoLeaks();
            }
        }

        [Test]
        public void SingleMaterialMeshHasNoSeams()
        {
            using (var scope = new NativeScope("NoSeams"))
            {
                var field = new TerrainField(scope, 1f);
                var sphere = new SphereFieldSource { Center = new float3(0.3f, 0.2f, 0.1f), Radius = 6f, Material = 2 };
                IntAabb bounds = sphere.BrickBounds(1f, field.BrickSize);
                FieldGenerator.Generate(field, sphere, bounds);
                MeshBuildResult mesh = SurfaceNetsMesher.Build(field.Snapshot, bounds.Min, bounds.Max, MeshSettings.Default, Allocator.TempJob);
                try
                {
                    int[] weld = TestFields.Weld(mesh);
                    for (int i = 0; i < weld.Length; i++)
                    {
                        Assert.That(weld[i], Is.EqualTo(i), "No duplicated vertices");
                    }
                }
                finally
                {
                    mesh.Dispose();
                }

                field.Dispose();
            }
        }
    }
}
