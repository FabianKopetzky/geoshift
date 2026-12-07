using System;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Terrain.Fields;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    public class WorldDataStoreTests
    {
        private string _folder;
        private NativeScope _scope;
        private WorldAsset _asset;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "LPW_T06_" + Guid.NewGuid().ToString("N"), "Test.worlddata");
            _scope = new NativeScope("T06Test");
            _asset = ScriptableObject.CreateInstance<WorldAsset>();
            _asset.TileSize = 64;
            _asset.GroundBrickY = -2;
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(_asset);
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
            string root = Path.GetDirectoryName(_folder);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }

        [Test]
        public void Crc32MatchesReferenceValue()
        {
            Assert.That(new Crc32().Compute(Encoding.ASCII.GetBytes("123456789")), Is.EqualTo(0xCBF43926u));
        }

        [Test]
        public void TileFileRoundTripsAndDetectsCorruption()
        {
            var crc = new Crc32();
            var tile = new TileData { Tile = new int2(-3, 7), BrickShift = 3 };
            tile.Bricks.Add(new TileBrick { Coord = new int3(-24, 1, 56), Flags = 5, Payload = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 } });
            tile.Bricks.Add(new TileBrick { Coord = new int3(-17, -2, 63), Flags = 0, Payload = new byte[300] });
            byte[] file = TileFile.Write(tile, crc);

            TileData read = TileFile.Read(file, crc, new FormatRegistry());
            Assert.That(read.Tile, Is.EqualTo(tile.Tile));
            Assert.That(read.Bricks.Count, Is.EqualTo(2));
            Assert.That(read.Bricks[0].Coord, Is.EqualTo(tile.Bricks[0].Coord));
            Assert.That(read.Bricks[0].Flags, Is.EqualTo(5));
            Assert.That(read.Bricks[0].Payload, Is.EqualTo(tile.Bricks[0].Payload));

            byte[] body = TileFile.Unwrap(file, TileFile.Magic, crc, new FormatRegistry(), out int version);
            Assert.That(version, Is.EqualTo(TileFile.CurrentVersion));
            Assert.That(TileFile.TryReadBrick(body, new int3(-17, -2, 63), out TileBrick single), Is.True);
            Assert.That(single.Payload.Length, Is.EqualTo(300));
            Assert.That(TileFile.TryReadBrick(body, int3.zero, out _), Is.False);

            file[file.Length - 3] ^= 0x40;
            Assert.Throws<InvalidDataException>(() => TileFile.Read(file, crc, new FormatRegistry()));
        }

        [Test]
        public void SaveAndReloadGivesIdenticalContentHash()
        {
            TerrainField field = CreateTestField();
            ulong hash = field.ComputeContentHash();
            var store = new WorldDataStore(_folder);
            using (var storage = new WorldStorage(_asset, store))
            {
                int written = storage.SaveAll(field);
                Assert.That(written, Is.GreaterThan(1), "The test field spans several tiles.");
                Assert.That(store.ListTiles().Count, Is.EqualTo(written));
            }

            field.Dispose();

            // A new store and field, as after a domain reload.
            var reloadedStore = new WorldDataStore(_folder);
            using (var storage = new WorldStorage(_asset, reloadedStore))
            {
                TerrainField reloaded = storage.CreateField(_scope, 256);
                storage.LoadAll(reloaded);
                Assert.That(reloaded.ComputeContentHash(), Is.EqualTo(hash));
                reloaded.Dispose();
            }
        }

        [Test]
        public void EditsMarkOnlyTheirTileDirty()
        {
            TerrainField field = CreateTestField();
            var store = new WorldDataStore(_folder);
            using (var storage = new WorldStorage(_asset, store))
            {
                storage.SaveAll(field);
                storage.Attach(field);
                storage.CollectChanges();
                Assert.That(store.DirtyTiles, Is.Empty);

                // Voxel (-30, 3, 10) lies in brick (-4, 0, 1), tile (-1, 0) for 64 m tiles at 1 m voxels.
                field.SetVoxel(new int3(-30, 3, 10), Voxel.FromDistance(-1f, 6));
                field.CommitEdits();
                storage.CollectChanges();
                Assert.That(store.DirtyTiles, Is.EquivalentTo(new[] { new int2(-1, 0) }));

                DateTime before = File.GetLastWriteTimeUtc(store.TilePath(new int2(0, 0)));
                Assert.That(storage.SaveDirty(), Is.EqualTo(1));
                Assert.That(store.DirtyTiles, Is.Empty);
                Assert.That(File.GetLastWriteTimeUtc(store.TilePath(new int2(0, 0))), Is.EqualTo(before));
                Assert.That(File.Exists(store.TilePath(new int2(-1, 0)) + AtomicFile.BackupSuffix), Is.True);
                ulong hash = field.ComputeContentHash();
                storage.Detach();

                TerrainField reloaded = storage.CreateField(_scope, 256);
                storage.LoadAll(reloaded);
                Assert.That(reloaded.ComputeContentHash(), Is.EqualTo(hash));
                reloaded.Dispose();
            }

            field.Dispose();
        }

        [Test]
        public void CrashDuringWriteKeepsThePreviousVersion()
        {
            var store = new WorldDataStore(_folder);
            store.EnsureCreated();
            store.WriteTile(MakeTile(1));
            string path = store.TilePath(int2.zero);
            byte[] original = File.ReadAllBytes(path);

            store.AfterTempWritten = temp => throw new IOException("Simulated crash");
            Assert.Throws<IOException>(() => store.WriteTile(MakeTile(2)));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
            Assert.That(store.ReadTile(int2.zero).Bricks[0].Payload[0], Is.EqualTo(1));

            // The next successful write replaces the leftover temporary file.
            store.AfterTempWritten = null;
            store.WriteTile(MakeTile(3));
            Assert.That(store.ReadTile(int2.zero).Bricks[0].Payload[0], Is.EqualTo(3));
            Assert.That(File.Exists(path + AtomicFile.TempSuffix), Is.False);
        }

        [Test]
        public void DamagedTileFallsBackToBackup()
        {
            var store = new WorldDataStore(_folder);
            store.EnsureCreated();
            store.WriteTile(MakeTile(1));
            store.WriteTile(MakeTile(2));
            string path = store.TilePath(int2.zero);
            byte[] bytes = File.ReadAllBytes(path);
            bytes[bytes.Length - 1] ^= 0xFF;
            File.WriteAllBytes(path, bytes);

            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("damaged"));
            Assert.That(store.ReadTile(int2.zero).Bricks[0].Payload[0], Is.EqualTo(1));
        }

        [Test]
        public void OlderVersionRunsMigrator()
        {
            var store = new WorldDataStore(_folder);
            store.EnsureCreated();
            store.WriteTile(MakeTile(7));

            var registry = new FormatRegistry();
            registry.SetCurrentVersion(TileFile.Magic, TileFile.CurrentVersion + 1);
            var migrator = new CountingMigrator();
            registry.Register(migrator);
            var newer = new WorldDataStore(_folder, registry);
            Assert.That(newer.ReadTile(int2.zero).Bricks[0].Payload[0], Is.EqualTo(7));
            Assert.That(migrator.Calls, Is.EqualTo(1));

            // Writing with the new code produces the new version; old code then refuses the file.
            newer.WriteTile(MakeTile(8));
            Assert.Throws<InvalidOperationException>(() => store.ReadTile(int2.zero));
        }

        [Test]
        public void MissingMigratorIsAnError()
        {
            var store = new WorldDataStore(_folder);
            store.EnsureCreated();
            store.WriteTile(MakeTile(1));
            var registry = new FormatRegistry();
            registry.SetCurrentVersion(TileFile.Magic, TileFile.CurrentVersion + 1);
            Assert.Throws<InvalidOperationException>(() => new WorldDataStore(_folder, registry).ReadTile(int2.zero));
        }

        [Test]
        public void EmptyTileDeletesTheFile()
        {
            var store = new WorldDataStore(_folder);
            store.EnsureCreated();
            store.WriteTile(MakeTile(1));
            store.WriteTile(new TileData { Tile = int2.zero, BrickShift = 3 });
            Assert.That(store.HasTile(int2.zero), Is.False);
            Assert.That(store.ListTiles(), Is.Empty);
        }

        [Test]
        public void WorldAssetTileGeometry()
        {
            Assert.That(_asset.TileSizeBricks, Is.EqualTo(8));
            Assert.That(_asset.TileWorldSize, Is.EqualTo(64f));
            _asset.VoxelSize = 0.75f;
            _asset.TileSize = 128;
            Assert.That(_asset.TileSizeBricks, Is.EqualTo(21));
            Assert.That(_asset.TileWorldSize, Is.EqualTo(126f));
            Assert.Throws<ArgumentOutOfRangeException>(() => _asset.TileSize = 100);

            _asset.SetTileRect(new int2(-1, -1), new int2(2, 2));
            Assert.That(_asset.Tiles.Count, Is.EqualTo(16));
            Assert.That(_asset.AddTile(new int2(3, 0)), Is.True);
            Assert.That(_asset.AddTile(new int2(3, 0)), Is.False);
            Assert.That(_asset.ContainsTile(new int2(-1, 2)), Is.True);
            Assert.That(_asset.WorldToTile(new float3(-0.5f, 0f, 126.5f)), Is.EqualTo(new int2(-1, 1)));
            Assert.That(_asset.Guid, Is.Not.Empty);
        }

        private TerrainField CreateTestField()
        {
            var field = new TerrainField(_scope, _asset.VoxelSize, FieldConstants.BrickShift, 1024, _asset.GroundBrickY);
            SyntheticTerrainSource terrain = SyntheticTerrainSource.Create(11u, 24f, 1, Allocator.Persistent);
            terrain.SolidGround = true;
            terrain.GroundY = -16f;
            terrain.HillAmplitude = 10f;
            try
            {
                FieldGenerator.Generate(field, terrain, terrain.BrickBounds(1f, field.BrickSize));
            }
            finally
            {
                terrain.Dispose();
            }

            // Palette and raw material channels.
            for (int i = 0; i < 40; i++)
            {
                field.SetVoxel(new int3(3 + i % 8, -20, 3 + i / 8), new Voxel(-200, (byte)(i % 3 + 1), 0, 0, 0));
                field.SetVoxel(new int3(-12 + i % 8, -20, -12 + i / 8), new Voxel(-200, (byte)(i + 1), (byte)i, (byte)(i * 5), 0));
            }

            field.CommitEdits();
            Assert.That(field.GetMaterialEncoding(new int3(0, -3, 0)), Is.EqualTo(MaterialEncoding.Palette));
            Assert.That(field.GetMaterialEncoding(new int3(-2, -3, -2)), Is.EqualTo(MaterialEncoding.Raw));
            return field;
        }

        private static TileData MakeTile(byte marker)
        {
            var tile = new TileData { Tile = int2.zero, BrickShift = 3 };
            tile.Bricks.Add(new TileBrick { Coord = int3.zero, Payload = new[] { marker, (byte)2 } });
            return tile;
        }

        private sealed class CountingMigrator : IFormatMigrator
        {
            public int Calls;
            public uint Magic => TileFile.Magic;
            public int FromVersion => TileFile.CurrentVersion;

            public byte[] Migrate(byte[] body)
            {
                Calls++;
                return body;
            }
        }
    }
}
