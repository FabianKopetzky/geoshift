using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Baking;
using NUnit.Framework;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-43 (NF-Q03): blob checksums in the chunk archive index, and archives written before T-43 still open.</summary>
    public class ArchiveIntegrityTests
    {
        private string _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "LPW_T43_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, true);
            }
        }

        private static unsafe byte[] Compress(byte[] raw)
        {
            byte[] buffer = new byte[Lz4.MaxCompressedLength(raw.Length)];
            int length;
            fixed (byte* src = raw)
            fixed (byte* dst = buffer)
            {
                length = Lz4.Compress(src, raw.Length, dst, buffer.Length);
            }

            Array.Resize(ref buffer, length);
            return buffer;
        }

        private string WriteArchive()
        {
            var blobs = new Dictionary<int, byte[]>();
            var entries = new List<ChunkArchiveEntry>();
            for (int i = 0; i < 6; i++)
            {
                byte[] raw = new byte[3000 + 100 * i];
                for (int b = 0; b < raw.Length; b++)
                {
                    raw[b] = (byte)(b * 7 + i);
                }

                byte[] compressed = Compress(raw);
                blobs[i] = compressed;
                entries.Add(new ChunkArchiveEntry { Chunk = new ChunkCoord(i, -i), Layer = BakeLayers.Terrain, Length = compressed.Length, RawLength = raw.Length });
            }

            string path = Path.Combine(_folder, "world.lpwa");
            ChunkArchive.Write(path, new ChunkGrid(1f, 3, 64f), entries, e => blobs[e.Chunk.X]);
            return path;
        }

        [Test]
        public void EveryBlobCarriesAChecksumAndValidateFindsADamagedOne()
        {
            string path = WriteArchive();
            ChunkArchive archive = ChunkArchive.Open(path);
            Assert.That(archive.HasBlobChecksums);
            Assert.That(BakeCommand.Validate(path, out int count), Is.Null);
            Assert.That(count, Is.EqualTo(6));
            byte[] file = File.ReadAllBytes(path);
            foreach (ChunkArchiveEntry e in archive.Entries)
            {
                byte[] blob = new byte[e.Length];
                Array.Copy(file, e.Offset, blob, 0, e.Length);
                Assert.That(ChunkArchive.BlobChecksum(blob, blob.Length), Is.EqualTo(e.Checksum));
            }

            ChunkArchiveEntry victim = archive.Entries[2];
            file[victim.Offset + victim.Length - 3] ^= 0x10;
            File.WriteAllBytes(path, file);
            Assert.That(BakeCommand.Validate(path, out _), Does.Contain("checksum mismatch"));
        }

        [Test]
        public void ArchivesWithoutChecksumsStillOpen()
        {
            string path = WriteArchive();
            byte[] file = File.ReadAllBytes(path);
            file[6] = 0; // header flags (ushort after the version)
            file[7] = 0;
            File.WriteAllBytes(path, file);
            ChunkArchive archive = ChunkArchive.Open(path);
            Assert.That(archive.HasBlobChecksums, Is.False);
            Assert.That(archive.EntryCount, Is.EqualTo(6));
            Assert.That(BakeCommand.Validate(path, out _), Is.Null, "no checksum is checked without the flag");
        }
    }
}
