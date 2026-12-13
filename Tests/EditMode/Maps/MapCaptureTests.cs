using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Maps;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Materials;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-36: map capture positions, tile stitching, styles, contour lines and the written assets.</summary>
    public class MapCaptureTests
    {
        private const float Ground = 0.3f;
        private static readonly float2[] PillarCentres = { new float2(30f, 40f), new float2(-60f, 10f), new float2(-20f, -70f) };
        private NativeScope _scope;
        private TerrainField _field;
        private MaterialPalette _palette;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("T36Test");
            _palette = MaterialPalette.CreateDefault();
            _field = TestFields.FromSdf(_scope, Sdf, new int3(-104, -9, -104), new int3(104, 40, 104), -1, 1);

            // Pillars use material 2.
            for (int z = -100; z < 100; z++)
            {
                for (int x = -100; x < 100; x++)
                {
                    if (!InPillar(x, z))
                    {
                        continue;
                    }

                    for (int y = -9; y < 40; y++)
                    {
                        Voxel v = _field.GetVoxel(new int3(x, y, z));
                        if (v.DistanceVoxels < 0f)
                        {
                            v.MatA = 2;
                            v.MatB = 2;
                            _field.SetVoxel(new int3(x, y, z), v);
                        }
                    }
                }
            }

            _field.CommitEdits();
        }

        [TearDown]
        public void TearDown()
        {
            _field.Dispose();
            Object.DestroyImmediate(_palette);
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak: " + _scope.Report());
            _scope.Dispose();
        }

        private static bool InPillar(float x, float z)
        {
            foreach (float2 c in PillarCentres)
            {
                if (math.abs(x - c.x) <= 4f && math.abs(z - c.y) <= 4f)
                {
                    return true;
                }
            }

            return false;
        }

        private static float Sdf(float3 p)
        {
            float best = p.y - Ground;
            foreach (float2 c in PillarCentres)
            {
                float3 q = math.abs(p - new float3(c.x, 10f, c.y)) - new float3(3f, 10f, 3f);
                float box = math.length(math.max(q, 0f)) + math.min(math.max(q.x, math.max(q.y, q.z)), 0f);
                best = math.min(best, box);
            }

            return best;
        }

        private static MapCaptureSettings Settings(float ppm, int tile, params MapStyle[] styles)
        {
            return new MapCaptureSettings
            {
                WorldMin = new Vector2(-100f, -100f),
                WorldSize = new Vector2(200f, 200f),
                PixelsPerMetre = ppm,
                TilePixels = tile,
                Styles = new List<MapStyle>(styles),
            };
        }

        private static Color32[] Assemble(MapCaptureResult r, int layer)
        {
            MapAsset g = r.Geometry;
            var full = new Color32[g.PixelWidth * g.PixelHeight];
            for (int ty = 0; ty < g.TilesY; ty++)
            {
                for (int tx = 0; tx < g.TilesX; tx++)
                {
                    Color32[] tile = r.Layers[layer][ty * g.TilesX + tx];
                    for (int y = 0; y < g.TilePixels; y++)
                    {
                        for (int x = 0; x < g.TilePixels; x++)
                        {
                            int gx = tx * g.TilePixels + x, gy = ty * g.TilePixels + y;
                            if (gx < g.PixelWidth && gy < g.PixelHeight)
                            {
                                full[gy * g.PixelWidth + gx] = tile[y * g.TilePixels + x];
                            }
                        }
                    }
                }
            }

            return full;
        }

        [TestCase(1f)]
        [TestCase(2f)]
        public void PillarsAppearWithinOnePixelOfTheirMapPosition(float ppm)
        {
            using (MapCaptureResult r = MapCapture.Render(_field, default, _palette, Settings(ppm, 128, MapStyle.MaterialColours)))
            {
                Color32[] image = Assemble(r, 0);
                Color32 pillarColour = (Color32)_palette[2].Side.Tint.gamma;
                MapAsset g = r.Geometry;
                foreach (float2 c in PillarCentres)
                {
                    // The pillar's pixels in a window around the expected position, by their material colour.
                    float2 expected = g.WorldToPixel(new float3(c.x, 0f, c.y));
                    double sx = 0, sy = 0;
                    int n = 0;
                    for (int y = (int)expected.y - 12; y <= (int)expected.y + 12; y++)
                    {
                        for (int x = (int)expected.x - 12; x <= (int)expected.x + 12; x++)
                        {
                            Color32 px = image[y * g.PixelWidth + x];
                            if (Mathf.Abs(px.r - pillarColour.r) < 40 && Mathf.Abs(px.g - pillarColour.g) < 40 && Mathf.Abs(px.b - pillarColour.b) < 40 && px.a == 255
                                && Vector3.Distance(new Vector3(px.r, px.g, px.b), new Vector3(((Color32)_palette[1].Side.Tint.gamma).r, ((Color32)_palette[1].Side.Tint.gamma).g, ((Color32)_palette[1].Side.Tint.gamma).b)) > 0f)
                            {
                                sx += x + 0.5;
                                sy += y + 0.5;
                                n++;
                            }
                        }
                    }

                    Assert.That(n, Is.GreaterThan(30 * ppm * ppm), "pillar pixels found at " + c);
                    float dx = (float)(sx / n) - expected.x, dy = (float)(sy / n) - expected.y;
                    Debug.Log($"T-36 pillar {c} at {ppm} px/m: centroid offset ({dx:0.00}, {dy:0.00}) px, {n} px");
                    Assert.That(Mathf.Abs(dx), Is.LessThanOrEqualTo(1f), "x within one pixel");
                    Assert.That(Mathf.Abs(dy), Is.LessThanOrEqualTo(1f), "y within one pixel");
                }
            }
        }

        [Test]
        public void TilesStitchSeamlesslyAndStylesDiffer()
        {
            using (MapCaptureResult one = MapCapture.Render(_field, default, _palette, Settings(1f, 256, MapStyle.Shaded, MapStyle.MaterialColours, MapStyle.Flat)))
            using (MapCaptureResult many = MapCapture.Render(_field, default, _palette, Settings(1f, 48, MapStyle.Shaded, MapStyle.MaterialColours, MapStyle.Flat)))
            {
                Assert.That(one.Geometry.TilesX, Is.EqualTo(1));
                Assert.That(many.Geometry.TilesX, Is.EqualTo(5), "200 px in 48 px tiles");
                for (int layer = 0; layer < 3; layer++)
                {
                    Color32[] a = Assemble(one, layer), b = Assemble(many, layer);
                    Assert.That(a.Length, Is.EqualTo(b.Length));
                    int different = 0;
                    for (int i = 0; i < a.Length; i++)
                    {
                        different += a[i].Equals(b[i]) ? 0 : 1;
                    }

                    Assert.That(different, Is.Zero, "layer " + layer + ": tiles join exactly where one big tile would have");
                }

                Color32[] shaded = Assemble(one, 0), material = Assemble(one, 1), flat = Assemble(one, 2);
                int p = 100 * 200 + 100;
                Assert.That(shaded[p].Equals(material[p]), Is.False, "shaded and material styles differ");
                Assert.That(flat[p].Equals(flat[100 * 200 + 20]), Is.True, "flat ground is one colour");
                Assert.That(one.Geometry.MaxHeight, Is.EqualTo(20f).Within(0.6f), "height range comes from the terrain");
                Assert.That(one.Geometry.MinHeight, Is.EqualTo(Ground).Within(0.6f));
            }
        }

        [Test]
        public void ContourLinesAreDrawnWhereTheHeightCrossesAnInterval()
        {
            MapCaptureSettings s = Settings(1f, 256, MapStyle.Flat);
            s.ContourInterval = 5f;
            s.ContourColor = new Color32(255, 0, 0, 255);
            using (MapCaptureResult r = MapCapture.Render(_field, default, _palette, s))
            {
                Color32[] image = Assemble(r, 0);
                int lines = 0;
                foreach (Color32 c in image)
                {
                    lines += c.r == 255 && c.g == 0 ? 1 : 0;
                }

                // Flat ground at 0.3 m is not on a 5 m line; the pillar tops at 20 m are, and so are their sides' edges.
                Assert.That(lines, Is.GreaterThan(0), "lines on the pillars");
                Assert.That(lines, Is.LessThan(image.Length / 10), "and not everywhere");
            }
        }

        [Test]
        public void ACustomMaterialStylesTheCapture()
        {
            Shader copy = Shader.Find("Hidden/BlitCopy");
            Assume.That(copy, Is.Not.Null);
            var material = new Material(copy);
            try
            {
                MapCaptureSettings s = Settings(1f, 256, MapStyle.Custom, MapStyle.MaterialColours);
                s.CustomMaterial = material;
                using (MapCaptureResult r = MapCapture.Render(_field, default, _palette, s))
                {
                    Color32[] custom = r.Layers[0][0];
                    Color32 groundColour = (Color32)_palette[1].Side.Tint.gamma;
                    Assert.That(Mathf.Abs(custom[10 * 256 + 10].g - groundColour.g), Is.LessThanOrEqualTo(3), "the material saw the palette colours");
                }
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void CaptureWritesTiledTexturesWithMipsAndAMapAsset()
        {
            const string Folder = "Assets/LPW_T36_Test";
            AssetDatabase.DeleteAsset(Folder);
            AssetDatabase.CreateFolder("Assets", "LPW_T36_Test");
            try
            {
                MapAsset map = MapCapture.CaptureToAssets(_field, default, _palette, Settings(1f, 128, MapStyle.Shaded, MapStyle.Flat), Folder, "TestMap", "guid-1");
                Assert.That(map, Is.Not.Null);
                Assert.That(map.TilesX, Is.EqualTo(2));
                Assert.That(map.TilesY, Is.EqualTo(2));
                Assert.That(map.Layers.Count, Is.EqualTo(2));
                Assert.That(map.GetLayer(MapStyle.Flat), Is.Not.Null);
                Texture2D tile = map.GetTile(map.GetLayer(MapStyle.Shaded), 1, 1);
                Assert.That(tile, Is.Not.Null);
                Assert.That(tile.width, Is.EqualTo(128));
                Assert.That(tile.mipmapCount, Is.GreaterThan(1), "mip chain");
                Assert.That(tile.wrapMode, Is.EqualTo(TextureWrapMode.Clamp));
                Assert.That(map.GetTile(map.GetLayer(MapStyle.Shaded), 2, 0), Is.Null, "outside the grid");
                Assert.That(map.WorldGuid, Is.EqualTo("guid-1"));

                // Round trip of the transform.
                float2 pix = map.WorldToPixel(new float3(30f, 0f, 40f));
                Assert.That(pix.x, Is.EqualTo(130f).Within(1e-3f));
                float3 w = new float3(map.PixelToWorld(pix).x, 0f, map.PixelToWorld(pix).y);
                Assert.That(w.x, Is.EqualTo(30f).Within(1e-3f));
                Assert.That(map.WorldToMap(new float3(-100f, 0f, -100f)).x, Is.EqualTo(0f).Within(1e-5f));
                Assert.That(map.MapToWorld(new float2(1f, 1f)).y, Is.EqualTo(100f).Within(1e-3f));
            }
            finally
            {
                AssetDatabase.DeleteAsset(Folder);
            }
        }

        [Test]
        public void WholeWorldFollowsTheExtent()
        {
            using (TileExtent extent = TileExtent.Create(8, Unity.Collections.Allocator.Temp))
            {
                extent.Tiles.Add(new int2(-1, -1));
                extent.Tiles.Add(new int2(0, 0));
                Rect rect = MapCapture.WholeWorld(_field, extent);
                float tile = 8 * _field.BrickSize * _field.VoxelSize;
                Assert.That(rect.xMin, Is.EqualTo(-tile));
                Assert.That(rect.width, Is.EqualTo(2f * tile));
            }
        }
    }
}
