using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Maps;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Materials;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Benchmarks
{
    /// <summary>
    /// T-36 benchmark (MM-01): a map capture of the synthetic 4 × 4 km world at 1 pixel per metre in 1024 px tiles, and the
    /// same with three styles. Writes <c>Docs/Benchmarks/T-36_MapCapture.md</c>.
    /// </summary>
    public static class MapCaptureBenchmark
    {
        private const float HalfExtent = 2000f;

        /// <summary>Runs the benchmark and writes the report.</summary>
#if !GEOSHIFT_PACKAGE
        [MenuItem("Window/Geoshift/Development/Run Map Capture Benchmark (T-36)")]
#endif
        public static void RunAndReport()
        {
            var ci = CultureInfo.InvariantCulture;
            var total = Stopwatch.StartNew();
            using (var scope = new NativeScope("MapCaptureBenchmark"))
            {
                SyntheticTerrainSource source = SyntheticTerrainSource.Create(20261213u, HalfExtent, 50, Allocator.Persistent);
                source.SolidGround = true;
                source.GroundY = -8f;
                var field = new TerrainField(scope, 1f, FieldConstants.BrickShift, 1 << 20, source.GroundBrickY(1f, FieldConstants.BrickSize), SyntheticTerrainSource.RockMaterial);
                MaterialPalette palette = MaterialPalette.CreateDefault();
                try
                {
                    FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                    double generate = total.Elapsed.TotalSeconds;
                    var settings = new MapCaptureSettings
                    {
                        WorldMin = new Vector2(-HalfExtent, -HalfExtent), WorldSize = new Vector2(2f * HalfExtent, 2f * HalfExtent), PixelsPerMetre = 1f, TilePixels = 1024,
                        Styles = new List<MapStyle> { MapStyle.Shaded }, ContourInterval = 25f,
                    };

                    var sw = Stopwatch.StartNew();
                    int tiles;
                    using (MapCaptureResult r = MapCapture.Render(field, default, palette, settings))
                    {
                        tiles = r.Geometry.TilesX * r.Geometry.TilesY;
                    }

                    double oneStyle = sw.Elapsed.TotalSeconds;
                    settings.Styles = new List<MapStyle> { MapStyle.Shaded, MapStyle.MaterialColours, MapStyle.Flat };
                    sw.Restart();
                    using (MapCaptureResult r = MapCapture.Render(field, default, palette, settings))
                    {
                        _ = r.Layers.Count;
                    }

                    double threeStyles = sw.Elapsed.TotalSeconds;

                    settings.Styles = new List<MapStyle> { MapStyle.Shaded };
                    const string Folder = "Assets/LPW_T36_Benchmark";
                    AssetDatabase.DeleteAsset(Folder);
                    AssetDatabase.CreateFolder("Assets", "LPW_T36_Benchmark");
                    sw.Restart();
                    MapAsset map = MapCapture.CaptureToAssets(field, default, palette, settings, Folder, "BenchMap");
                    double toAssets = sw.Elapsed.TotalSeconds;
                    int mips = map.Layers[0].Tiles[0].mipmapCount;
                    AssetDatabase.DeleteAsset(Folder);

                    var sb = new StringBuilder();
                    sb.AppendLine("# T-36 Benchmark: map capture");
                    sb.AppendLine();
                    sb.AppendLine("Synthetic 4 × 4 km world (noise hills up to 150 m, 50 caves), 1 m voxels, captured at 1 pixel per metre in 1024 px tiles " +
                                  "(4 × 4 = " + tiles + " tiles) with contour lines every 25 m.");
                    sb.AppendLine(string.Format(ci, "Field generated in {0:F1} s.", generate));
                    sb.AppendLine();
                    sb.AppendLine("Gate: a 4 × 4 km world captures at 1 pixel per metre in tiles in under 1 minute.");
                    sb.AppendLine();
                    sb.AppendLine("| Measurement | Value |");
                    sb.AppendLine("|---|---:|");
                    sb.AppendLine(string.Format(ci, "| Capture, one style (16 M rays and shading) | **{0:F2} s** |", oneStyle));
                    sb.AppendLine(string.Format(ci, "| Capture, three styles | {0:F2} s |", threeStyles));
                    sb.AppendLine(string.Format(ci, "| Capture, one style, written as PNG assets with import (mips: {1}) | {0:F1} s |", toAssets, mips));
                    sb.AppendLine();
                    sb.AppendLine(string.Format(ci, "Unity {0}, {1}, {2}.", Application.unityVersion, SystemInfo.processorType.Trim(), DateTime.Now.ToString("yyyy-MM-dd", ci)));
                    string folder = PackagePaths.BenchmarkFolder;
                    Directory.CreateDirectory(folder);
                    File.WriteAllText(folder + "/T-36_MapCapture.md", sb.ToString().Replace("\r\n", "\n"));
                    UnityEngine.Debug.Log("[Geoshift] Map capture benchmark: " + oneStyle.ToString("F2", ci) + " s one style, " + toAssets.ToString("F1", ci) + " s with assets");
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(palette);
                    field.Dispose();
                    source.Dispose();
                }
            }
        }

        /// <summary>Entry point for <c>-executeMethod</c>.</summary>
        public static void RunFromCommandLine() => RunAndReport();
    }
}
