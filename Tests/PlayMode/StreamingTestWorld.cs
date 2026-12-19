using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// A synthetic world baked into a temporary chunk archive with the runtime baker (PlayMode tests cannot use the
    /// editor's <c>WorldBaker</c>). The rectangle spans <c>-halfSize..halfSize</c> metres in X and Z.
    /// </summary>
    internal sealed class StreamingTestWorld : IDisposable
    {
        private StreamingTestWorld(string folder, WorldAsset asset, string archivePath, ChunkGrid grid, int blobs, float2 halfSize)
        {
            Folder = folder;
            Asset = asset;
            ArchivePath = archivePath;
            Grid = grid;
            BlobCount = blobs;
            HalfSize = halfSize;
        }

        public string Folder { get; }

        public WorldAsset Asset { get; }

        public string ArchivePath { get; }

        public ChunkGrid Grid { get; }

        public int BlobCount { get; }

        public float2 HalfSize { get; }

        /// <summary>
        /// Generates hills (up to <paramref name="hills"/> m) over the rectangle, applies <paramref name="edit"/> (carving,
        /// painting) and bakes them with <paramref name="lodLevels"/> terrain LODs (T-19). <paramref name="centerTiles"/>
        /// moves the rectangle by whole 128 m tiles (T-43: a world 20 km from the origin).
        /// </summary>
        public static StreamingTestWorld Create(float2 halfSize, float chunkSize = 64f, float hills = 40f, int caves = 0,
            Action<TerrainField, NativeScope> edit = null, int lodLevels = 1, float hillWavelength = 0f, int farTileChunks = 0, float voxelSize = 1f,
            int brickCapacity = 1 << 16, int2 centerTiles = default)
        {
            string folder = Path.Combine(Path.GetTempPath(), "LPW_T17_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var asset = ScriptableObject.CreateInstance<WorldAsset>();
            asset.name = "StreamingTest";
            var grid = new ChunkGrid(voxelSize, FieldConstants.BrickShift, chunkSize);
            int blobs = 0;
            using (var scope = new NativeScope("StreamingTestWorld"))
            {
                SyntheticTerrainSource source = SyntheticTerrainSource.Create(17u, math.cmax(halfSize), caves, Allocator.Persistent);
                source.SolidGround = true;
                source.GroundY = -8f;
                source.HillAmplitude = hills;
                if (hillWavelength > 0f)
                {
                    source.HillWavelength = hillWavelength;
                }

                var field = new TerrainField(scope, voxelSize, FieldConstants.BrickShift, brickCapacity, source.GroundBrickY(voxelSize, FieldConstants.BrickSize),
                    SyntheticTerrainSource.RockMaterial);
                int tileBricks = 16;
                float brickWorld = FieldConstants.BrickSize * voxelSize;
                int2 tileMax = (int2)math.ceil(halfSize / (tileBricks * brickWorld));
                TileExtent extent = TileExtent.Create(tileBricks, Allocator.Persistent, 1024);
                var blobBytes = new Dictionary<(ChunkCoord, int), byte[]>();
                var entries = new List<ChunkArchiveEntry>();
                try
                {
                    IntAabb all = source.BrickBounds(voxelSize, field.BrickSize);
                    int2 brickHalf = (int2)math.ceil(halfSize / brickWorld);
                    int3 shift = new int3(centerTiles.x * tileBricks, 0, centerTiles.y * tileBricks); // T-43: worlds far from the origin
                    var bounds = new IntAabb(new int3(-brickHalf.x - 1, all.Min.y, -brickHalf.y - 1) + shift, new int3(brickHalf.x, all.Max.y, brickHalf.y) + shift);
                    FieldGenerator.Generate(field, source, bounds);
                    if (edit != null)
                    {
                        edit(field, scope);
                        field.CommitEdits();
                    }
                    for (int z = -tileMax.y; z < tileMax.y; z++)
                    {
                        for (int x = -tileMax.x; x < tileMax.x; x++)
                        {
                            extent.Tiles.Add(new int2(x, z) + centerTiles);
                        }
                    }

                    for (int lod = 0; lod < lodLevels; lod++)
                    {
                        int layer = BakeLayers.TerrainLod(lod);
                        using (var baker = new TerrainChunkBaker(TerrainBakeSettings.Create(grid, 0.5f, 5u, lod), 8))
                        {
                            baker.BakeAll(field, extent, (chunk, blob, stats) =>
                            {
                                var key = new ChunkCoord(chunk);
                                blobBytes[(key, layer)] = blob.ToArray();
                                entries.Add(new ChunkArchiveEntry { Chunk = key, Layer = layer, Length = blob.Length, RawLength = stats.RawBytes });
                            });
                        }

                        if (lod == 0)
                        {
                            blobs = entries.Count;
                        }
                    }

                    // The coarse surface lookup (T-33).
                    CoarseChunkBaker.BakeAll(field, grid, extent, CoarseChunkBaker.DefaultCellSize, (chunk, blob, stats) =>
                    {
                        var key = new ChunkCoord(chunk);
                        blobBytes[(key, BakeLayers.Coarse)] = blob.ToArray();
                        entries.Add(new ChunkArchiveEntry { Chunk = key, Layer = BakeLayers.Coarse, Length = blob.Length, RawLength = stats.RawBytes });
                    });

                    if (farTileChunks > 0)
                    {
                        int layer = BakeLayers.FarTerrain(farTileChunks);
                        using (var baker = new FarTileBaker(FarTileSettings.Create(grid, farTileChunks), 8))
                        {
                            baker.BakeAll(field, extent, (tile, blob, stats) =>
                            {
                                var key = new ChunkCoord(tile);
                                blobBytes[(key, layer)] = blob.ToArray();
                                entries.Add(new ChunkArchiveEntry { Chunk = key, Layer = layer, Length = blob.Length, RawLength = stats.RawBytes });
                            });
                        }
                    }
                }
                finally
                {
                    extent.Dispose();
                    field.Dispose();
                    source.Dispose();
                }

                string path = Path.Combine(folder, ArchivePaths.ArchiveFileName);
                ChunkArchive.Write(path, grid, entries, e => blobBytes[(e.Chunk, e.Layer)]);
                return new StreamingTestWorld(folder, asset, path, grid, blobs, halfSize);
            }
        }

        public void Dispose()
        {
            UnityEngine.Object.Destroy(Asset);
            try
            {
                Directory.Delete(Folder, true);
            }
            catch (IOException)
            {
                // A world still holding the file; the OS temp folder is cleaned eventually.
            }
        }
    }
}
