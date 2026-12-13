using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Terrain.Fields;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-20: the distant terrain proxy bake (accuracy, archive layer, incremental rebake) and its draw call count.</summary>
    public class FarTerrainTests
    {
        private NativeScope _scope;
        private string _folder;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("T20Test");
            _folder = Path.Combine(Path.GetTempPath(), "LPW_T20_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void TearDown()
        {
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, true);
            }
        }

        /// <summary>Hills over the far tile (0, 0) at the default settings: 1 m voxels, 64 m chunks, 512 m tiles.</summary>
        private TerrainField CreateField(float wavelength, out TileExtent extent)
        {
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(16u, 600f, 0, Allocator.Persistent);
            source.SolidGround = true;
            source.GroundY = -8f;
            source.HillAmplitude = 30f;
            source.HillWavelength = wavelength;
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1 << 16, source.GroundBrickY(1f, FieldConstants.BrickSize),
                SyntheticTerrainSource.RockMaterial);
            try
            {
                IntAabb all = source.BrickBounds(1f, field.BrickSize);
                FieldGenerator.Generate(field, source, new IntAabb(new int3(-2, all.Min.y, -2), new int3(65, all.Max.y, 65)));
            }
            finally
            {
                source.Dispose();
            }

            extent = TileExtent.Create(16, Allocator.Persistent);
            for (int z = 0; z < 4; z++)
            {
                for (int x = 0; x < 4; x++)
                {
                    extent.Tiles.Add(new int2(x, z));
                }
            }

            return field;
        }

        private static unsafe List<float3> DecodeVertices(NativeArray<byte> packed, ChunkBakeStats stats, float3 origin, out int sections)
        {
            var raw = new NativeArray<byte>(stats.RawBytes + 8, Allocator.Temp);
            TerrainChunkMesh mesh = TerrainChunkMesh.Create(Allocator.Temp);
            var result = new List<float3>();
            try
            {
                int n = Lz4.Decompress((byte*)packed.GetUnsafeReadOnlyPtr(), packed.Length, (byte*)raw.GetUnsafePtr(), raw.Length);
                Assert.That(n, Is.EqualTo(stats.RawBytes));
                Assert.That(TerrainBlob.Decode((byte*)raw.GetUnsafePtr(), n, ref mesh), Is.True);
                sections = mesh.Sections.Length;
                for (int s = 0; s < mesh.Sections.Length; s++)
                {
                    TerrainSectionInfo info = mesh.Sections[s];
                    for (int i = 0; i < info.VertexCount; i++)
                    {
                        result.Add(origin + new float3(0f, info.SectionY, 0f) + mesh.Vertices[info.VertexStart + i].Position);
                    }
                }
            }
            finally
            {
                raw.Dispose();
                mesh.Dispose();
            }

            return result;
        }

        [Test]
        public void ProxyFollowsTheSurfaceAndStaysBelowItWithinTheDrop()
        {
            var grid = new ChunkGrid(1f, FieldConstants.BrickShift, 64f);
            const float drop = 4f; // FarTerrainLayer default: 4 voxels
            foreach (float wavelength in new[] { 600f, 150f })
            {
                TerrainField field = CreateField(wavelength, out TileExtent extent);
                try
                {
                    FarTileSettings settings = FarTileSettings.Create(grid);
                    Assert.That(settings.TileChunks, Is.EqualTo(8));
                    Assert.That(settings.Lod, Is.EqualTo(4), "cells of 16 voxels");
                    int proxyTriangles = 0;
                    var vertices = new List<float3>();
                    int tiles = 0;
                    using (var baker = new FarTileBaker(settings, 2))
                    {
                        baker.BakeAll(field, extent, (tile, blob, stats) =>
                        {
                            tiles++;
                            Assert.That(tile, Is.EqualTo(new int2(0, 0)));
                            vertices.AddRange(DecodeVertices(blob, stats, new float3(tile.x, 0f, tile.y) * settings.TileWorldSize, out int sections));
                            Assert.That(sections, Is.EqualTo(1), "one merged mesh per far tile");
                            proxyTriangles += stats.Triangles;
                        });
                    }

                    int lod0Triangles = 0;
                    using (var baker = new TerrainChunkBaker(TerrainBakeSettings.Create(grid, 0.5f, 5u, 0), 4))
                    {
                        baker.BakeAll(field, extent, (chunk, blob, stats) => lod0Triangles += stats.Triangles);
                    }

                    float above = float.MinValue;
                    float below = float.MaxValue;
                    double sum = 0;
                    int count = 0;
                    foreach (float3 v in vertices)
                    {
                        if (v.x < 1f || v.z < 1f || v.x > 511f || v.z > 511f)
                        {
                            continue;
                        }

                        float h = TestFields.Height(field, (int)math.floor(v.x), (int)math.floor(v.z), 80f);
                        above = math.max(above, v.y - h);
                        below = math.min(below, v.y - h);
                        sum += math.abs(v.y - h);
                        count++;
                    }

                    Debug.Log($"T-20 proxy, {wavelength} m hills: {tiles} tile, {proxyTriangles} triangles ({lod0Triangles} at LOD0, " +
                              $"{(float)lod0Triangles / proxyTriangles:0}×), height error {below:0.00} to +{above:0.00} m, mean {sum / count:0.00} m");
                    Assert.That(tiles, Is.EqualTo(1));
                    Assert.That(proxyTriangles, Is.LessThan(lod0Triangles / 100), "ultra-coarse");
                    Assert.That(above, Is.LessThan(drop), "lowered by the drop, the proxy stays below the real surface");
                    Assert.That(below, Is.GreaterThan(-16f), "within one proxy cell");
                }
                finally
                {
                    field.Dispose();
                    extent.Dispose();
                }
            }
        }

        [Test]
        public void LayerIdsCarryTheTileSize()
        {
            foreach (int size in new[] { 1, 2, 4, 8, 16, 32 })
            {
                int layer = BakeLayers.FarTerrain(size);
                Assert.That(BakeLayers.FarTileChunks(layer), Is.EqualTo(size));
                Assert.That(layer, Is.Not.EqualTo(BakeLayers.Terrain));
                for (int lod = 0; lod <= BakeLayers.MaxLod; lod++)
                {
                    Assert.That(layer, Is.Not.EqualTo(BakeLayers.TerrainLod(lod)));
                }
            }

            Assert.That(BakeLayers.FarTileChunks(BakeLayers.Terrain), Is.Zero);
            Assert.That(BakeLayers.FarTileChunks(BakeLayers.TerrainLod(3)), Is.Zero);
        }

        [Test]
        public void BakePipelineWritesFarTilesAndRebakesOnlyTheEditedOne()
        {
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(16u, 120f, 0, Allocator.Persistent);
            source.SolidGround = true;
            source.GroundY = -8f;
            source.HillAmplitude = 30f;
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1 << 14, source.GroundBrickY(1f, FieldConstants.BrickSize),
                SyntheticTerrainSource.RockMaterial);
            TileExtent extent = TileExtent.Create(16, Allocator.Persistent);
            try
            {
                FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                for (int z = -1; z <= 0; z++)
                {
                    for (int x = -1; x <= 0; x++)
                    {
                        extent.Tiles.Add(new int2(x, z));
                    }
                }

                // 64 m chunks over 256 m, far tiles of 2 × 2 chunks: 16 chunks and 4 far tiles.
                BakeContext Context() => new BakeContext
                {
                    Name = "Test", Field = field, Extent = extent, Grid = new ChunkGrid(1f, 3, 64f), Jitter = 0.5f, Seed = 77u, FarTileChunks = 2,
                };

                string cache = Path.Combine(_folder, "cache");
                BakeStatistics first;
                using (var baker = new WorldBaker(Context(), cache))
                {
                    first = baker.RunToCompletion();
                }

                ChunkArchive archive = ChunkArchive.Open(Path.Combine(cache, ArchivePaths.ArchiveFileName));
                int farLayer = BakeLayers.FarTerrain(2);
                var tiles = new List<int2>();
                foreach (ChunkArchiveEntry e in archive.Entries)
                {
                    if (e.Layer == farLayer)
                    {
                        tiles.Add(e.Chunk.Value);
                    }
                }

                Assert.That(tiles, Is.EquivalentTo(new[] { new int2(-1, -1), new int2(0, -1), new int2(-1, 0), new int2(0, 0) }));
                Assert.That(first.ArchiveEntries, Is.EqualTo(2 * 16 + 4), "terrain and coarse slots per chunk, plus far tiles");

                using (var baker = new WorldBaker(Context(), cache))
                {
                    Assert.That(baker.RunToCompletion().DirtyChunks, Is.Zero, "nothing changed");
                }

                // One brick inside chunk (0, 0) (brick 5, beyond the 5-brick read padding of the proxy toward tile (-1, *)):
                // that chunk and far tile (0, 0).
                var voxel = new int3(43, 0, 43);
                voxel.y = (int)math.floor(TestFields.Height(field, voxel.x, voxel.z));
                field.SetVoxel(voxel, Voxel.FromDistance(-0.9f, 3));
                field.CommitEdits();
                using (var baker = new WorldBaker(Context(), cache))
                {
                    Assert.That(baker.RunToCompletion().DirtyChunks, Is.EqualTo(3), "one chunk (terrain and coarse) and its far tile");
                }
            }
            finally
            {
                source.Dispose();
                field.Dispose();
                extent.Dispose();
            }
        }

        /// <summary>
        /// Draw groups of the default proxy (512 m tiles merged 2 × 2, 3 km far distance) a 60° 16:9 camera sees, looking
        /// toward the horizon in every direction; the loaded area (here 600 m) is assumed to hide nothing.
        /// </summary>
        [Test]
        public void HorizonViewCostsFewerThanThirtyDrawCalls()
        {
            const float far = 3000f;
            const float tile = 512f;
            int worstGroups = 0;
            int worstTiles = 0;
            var planes = new Plane[6];
            foreach (float pitch in new[] { 0f, 5f })
            {
                for (float yaw = 0f; yaw < 360f; yaw += 7.5f)
                {
                    foreach (float2 viewer in new[] { new float2(0f, 0f), new float2(256f, 256f), new float2(511f, 100f) })
                    {
                        Matrix4x4 view = Matrix4x4.TRS(new Vector3(viewer.x, 60f, viewer.y), Quaternion.Euler(pitch, yaw, 0f), Vector3.one).inverse;
                        view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * view;
                        Matrix4x4 projection = Matrix4x4.Perspective(60f, 16f / 9f, 0.3f, far + 500f);
                        GeometryUtility.CalculateFrustumPlanes(projection * view, planes);
                        worstGroups = math.max(worstGroups, Count(planes, viewer, far, tile * 2f));
                        worstTiles = math.max(worstTiles, Count(planes, viewer, far, tile));
                    }
                }
            }

            Debug.Log($"T-20 horizon at 3 km: at most {worstGroups} draw groups in view (2 × 2 tiles each); {worstTiles} without merging");
            Assert.That(worstGroups, Is.LessThan(30));
        }

        private static int Count(Plane[] planes, float2 viewer, float far, float size)
        {
            int n = 0;
            int reach = (int)math.ceil(far / size) + 1;
            int2 home = (int2)math.floor(viewer / size);
            for (int z = -reach; z <= reach; z++)
            {
                for (int x = -reach; x <= reach; x++)
                {
                    int2 c = home + new int2(x, z);
                    float2 min = (float2)c * size;
                    float2 d = math.max(math.max(min - viewer, viewer - (min + size)), 0f);
                    if (math.lengthsq(d) > far * far)
                    {
                        continue;
                    }

                    var bounds = new Bounds(new Vector3(min.x + size * 0.5f, 20f, min.y + size * 0.5f), new Vector3(size, 120f, size));
                    n += GeometryUtility.TestPlanesAABB(planes, bounds) ? 1 : 0;
                }
            }

            return n;
        }
    }
}
