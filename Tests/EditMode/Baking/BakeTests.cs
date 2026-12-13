using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-16: chunk grid, LZ4, terrain blob, chunk archive and the incremental bake.</summary>
    public class BakeTests
    {
        private string _folder;
        private NativeScope _scope;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "LPW_T16_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
            _scope = new NativeScope("T16Test");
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

        // ---------- Chunk grid ----------

        [Test]
        public void ChunkGridConvertsPositionsSectionsAndNegativeCoordinates()
        {
            var grid = new ChunkGrid(1f, 3, 64f);
            Assert.That(grid.ChunkBricks, Is.EqualTo(8));
            Assert.That(grid.ChunkWorldSize, Is.EqualTo(64f));
            Assert.That(grid.WorldToChunk(new float3(-0.5f, 100f, 63.9f)), Is.EqualTo(new ChunkCoord(-1, 0)));
            Assert.That(grid.WorldToChunk(new float3(-64f, 0f, -64.01f)), Is.EqualTo(new ChunkCoord(-1, -2)));
            Assert.That(grid.WorldToSection(-0.01f), Is.EqualTo(-1));
            Assert.That(grid.WorldToSection(128f), Is.EqualTo(2));
            Assert.That(grid.BrickToChunk(new int3(-1, 5, 8)), Is.EqualTo(new ChunkCoord(-1, 1)));
            Assert.That(grid.SectionOrigin(new ChunkCoord(-1, 2), -1), Is.EqualTo(new float3(-64f, -64f, 128f)));
            Assert.That(grid.DistanceToChunk(new float2(32f, 32f), new ChunkCoord(0, 0)), Is.EqualTo(0f));
            Assert.That(grid.DistanceToChunk(new float2(-3f, -4f), new ChunkCoord(0, 0)), Is.EqualTo(5f).Within(1e-5f));

            grid.AffectedChunks(new int3(8, 0, 3), out int2 min, out int2 max); // brick on the chunk's lower x border
            Assert.That(min, Is.EqualTo(new int2(0, 0)));
            Assert.That(max, Is.EqualTo(new int2(1, 0)));
            grid.AffectedChunks(new int3(0, 0, 0), out min, out max);
            Assert.That(min, Is.EqualTo(new int2(-1, -1)));
            Assert.That(max, Is.EqualTo(new int2(0, 0)));

            // Rounded to whole bricks (0.75 m voxels: 6 m bricks).
            var fine = new ChunkGrid(0.75f, 3, 64f);
            Assert.That(fine.ChunkBricks, Is.EqualTo(11));
            Assert.That(fine.ChunkWorldSize, Is.EqualTo(66f).Within(1e-4f));
        }

        // ---------- LZ4 ----------

        [Test]
        public unsafe void Lz4RoundTripsAndRejectsBadInput()
        {
            var rng = new Rng(7u, 1);
            int[] lengths = { 0, 1, 5, 12, 13, 64, 1000, 70000, 300000 };
            foreach (int length in lengths)
            {
                for (int kind = 0; kind < 3; kind++)
                {
                    var data = new byte[length];
                    for (int i = 0; i < length; i++)
                    {
                        data[i] = kind == 0 ? (byte)rng.NextUInt() : kind == 1 ? (byte)(i % 7) : (byte)(i / 300 + ((rng.NextUInt() & 15) == 0 ? 1 : 0));
                    }

                    var packed = new byte[Lz4.MaxCompressedLength(length)];
                    var unpacked = new byte[length + 8];
                    int n, m;
                    fixed (byte* src = data)
                    fixed (byte* dst = packed)
                    fixed (byte* outp = unpacked)
                    {
                        n = Lz4.Compress(src, length, dst, packed.Length);
                        Assert.That(n, Is.GreaterThan(0), $"compress {length}/{kind}");
                        m = Lz4.Decompress(dst, n, outp, unpacked.Length);
                        int again = Lz4.Compress(src, length, outp, 0);
                        Assert.That(again, Is.EqualTo(-1), "too small output is reported");
                        m = Lz4.Decompress(dst, n, outp, unpacked.Length);
                        if (n > 3)
                        {
                            int truncated = Lz4.Decompress(dst, n - 3, outp, unpacked.Length);
                            Assert.That(truncated, Is.LessThan(length + 1));
                        }

                        m = Lz4.Decompress(dst, n, outp, unpacked.Length);
                    }

                    Assert.That(m, Is.EqualTo(length), $"length {length}/{kind}");
                    Assert.That(unpacked.Take(length).SequenceEqual(data), Is.True, $"content {length}/{kind}");
                    if (kind == 1 && length > 1000)
                    {
                        Assert.That(n, Is.LessThan(length / 20), "repetitive data compresses");
                    }
                }
            }
        }

        // ---------- Terrain blob and chunks ----------

        [Test]
        public unsafe void BlobRoundTripsSectionsExactly()
        {
            TerrainField field = TestFields.FromSdf(_scope, p => math.length(p - new float3(8f, 9f, 7f)) - 6.3f, new int3(-4), new int3(24));
            try
            {
                int steps = TerrainBlob.QuantizeStepsFor(16);
                var settings = new MeshSettings { Jitter = 0.5f, Seed = 9u, QuantizeSteps = steps };
                MeshBuildResult mesh = SurfaceNetsMesher.Build(field.Snapshot, int3.zero, new int3(1), settings, Allocator.TempJob);
                var blob = new NativeList<byte>(1024, Allocator.TempJob);
                TerrainChunkMesh decoded = TerrainChunkMesh.Create(Allocator.TempJob);
                try
                {
                    Assert.That(mesh.TriangleCount, Is.GreaterThan(50));
                    TerrainBlob.Begin(ref blob, steps, 1f);
                    TerrainBlob.AppendSection(ref blob, mesh, 0);
                    Assert.That(TerrainBlob.SectionCount(blob), Is.EqualTo(1));
                    Assert.That(TerrainBlob.Decode(blob.GetUnsafePtr(), blob.Length, ref decoded), Is.True);
                    Assert.That(decoded.Sections.Length, Is.EqualTo(1));
                    TerrainSectionInfo s = decoded.Sections[0];
                    Assert.That(s.VertexCount, Is.EqualTo(mesh.Vertices.Length));
                    Assert.That(s.IndexCount, Is.EqualTo(mesh.Indices.Length));
                    Assert.That(s.Wide, Is.False);
                    for (int i = 0; i < mesh.Vertices.Length; i++)
                    {
                        TerrainVertex a = mesh.Vertices[i];
                        TerrainVertex b = decoded.Vertices[i];
                        Assert.That(b.Position, Is.EqualTo(a.Position), "snapped positions decode exactly");
                        Assert.That(b.Normal, Is.EqualTo(a.Normal));
                        Assert.That(b.Materials, Is.EqualTo(a.Materials));
                    }

                    for (int i = 0; i < mesh.Indices.Length; i++)
                    {
                        Assert.That(decoded.Indices16[i], Is.EqualTo(mesh.Indices[i]));
                    }

                    int triangles = mesh.Indices.Length / 3;
                    Assert.That(decoded.TriangleMaterials.Length, Is.EqualTo(triangles), "one material per triangle (v2)");
                    var table = new byte[triangles];
                    for (int t = 0; t < triangles; t++)
                    {
                        table[t] = TerrainBlob.DominantMaterial(mesh.Vertices[(int)mesh.Indices[t * 3]].Materials,
                            mesh.Vertices[(int)mesh.Indices[t * 3 + 1]].Materials, mesh.Vertices[(int)mesh.Indices[t * 3 + 2]].Materials);
                        Assert.That(decoded.TriangleMaterials[t], Is.EqualTo(table[t]));
                    }

                    Assert.That(TerrainBlob.Decode(blob.GetUnsafePtr(), blob.Length - 1, ref decoded), Is.False, "truncated");

                    // A v1 blob (T-16: 16-byte header, 40-byte section header, no table, margin 1) still decodes and
                    // derives the same table. The test blob uses margin 1, so the arrays are identical.
                    int tableBytes = (triangles + 3) & ~3;
                    var v1 = new NativeList<byte>(blob.Length, Allocator.Temp);
                    byte[] all = blob.AsArray().ToArray();
                    for (int i = 0; i < 16; i++)
                    {
                        v1.Add(all[i]);
                    }

                    for (int i = TerrainBlob.HeaderBytes; i < TerrainBlob.HeaderBytes + 40; i++)
                    {
                        v1.Add(all[i]);
                    }

                    for (int i = TerrainBlob.HeaderBytes + TerrainBlob.SectionHeaderBytes; i < all.Length - tableBytes; i++)
                    {
                        v1.Add(all[i]);
                    }

                    *(ushort*)(v1.GetUnsafePtr() + 4) = 1;
                    Assert.That(TerrainBlob.Decode(v1.GetUnsafePtr(), v1.Length, ref decoded), Is.True, "v1 decodes");
                    for (int i = 0; i < mesh.Vertices.Length; i++)
                    {
                        Assert.That(decoded.Vertices[i].Position, Is.EqualTo(mesh.Vertices[i].Position), "v1 positions");
                    }

                    v1.Dispose();
                    for (int t = 0; t < triangles; t++)
                    {
                        Assert.That(decoded.TriangleMaterials[t], Is.EqualTo(table[t]), "v1 table derived");
                    }
                }
                finally
                {
                    mesh.Dispose();
                    blob.Dispose();
                    decoded.Dispose();
                }
            }
            finally
            {
                field.Dispose();
            }
        }

        [Test]
        public unsafe void BakedChunksJoinWatertightAndMatchTheWholeMesh()
        {
            // A jittered sphere over many 16 m chunks and sections: decoded chunks must share border vertices exactly.
            TerrainField field = TestFields.FromSdf(_scope, p => math.length(p - new float3(1f, 2f, -1f)) - 21.4f, new int3(-28), new int3(28));
            ChunkGrid grid = ChunkGrid.FromBricks(1f, 3, 2);
            TerrainBakeSettings settings = TerrainBakeSettings.Create(grid, 1f, 1234u);
            var positions = new List<float3>();
            var triangles = new List<int3>();
            var decoded = TerrainChunkMesh.Create(Allocator.TempJob);
            int chunks = 0;
            try
            {
                using (var baker = new TerrainChunkBaker(settings, 4))
                {
                    baker.BakeAll(field, default, (chunk, blob, stats) =>
                    {
                        chunks++;
                        var raw = new byte[stats.RawBytes];
                        fixed (byte* r = raw)
                        {
                            Assert.That(Lz4.Decompress((byte*)blob.GetUnsafeReadOnlyPtr(), blob.Length, r, raw.Length), Is.EqualTo(raw.Length));
                            Assert.That(TerrainBlob.Decode(r, raw.Length, ref decoded), Is.True);
                        }

                        foreach (TerrainSectionInfo s in decoded.Sections)
                        {
                            float3 origin = grid.SectionOrigin(new ChunkCoord(chunk), s.SectionY);
                            int baseIndex = positions.Count;
                            for (int i = 0; i < s.VertexCount; i++)
                            {
                                positions.Add(origin + decoded.Vertices[s.VertexStart + i].Position);
                            }

                            for (int i = 0; i < s.IndexCount; i += 3)
                            {
                                triangles.Add(new int3(decoded.Indices16[s.IndexStart + i], decoded.Indices16[s.IndexStart + i + 1],
                                    decoded.Indices16[s.IndexStart + i + 2]) + baseIndex);
                            }
                        }
                    });
                }

                Assert.That(chunks, Is.GreaterThanOrEqualTo(9));
                var weld = new Dictionary<float3, int>();
                var directed = new HashSet<long>();
                foreach (int3 t in triangles)
                {
                    int a = Weld(weld, positions[t.x]), b = Weld(weld, positions[t.y]), c = Weld(weld, positions[t.z]);
                    Assert.That(directed.Add(((long)a << 32) | (uint)b) & directed.Add(((long)b << 32) | (uint)c) & directed.Add(((long)c << 32) | (uint)a),
                        Is.True, "edge used twice");
                }

                foreach (long e in directed)
                {
                    Assert.That(directed.Contains(((e & 0xFFFFFFFFL) << 32) | (e >> 32)), Is.True, "open edge between chunks");
                }

                // The same triangles as meshing everything in one region.
                IntAabb b0 = field.DenseBrickBounds;
                using (MeshBuildResult whole = SurfaceNetsMesher.Build(field.Snapshot, b0.Min - 1, b0.Max + 1, settings.Mesh, Allocator.TempJob))
                {
                    Assert.That(triangles.Count, Is.EqualTo(whole.TriangleCount));
                }
            }
            finally
            {
                decoded.Dispose();
                field.Dispose();
            }
        }

        private static int Weld(Dictionary<float3, int> weld, float3 p)
        {
            if (!weld.TryGetValue(p, out int id))
            {
                id = weld.Count;
                weld.Add(p, id);
            }

            return id;
        }

        [Test]
        public void ArchiveRoundTripsAndDetectsDamage()
        {
            string path = Path.Combine(_folder, "a.lpwa");
            var blobs = new Dictionary<(int, ChunkCoord), byte[]>
            {
                [(1, new ChunkCoord(-2, 3))] = new byte[] { 1, 2, 3 },
                [(1, new ChunkCoord(0, 0))] = new byte[] { 9, 8, 7, 6, 5 },
                [(2, new ChunkCoord(0, 0))] = new byte[] { 42 },
            };
            var entries = blobs.Select(p => new ChunkArchiveEntry { Layer = p.Key.Item1, Chunk = p.Key.Item2, Length = p.Value.Length, RawLength = p.Value.Length * 2 });
            ChunkGrid grid = ChunkGrid.FromBricks(1f, 3, 8);
            ChunkArchive.Write(path, grid, entries, e => blobs[(e.Layer, e.Chunk)]);

            ChunkArchive archive = ChunkArchive.Open(path);
            Assert.That(archive.Grid, Is.EqualTo(grid));
            Assert.That(archive.EntryCount, Is.EqualTo(3));
            byte[] file = File.ReadAllBytes(path);
            foreach (KeyValuePair<(int, ChunkCoord), byte[]> pair in blobs)
            {
                Assert.That(archive.TryGetEntry(pair.Key.Item2, pair.Key.Item1, out ChunkArchiveEntry e), Is.True);
                Assert.That(e.RawLength, Is.EqualTo(pair.Value.Length * 2));
                Assert.That(file.Skip((int)e.Offset).Take(e.Length).SequenceEqual(pair.Value), Is.True);
            }

            Assert.That(archive.Contains(new ChunkCoord(5, 5), 1), Is.False);
            file[file.Length - 5] ^= 0xFF; // inside the index
            File.WriteAllBytes(path, file);
            Assert.Throws<InvalidDataException>(() => ChunkArchive.Open(path));
        }

        // ---------- Incremental bake ----------

        private TerrainField CreateWorldField(out TileExtent extent)
        {
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(16u, 120f, 4, Allocator.Persistent);
            source.SolidGround = true;
            source.GroundY = -8f;
            source.HillAmplitude = 30f;
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1 << 14, source.GroundBrickY(1f, FieldConstants.BrickSize),
                SyntheticTerrainSource.RockMaterial);
            try
            {
                FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
            }
            finally
            {
                source.Dispose();
            }

            extent = TileExtent.Create(16, Allocator.Persistent);
            for (int z = -1; z <= 0; z++)
            {
                for (int x = -1; x <= 0; x++)
                {
                    extent.Tiles.Add(new int2(x, z));
                }
            }

            return field;
        }

        private static BakeContext Context(TerrainField field, TileExtent extent, float chunkSize = 64f)
        {
            return new BakeContext { Name = "Test", Field = field, Extent = extent, Grid = new ChunkGrid(1f, 3, chunkSize), Jitter = 0.5f, Seed = 77u };
        }

        private static BakeStatistics Bake(BakeContext context, string cache)
        {
            using (var baker = new WorldBaker(context, cache))
            {
                return baker.RunToCompletion();
            }
        }

        [Test]
        public void IncrementalBakeRebakesOnlyAffectedChunksAndIsDeterministic()
        {
            TerrainField field = CreateWorldField(out TileExtent extent);
            try
            {
                string cache = Path.Combine(_folder, "cache");
                BakeStatistics first = Bake(Context(field, extent), cache);
                // Statistics count (layer, chunk) slots: each chunk has a terrain and a coarse lookup slot (T-33).
                Assert.That(first.TotalChunks, Is.EqualTo(2 * 16), "4 × 4 chunks of 64 m over a 256 m extent");
                Assert.That(first.DirtyChunks, Is.EqualTo(2 * 16));
                Assert.That(first.ArchiveEntries, Is.EqualTo(2 * 16));
                Assert.That(first.Triangles, Is.GreaterThan(10000));
                byte[] original = File.ReadAllBytes(Path.Combine(cache, ArchivePaths.ArchiveFileName));

                BakeStatistics again = Bake(Context(field, extent), cache);
                Assert.That(again.DirtyChunks, Is.Zero, "nothing changed");
                Assert.That(File.ReadAllBytes(Path.Combine(cache, ArchivePaths.ArchiveFileName)), Is.EqualTo(original));

                // One brick in the middle of chunk (0, 0) (bricks 0..7): only that chunk.
                int3 voxel = new int3(4 * 8 + 3, 0, 4 * 8 + 3);
                voxel.y = (int)math.floor(TestFields.Height(field, voxel.x, voxel.z));
                Voxel before = field.GetVoxel(voxel);
                field.SetVoxel(voxel, Voxel.FromDistance(-0.9f, 3));
                field.CommitEdits();
                BakeStatistics edited = Bake(Context(field, extent), cache);
                Assert.That(edited.DirtyChunks, Is.EqualTo(2 * 1), "an interior brick touches one chunk");

                // A brick on the corner of four chunks: all four.
                int3 corner = new int3(0, 0, 0);
                corner.y = (int)math.floor(TestFields.Height(field, 0, 0));
                Voxel cornerBefore = field.GetVoxel(corner);
                field.SetVoxel(corner, Voxel.FromDistance(-0.9f, 3));
                field.CommitEdits();
                Assert.That(Bake(Context(field, extent), cache).DirtyChunks, Is.EqualTo(2 * 4), "a corner brick touches four chunks");

                // Reverting the edits gives the original archive, byte for byte (BK-04).
                field.SetVoxel(voxel, before);
                field.SetVoxel(corner, cornerBefore);
                field.CommitEdits();
                Assert.That(Bake(Context(field, extent), cache).DirtyChunks, Is.EqualTo(2 * 4), "chunk (0, 0) is in both edits");
                Assert.That(File.ReadAllBytes(Path.Combine(cache, ArchivePaths.ArchiveFileName)), Is.EqualTo(original), "incremental equals fresh");

                // A fresh cache gives the same bytes too.
                string other = Path.Combine(_folder, "other");
                Bake(Context(field, extent), other);
                Assert.That(File.ReadAllBytes(Path.Combine(other, ArchivePaths.ArchiveFileName)), Is.EqualTo(original), "two bakes are identical");
            }
            finally
            {
                field.Dispose();
                extent.Dispose();
            }
        }

        [Test]
        public void ChangingChunkSizeRebakesEverythingAndNeverWritesSourceFiles()
        {
            TerrainField field = CreateWorldField(out TileExtent extent);
            var asset = ScriptableObject.CreateInstance<WorldAsset>();
            TerrainField loaded = null;
            try
            {
                asset.TileSize = 128;
                asset.GroundBrickY = field.GroundBrickY;
                string data = Path.Combine(_folder, "Test.worlddata");
                var storage = new WorldStorage(asset, new WorldDataStore(data));
                storage.SaveAll(field);
                Dictionary<string, byte[]> sources = Snapshot(data);
                Assert.That(sources.Count, Is.GreaterThanOrEqualTo(4));

                loaded = storage.CreateField(_scope);
                storage.LoadAll(loaded);
                storage.Dispose();
                string cache = Path.Combine(_folder, "cache");
                string archive = Path.Combine(cache, ArchivePaths.ArchiveFileName);
                Bake(Context(loaded, extent, 64f), cache);
                byte[] at64 = File.ReadAllBytes(archive);

                BakeStatistics at128 = Bake(Context(loaded, extent, 128f), cache);
                Assert.That(at128.TotalChunks, Is.EqualTo(2 * 4), "terrain and coarse slots (T-33)");
                Assert.That(at128.DirtyChunks, Is.EqualTo(2 * 4), "a new chunk size invalidates every chunk");
                Assert.That(at128.RemovedChunks, Is.EqualTo(2 * 12), "old 64 m chunks are removed (4 coordinates exist in both grids and are replaced)");
                Assert.That(ChunkArchive.Open(archive).Grid.ChunkBricks, Is.EqualTo(16));

                Bake(Context(loaded, extent, 64f), cache);
                Assert.That(File.ReadAllBytes(archive), Is.EqualTo(at64), "back to 64 m gives the same archive");

                Dictionary<string, byte[]> after = Snapshot(data);
                Assert.That(after.Keys, Is.EquivalentTo(sources.Keys), "no source file added or removed");
                foreach (KeyValuePair<string, byte[]> pair in sources)
                {
                    Assert.That(after[pair.Key], Is.EqualTo(pair.Value), pair.Key + " is byte-identical");
                }
            }
            finally
            {
                loaded?.Dispose();
                field.Dispose();
                extent.Dispose();
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        private static Dictionary<string, byte[]> Snapshot(string folder)
        {
            return Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(f => f.Substring(folder.Length), File.ReadAllBytes);
        }

        [Test]
        public void CancelKeepsTheArchiveAndTheNextBakeContinues()
        {
            TerrainField field = CreateWorldField(out TileExtent extent);
            try
            {
                string cache = Path.Combine(_folder, "cache");
                int baked;
                using (var baker = new WorldBaker(Context(field, extent, 32f), cache))
                {
                    baker.Begin();
                    while (baker.CompletedChunks == 0 && baker.Step(1.0))
                    {
                    }

                    baker.Cancel();
                    Assert.That(baker.IsFinished, Is.True);
                    Assert.That(baker.Statistics.Cancelled, Is.True);
                    baked = baker.CompletedChunks;
                }

                Assert.That(baked, Is.GreaterThan(0));
                Assert.That(File.Exists(Path.Combine(cache, ArchivePaths.ArchiveFileName)), Is.False, "a cancelled bake writes no archive");
                BakeStatistics next = Bake(Context(field, extent, 32f), cache);
                Assert.That(next.DirtyChunks, Is.EqualTo(next.TotalChunks - baked), "chunks baked before the cancel are kept");
                string archive = Path.Combine(cache, ArchivePaths.ArchiveFileName);
                Assert.That(File.Exists(archive), Is.True);

                // Edit everywhere, cancel part-way, then finish: the archive must equal a fresh bake (no stale blobs
                // copied from the previous archive).
                for (int x = -120; x < 120; x += 16)
                {
                    var v = new int3(x, 0, x / 2);
                    v.y = (int)math.floor(TestFields.Height(field, v.x, v.z));
                    field.SetVoxel(v, Voxel.FromDistance(-0.9f, 5));
                }

                field.CommitEdits();
                using (var baker = new WorldBaker(Context(field, extent, 32f), cache))
                {
                    baker.Begin();
                    Assert.That(baker.Statistics.DirtyChunks, Is.GreaterThan(4));
                    while (baker.CompletedChunks < 2 && baker.Step(1.0))
                    {
                    }

                    baker.Cancel();
                }

                Bake(Context(field, extent, 32f), cache);
                string fresh = Path.Combine(_folder, "fresh");
                Bake(Context(field, extent, 32f), fresh);
                Assert.That(File.ReadAllBytes(archive), Is.EqualTo(File.ReadAllBytes(Path.Combine(fresh, ArchivePaths.ArchiveFileName))),
                    "after a cancelled bake the next bake equals a fresh one");
            }
            finally
            {
                field.Dispose();
                extent.Dispose();
            }
        }
    }
}
