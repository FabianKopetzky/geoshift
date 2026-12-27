using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Materials;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Editor.Maps
{
    /// <summary>What to capture and how (MM-01).</summary>
    public sealed class MapCaptureSettings
    {
        /// <summary>South-west corner of the captured rectangle in world (x, z) metres.</summary>
        public Vector2 WorldMin;

        /// <summary>Size of the captured rectangle in metres.</summary>
        public Vector2 WorldSize = new Vector2(1000f, 1000f);

        /// <summary>Resolution in pixels per metre.</summary>
        public float PixelsPerMetre = 1f;

        /// <summary>Edge of a tile in pixels (16 to 4096).</summary>
        public int TilePixels = 1024;

        /// <summary>Styles to capture, one layer each.</summary>
        public List<MapStyle> Styles = new List<MapStyle> { MapStyle.Shaded };

        /// <summary>Contour line spacing in metres; 0 draws none.</summary>
        public float ContourInterval;

        /// <summary>Material of the <see cref="MapStyle.Custom"/> style. It receives <c>_LPW_Color</c> (material colours),
        /// <c>_LPW_Data</c> (RGB the surface normal, A the height as 0 to 1 over <c>_LPW_HeightRange</c>) and
        /// <c>_LPW_HeightRange</c> (min, max in metres).</summary>
        public Material CustomMaterial;

        /// <summary>Compass angle the light comes from, degrees clockwise from north.</summary>
        public float LightAzimuth = 315f;

        /// <summary>Light height above the horizon in degrees.</summary>
        public float LightElevation = 45f;

        /// <summary>Colour at the lowest terrain (<see cref="MapStyle.Shaded"/>).</summary>
        public Color32 LowColor = new Color32(70, 120, 90, 255);

        /// <summary>Colour at mid height.</summary>
        public Color32 MidColor = new Color32(170, 160, 110, 255);

        /// <summary>Colour at the highest terrain.</summary>
        public Color32 HighColor = new Color32(240, 240, 240, 255);

        /// <summary>Colour of <see cref="MapStyle.Flat"/>.</summary>
        public Color32 FlatColor = new Color32(205, 200, 185, 255);

        /// <summary>Colour of the contour lines.</summary>
        public Color32 ContourColor = new Color32(60, 40, 20, 255);
    }

    /// <summary>The geometry and pixels of a capture before it is written to assets.</summary>
    public sealed class MapCaptureResult : IDisposable
    {
        /// <summary>The layout (geometry only, no textures yet).</summary>
        public MapAsset Geometry;

        /// <summary>Per layer, per tile (row by row from the south edge), the pixels of the tile, bottom row first.</summary>
        public List<Color32[][]> Layers = new List<Color32[][]>();

        /// <summary>The styles of the layers.</summary>
        public List<MapStyle> Styles = new List<MapStyle>();

        /// <summary>Seconds the capture took.</summary>
        public double Seconds;

        /// <summary>Destroys the temporary geometry asset.</summary>
        public void Dispose()
        {
            if (Geometry != null)
            {
                UnityEngine.Object.DestroyImmediate(Geometry);
                Geometry = null;
            }
        }
    }

    /// <summary>
    /// Top-down map capture (MM-01, T-36). Instead of meshing and rendering with a camera, every pixel is a Burst ray cast
    /// straight down into the field (DECISIONS.md T36-1): exact pixel positions, no GPU, and deterministic tiles that stitch
    /// seamlessly because every pixel depends only on its own world position.
    /// </summary>
    public static class MapCapture
    {
        /// <summary>Largest tile edge in pixels.</summary>
        public const int MaxTilePixels = 4096;

        /// <summary>Rectangle of the whole world: the tile extent, or the field's bounds when there is none.</summary>
        public static Rect WholeWorld(TerrainField field, in TileExtent extent)
        {
            if (extent.IsCreated && extent.Tiles.Count() > 0)
            {
                float tileMetres = extent.TileBricks * field.BrickSize * field.VoxelSize;
                int2 lo = new int2(int.MaxValue), hi = new int2(int.MinValue);
                foreach (int2 t in extent.Tiles)
                {
                    lo = math.min(lo, t);
                    hi = math.max(hi, t);
                }

                return new Rect(lo.x * tileMetres, lo.y * tileMetres, (hi.x - lo.x + 1) * tileMetres, (hi.y - lo.y + 1) * tileMetres);
            }

            Aabb b = field.WorldBounds;
            return b.IsValid ? new Rect(b.Min.x, b.Min.z, b.Max.x - b.Min.x, b.Max.z - b.Min.z) : new Rect(0f, 0f, 64f, 64f);
        }

        /// <summary>
        /// Captures the field into pixels. <paramref name="palette"/> gives the material colours (null: grey).
        /// </summary>
        /// <param name="field">The terrain.</param>
        /// <param name="extent">The world's tile extent (columns outside it are air), or default.</param>
        /// <param name="palette">The palette for <see cref="MapStyle.MaterialColours"/>.</param>
        /// <param name="settings">What to capture.</param>
        public static MapCaptureResult Render(TerrainField field, in TileExtent extent, MaterialPalette palette, MapCaptureSettings settings)
        {
            if (field == null)
            {
                throw new ArgumentNullException(nameof(field));
            }

            if (settings == null || settings.Styles.Count == 0)
            {
                throw new ArgumentException("Choose at least one style.", nameof(settings));
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            int tilePx = Mathf.Clamp(settings.TilePixels, 16, MaxTilePixels);
            float ppm = Mathf.Max(0.01f, settings.PixelsPerMetre);
            var result = new MapCaptureResult { Geometry = ScriptableObject.CreateInstance<MapAsset>() };
            result.Geometry.name = "Map";

            Aabb bounds = field.WorldBounds;
            float topY = (bounds.IsValid ? bounds.Max.y : 0f) + 2f;
            var colours = new NativeArray<Color32>(256, Allocator.TempJob);
            for (int i = 0; i < 256; i++)
            {
                colours[i] = PaletteColour(palette, i);
            }

            NativeParallelHashSet<int2> noExtent = default;
            bool useExtent = extent.IsCreated;
            if (!useExtent)
            {
                noExtent = new NativeParallelHashSet<int2>(1, Allocator.TempJob);
            }

            try
            {
                float2 min = settings.WorldMin;
                float2 size = settings.WorldSize;
                float minH = 0f, maxH = 1f;
                PrescanHeights(field, extent, noExtent, useExtent, min, size, topY, out minH, out maxH);
                result.Geometry.SetGeometry(min, size, ppm, tilePx, minH, maxH);
                MapAsset geo = result.Geometry;
                int pxW = geo.PixelWidth, pxH = geo.PixelHeight;
                foreach (MapStyle s in settings.Styles)
                {
                    result.Styles.Add(s);
                    result.Layers.Add(new Color32[geo.TilesX * geo.TilesY][]);
                }

                int count = tilePx * tilePx;
                var heights = new NativeArray<float>(count, Allocator.TempJob);
                var normals = new NativeArray<float3>(count, Allocator.TempJob);
                var material = new NativeArray<byte>(count, Allocator.TempJob);
                var output = new NativeArray<Color32>(count, Allocator.TempJob);
                try
                {
                    for (int ty = 0; ty < geo.TilesY; ty++)
                    {
                        for (int tx = 0; tx < geo.TilesX; tx++)
                        {
                            var sample = new SampleJob
                            {
                                Snapshot = field.Snapshot,
                                DenseBricks = field.DenseBrickBounds,
                                ExtentTiles = useExtent ? extent.Tiles : noExtent,
                                ExtentTileBricks = useExtent ? extent.TileBricks : 1,
                                UseExtent = useExtent,
                                Origin = min,
                                PixelsPerMetre = ppm,
                                TileOrigin = new int2(tx * tilePx, ty * tilePx),
                                TilePixels = tilePx,
                                PixelsWide = pxW,
                                PixelsHigh = pxH,
                                TopY = topY,
                                Height = heights,
                                Normal = normals,
                                Material = material,
                            };
                            sample.Schedule(count, 256).Complete();

                            for (int li = 0; li < settings.Styles.Count; li++)
                            {
                                MapStyle style = settings.Styles[li];
                                if (style == MapStyle.Custom)
                                {
                                    result.Layers[li][ty * geo.TilesX + tx] = RenderCustom(settings, heights, normals, material, colours, tilePx, minH, maxH);
                                    continue;
                                }

                                new StyleJob
                                {
                                    Style = style,
                                    Height = heights,
                                    Normal = normals,
                                    Material = material,
                                    Palette = colours,
                                    Output = output,
                                    MinHeight = minH,
                                    MaxHeight = math.max(maxH, minH + 0.01f),
                                    Light = LightDirection(settings.LightAzimuth, settings.LightElevation),
                                    PixelMetres = 1f / ppm,
                                    ContourInterval = settings.ContourInterval,
                                    Low = settings.LowColor,
                                    Mid = settings.MidColor,
                                    High = settings.HighColor,
                                    Flat = settings.FlatColor,
                                    ContourColor = settings.ContourColor,
                                }.Schedule(count, 256).Complete();
                                result.Layers[li][ty * geo.TilesX + tx] = output.ToArray();
                            }
                        }
                    }
                }
                finally
                {
                    heights.Dispose();
                    normals.Dispose();
                    material.Dispose();
                    output.Dispose();
                }
            }
            finally
            {
                colours.Dispose();
                if (noExtent.IsCreated)
                {
                    noExtent.Dispose();
                }
            }

            result.Seconds = sw.Elapsed.TotalSeconds;
            return result;
        }

        /// <summary>
        /// Captures and writes the tile PNGs and the <see cref="MapAsset"/> into <paramref name="folder"/> (an
        /// "Assets/..." path), with mip chains and import settings for a map: sRGB, clamped, bilinear, up to 4096 px.
        /// </summary>
        public static MapAsset CaptureToAssets(TerrainField field, in TileExtent extent, MaterialPalette palette, MapCaptureSettings settings, string folder, string name,
            string worldGuid = "")
        {
            using (MapCaptureResult result = Render(field, extent, palette, settings))
            {
                return WriteAssets(result, folder, name, worldGuid);
            }
        }

        /// <summary>Writes a capture result to assets (see <see cref="CaptureToAssets"/>).</summary>
        public static MapAsset WriteAssets(MapCaptureResult result, string folder, string name, string worldGuid = "")
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string disk = Path.Combine(projectRoot, folder);
            Directory.CreateDirectory(disk);
            MapAsset geo = result.Geometry;
            int tilePx = geo.TilePixels;
            var layers = new List<MapLayer>();
            var paths = new List<string>();
            for (int li = 0; li < result.Layers.Count; li++)
            {
                var layer = new MapLayer { Style = result.Styles[li], Name = result.Styles[li].ToString(), Tiles = new Texture2D[geo.TilesX * geo.TilesY] };
                layers.Add(layer);
                for (int i = 0; i < layer.Tiles.Length; i++)
                {
                    var tex = new Texture2D(tilePx, tilePx, TextureFormat.RGBA32, false);
                    tex.SetPixels32(result.Layers[li][i]);
                    byte[] png = tex.EncodeToPNG();
                    UnityEngine.Object.DestroyImmediate(tex);
                    string assetPath = $"{folder}/{name}_{result.Styles[li]}_{i % geo.TilesX}_{i / geo.TilesX}.png";
                    File.WriteAllBytes(Path.Combine(projectRoot, assetPath), png);
                    paths.Add(assetPath);
                }
            }

            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (string p in paths)
                {
                    var importer = (TextureImporter)AssetImporter.GetAtPath(p);
                    importer.textureType = TextureImporterType.Default;
                    importer.sRGBTexture = true;
                    importer.alphaIsTransparency = true;
                    importer.mipmapEnabled = true;
                    importer.wrapMode = TextureWrapMode.Clamp;
                    importer.filterMode = FilterMode.Bilinear;
                    importer.npotScale = TextureImporterNPOTScale.None;
                    importer.isReadable = false;
                    importer.maxTextureSize = MaxTilePixels;
                    importer.textureCompression = TextureImporterCompression.Compressed;
                    importer.SaveAndReimport();
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            int k = 0;
            foreach (MapLayer layer in layers)
            {
                for (int i = 0; i < layer.Tiles.Length; i++)
                {
                    layer.Tiles[i] = AssetDatabase.LoadAssetAtPath<Texture2D>(paths[k++]);
                }
            }

            string assetFile = $"{folder}/{name}.asset";
            var existing = AssetDatabase.LoadAssetAtPath<MapAsset>(assetFile);
            MapAsset map = existing != null ? existing : ScriptableObject.CreateInstance<MapAsset>();
            map.SetGeometry(geo.WorldMin, geo.WorldSize, geo.PixelsPerMetre, geo.TilePixels, geo.MinHeight, geo.MaxHeight);
            map.SetLayers(layers);
            map.WorldGuid = worldGuid;
            if (existing == null)
            {
                AssetDatabase.CreateAsset(map, assetFile);
            }
            else
            {
                EditorUtility.SetDirty(map);
            }

            AssetDatabase.SaveAssets();
            return map;
        }

        private static Color32 PaletteColour(MaterialPalette palette, int index)
        {
            if (palette != null && index >= palette.Count && index < 8 && palette.Count > 0)
            {
                index = 0; // as the terrain shows it (PaletteBinder)
            }

            if (palette == null || index >= palette.Count)
            {
                return new Color32(128, 128, 128, 255);
            }

            PaletteEntry e = palette[index];
            PaletteSurface s = e.UseTopSurface && e.Top != null ? e.Top : e.Side;
            Color c = s != null ? s.Tint : Color.grey;
            return (Color32)c.gamma;
        }

        private static float3 LightDirection(float azimuthDegrees, float elevationDegrees)
        {
            float az = math.radians(azimuthDegrees), el = math.radians(elevationDegrees);
            return new float3(math.sin(az) * math.cos(el), math.sin(el), math.cos(az) * math.cos(el));
        }

        private static void PrescanHeights(TerrainField field, in TileExtent extent, NativeParallelHashSet<int2> noExtent, bool useExtent, float2 min, float2 size,
            float topY, out float minH, out float maxH)
        {
            const int Grid = 256;
            var heights = new NativeArray<float>(Grid * Grid, Allocator.TempJob);
            try
            {
                new HeightScanJob
                {
                    Snapshot = field.Snapshot,
                    DenseBricks = field.DenseBrickBounds,
                    ExtentTiles = useExtent ? extent.Tiles : noExtent,
                    ExtentTileBricks = useExtent ? extent.TileBricks : 1,
                    UseExtent = useExtent,
                    Min = min,
                    Step = size / Grid,
                    Grid = Grid,
                    TopY = topY,
                    Heights = heights,
                }.Schedule(Grid * Grid, 256).Complete();
                minH = float.MaxValue;
                maxH = float.MinValue;
                foreach (float h in heights)
                {
                    if (!float.IsNaN(h))
                    {
                        minH = math.min(minH, h);
                        maxH = math.max(maxH, h);
                    }
                }

                if (minH > maxH)
                {
                    minH = 0f;
                    maxH = 1f;
                }
            }
            finally
            {
                heights.Dispose();
            }
        }

        private static Color32[] RenderCustom(MapCaptureSettings settings, NativeArray<float> heights, NativeArray<float3> normals, NativeArray<byte> material,
            NativeArray<Color32> palette, int tilePx, float minH, float maxH)
        {
            if (settings.CustomMaterial == null)
            {
                throw new InvalidOperationException("The Custom style needs a material.");
            }

            int n = tilePx * tilePx;
            var colourPixels = new Color32[n];
            var dataPixels = new Color[n];
            float range = math.max(maxH - minH, 0.01f);
            for (int i = 0; i < n; i++)
            {
                bool has = !float.IsNaN(heights[i]);
                colourPixels[i] = has ? palette[material[i]] : new Color32(0, 0, 0, 0);
                float3 nm = normals[i];
                dataPixels[i] = has ? new Color(nm.x * 0.5f + 0.5f, nm.y * 0.5f + 0.5f, nm.z * 0.5f + 0.5f, math.saturate((heights[i] - minH) / range)) : new Color(0f, 0f, 0f, -1f);
            }

            var colourTex = new Texture2D(tilePx, tilePx, TextureFormat.RGBA32, false, false) { filterMode = FilterMode.Point };
            colourTex.SetPixels32(colourPixels);
            colourTex.Apply(false);
            var dataTex = new Texture2D(tilePx, tilePx, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point };
            dataTex.SetPixels(dataPixels);
            dataTex.Apply(false);
            var target = RenderTexture.GetTemporary(tilePx, tilePx, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            try
            {
                var m = new Material(settings.CustomMaterial);
                m.SetTexture("_LPW_Color", colourTex);
                m.SetTexture("_LPW_Data", dataTex);
                m.SetVector("_LPW_HeightRange", new Vector4(minH, maxH, 0f, 0f));
                Graphics.Blit(colourTex, target, m);
                UnityEngine.Object.DestroyImmediate(m);
                RenderTexture.active = target;
                var readback = new Texture2D(tilePx, tilePx, TextureFormat.RGBA32, false);
                readback.ReadPixels(new Rect(0, 0, tilePx, tilePx), 0, 0);
                Color32[] pixels = readback.GetPixels32();
                UnityEngine.Object.DestroyImmediate(readback);
                return pixels;
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(colourTex);
                UnityEngine.Object.DestroyImmediate(dataTex);
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct HeightScanJob : IJobParallelFor
        {
            public FieldSnapshot Snapshot;
            public IntAabb DenseBricks;
            [ReadOnly] public NativeParallelHashSet<int2> ExtentTiles;
            public int ExtentTileBricks;
            public bool UseExtent;
            public float2 Min;
            public float2 Step;
            public int Grid;
            public float TopY;
            [WriteOnly] public NativeArray<float> Heights;

            public void Execute(int index)
            {
                float2 xz = Min + (new float2(index % Grid, index / Grid) + 0.5f) * Step;
                bool hit = FieldRaycast.Cast(Snapshot, DenseBricks, ExtentTiles, ExtentTileBricks, UseExtent, new float3(xz.x, TopY, xz.y), new float3(0f, -1f, 0f), 1e6f, out FieldHit h);
                Heights[index] = hit ? h.Position.y : float.NaN;
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct SampleJob : IJobParallelFor
        {
            public FieldSnapshot Snapshot;
            public IntAabb DenseBricks;
            [ReadOnly] public NativeParallelHashSet<int2> ExtentTiles;
            public int ExtentTileBricks;
            public bool UseExtent;
            public float2 Origin;
            public float PixelsPerMetre;
            public int2 TileOrigin;
            public int TilePixels;
            public int PixelsWide;
            public int PixelsHigh;
            public float TopY;
            [WriteOnly] public NativeArray<float> Height;
            [WriteOnly] public NativeArray<float3> Normal;
            [WriteOnly] public NativeArray<byte> Material;

            public void Execute(int index)
            {
                int2 px = TileOrigin + new int2(index % TilePixels, index / TilePixels);
                Height[index] = float.NaN;
                Normal[index] = new float3(0f, 1f, 0f);
                Material[index] = 0;
                if (px.x >= PixelsWide || px.y >= PixelsHigh)
                {
                    return;
                }

                float2 xz = Origin + ((float2)px + 0.5f) / PixelsPerMetre;
                if (!FieldRaycast.Cast(Snapshot, DenseBricks, ExtentTiles, ExtentTileBricks, UseExtent, new float3(xz.x, TopY, xz.y), new float3(0f, -1f, 0f), 1e6f, out FieldHit hit))
                {
                    return;
                }

                Height[index] = hit.Position.y;
                Normal[index] = hit.Normal;
                var sampler = new FieldSampler(Snapshot);
                float3 inside = (hit.Position - hit.Normal * (0.5f * Snapshot.VoxelSize)) / Snapshot.VoxelSize;
                Voxel v = sampler.GetVoxel((int3)math.floor(inside));
                Material[index] = v.Blend > 127 ? v.MatB : v.MatA;
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct StyleJob : IJobParallelFor
        {
            public MapStyle Style;
            [ReadOnly] public NativeArray<float> Height;
            [ReadOnly] public NativeArray<float3> Normal;
            [ReadOnly] public NativeArray<byte> Material;
            [ReadOnly] public NativeArray<Color32> Palette;
            [WriteOnly] public NativeArray<Color32> Output;
            public float MinHeight;
            public float MaxHeight;
            public float3 Light;
            public float PixelMetres;
            public float ContourInterval;
            public Color32 Low, Mid, High, Flat, ContourColor;

            public void Execute(int index)
            {
                float h = Height[index];
                if (float.IsNaN(h))
                {
                    Output[index] = new Color32(0, 0, 0, 0);
                    return;
                }

                float3 n = Normal[index];
                float shade = math.saturate(math.dot(n, Light));
                float3 baseColour;
                float lit;
                if (Style == MapStyle.Shaded)
                {
                    float t = math.saturate((h - MinHeight) / (MaxHeight - MinHeight));
                    float3 lo = ToF(Low), mid = ToF(Mid), hi = ToF(High);
                    baseColour = t < 0.5f ? math.lerp(lo, mid, t * 2f) : math.lerp(mid, hi, t * 2f - 1f);
                    lit = 0.45f + 0.55f * shade / 0.7071f;
                }
                else if (Style == MapStyle.MaterialColours)
                {
                    baseColour = ToF(Palette[Material[index]]);
                    lit = 0.65f + 0.35f * shade / 0.7071f;
                }
                else
                {
                    baseColour = ToF(Flat);
                    lit = 1f;
                }

                float3 colour = baseColour * math.min(lit, 1.25f);
                if (ContourInterval > 0f)
                {
                    float f = h / ContourInterval;
                    float distance = math.min(math.frac(f), 1f - math.frac(f)) * ContourInterval;
                    float slope = math.sqrt(n.x * n.x + n.z * n.z) / math.max(n.y, 0.05f);
                    if (distance < 0.5f * PixelMetres * math.max(slope, 0.02f))
                    {
                        colour = ToF(ContourColor);
                    }
                }

                colour = math.saturate(colour);
                Output[index] = new Color32((byte)(colour.x * 255f + 0.5f), (byte)(colour.y * 255f + 0.5f), (byte)(colour.z * 255f + 0.5f), 255);
            }

            private static float3 ToF(Color32 c) => new float3(c.r, c.g, c.b) / 255f;
        }
    }
}
