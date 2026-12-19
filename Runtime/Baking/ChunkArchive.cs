using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Baking
{
    /// <summary>An index entry of a <see cref="ChunkArchive"/>: where one chunk's blob of one layer lies in the file.</summary>
    public struct ChunkArchiveEntry
    {
        /// <summary>Chunk coordinate.</summary>
        public ChunkCoord Chunk;

        /// <summary>Layer identifier (<see cref="BakeLayers"/>).</summary>
        public int Layer;

        /// <summary>Byte offset of the compressed blob in the file.</summary>
        public long Offset;

        /// <summary>Compressed length in bytes.</summary>
        public int Length;

        /// <summary>Decompressed length in bytes.</summary>
        public int RawLength;

        /// <summary>
        /// Checksum of the compressed blob (<see cref="ChunkArchive.BlobChecksum"/>), valid when
        /// <see cref="ChunkArchive.HasBlobChecksums"/> is true (T-43, NF-Q03).
        /// </summary>
        public uint Checksum;
    }

    /// <summary>
    /// The baked runtime data of a world (T-16, DS-05): a header, one LZ4-compressed blob per chunk and layer, and an
    /// index from (chunk, layer) to offset and length, so a reader fetches single blobs with random-access async reads.
    /// Opening reads only the header and the index.
    /// </summary>
    /// <remarks>
    /// <para>Layout (little endian): header (64 bytes) { "LPWA", ushort version, ushort flags, float voxelSize,
    /// int brickShift, int chunkBricks, int entryCount, long indexOffset, int indexLength, uint indexCrc,
    /// ulong bakeHash, 20 reserved bytes }, the blobs, then the index (32 bytes per entry: int x, int z, int layer,
    /// int rawLength, long offset, int length, uint checksum).</para>
    /// <para>Flag bit 0 (<see cref="FlagBlobChecksums"/>, T-43): the index carries a checksum per blob, which the
    /// reader checks before it decompresses, so a damaged blob is skipped instead of decoded. Archives written before
    /// T-43 have the flag clear and a zero in that field; they still load.</para>
    /// <para>Blobs are written sorted by chunk Morton code, then layer, so neighbouring chunks lie close together and two
    /// bakes of the same data produce the same bytes (BK-04).</para>
    /// </remarks>
    public sealed class ChunkArchive
    {
        /// <summary>Magic number "LPWA".</summary>
        public const uint Magic = 0x4157504C;

        /// <summary>Current format version.</summary>
        public const ushort Version = 1;

        /// <summary>Header size in bytes.</summary>
        public const int HeaderBytes = 64;

        /// <summary>Index entry size in bytes.</summary>
        public const int EntryBytes = 32;

        /// <summary>Header flag: the index holds a checksum per blob.</summary>
        public const ushort FlagBlobChecksums = 1;

        private readonly Dictionary<long, ChunkArchiveEntry> _entries;
        private readonly List<ChunkArchiveEntry> _ordered;

        private ChunkArchive(string path, ChunkGrid grid, ulong bakeHash, List<ChunkArchiveEntry> entries, bool checksums)
        {
            Path = path;
            HasBlobChecksums = checksums;
            Grid = grid;
            BakeHash = bakeHash;
            _ordered = entries;
            _entries = new Dictionary<long, ChunkArchiveEntry>(entries.Count);
            foreach (ChunkArchiveEntry e in entries)
            {
                _entries[Key(e.Chunk, e.Layer)] = e;
            }
        }

        /// <summary>Absolute path of the archive file.</summary>
        public string Path { get; }

        /// <summary>The chunk grid the archive was baked with.</summary>
        public ChunkGrid Grid { get; }

        /// <summary>Hash of the baked content (diagnostics).</summary>
        public ulong BakeHash { get; }

        /// <summary>True if every entry carries a blob checksum (archives baked from T-43 on).</summary>
        public bool HasBlobChecksums { get; }

        /// <summary>The checksum stored for a compressed blob: the low 32 bits of xxHash3 (fast enough to check on load).</summary>
        public static unsafe uint BlobChecksum(byte* data, int length) => length <= 0 ? 0u : xxHash3.Hash64(data, length).x;

        /// <summary>Managed overload of <see cref="BlobChecksum(byte*, int)"/>.</summary>
        public static unsafe uint BlobChecksum(byte[] data, int length)
        {
            if (data == null || length <= 0)
            {
                return 0u;
            }

            fixed (byte* p = data)
            {
                return BlobChecksum(p, length);
            }
        }

        /// <summary>Number of index entries.</summary>
        public int EntryCount => _ordered.Count;

        /// <summary>Index entries in file order.</summary>
        public IReadOnlyList<ChunkArchiveEntry> Entries => _ordered;

        /// <summary>Looks up a chunk's blob for a layer.</summary>
        public bool TryGetEntry(ChunkCoord chunk, int layer, out ChunkArchiveEntry entry) => _entries.TryGetValue(Key(chunk, layer), out entry);

        /// <summary>True if the archive has a blob for the chunk and layer.</summary>
        public bool Contains(ChunkCoord chunk, int layer) => _entries.ContainsKey(Key(chunk, layer));

        /// <summary>Opens an archive: reads and checks the header and the index.</summary>
        /// <exception cref="InvalidDataException">The file is not an archive, is damaged or has an unknown version.</exception>
        public static ChunkArchive Open(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(stream))
            {
                if (stream.Length < HeaderBytes || reader.ReadUInt32() != Magic)
                {
                    throw new InvalidDataException("Not a Geoshift chunk archive (bake the world again): " + path);
                }

                ushort version = reader.ReadUInt16();
                if (version != Version)
                {
                    throw new InvalidDataException($"Chunk archive version {version} is not supported (expected {Version}); bake the world again: {path}");
                }

                ushort flags = reader.ReadUInt16();
                bool checksums = (flags & FlagBlobChecksums) != 0;
                float voxelSize = reader.ReadSingle();
                int brickShift = reader.ReadInt32();
                int chunkBricks = reader.ReadInt32();
                int count = reader.ReadInt32();
                long indexOffset = reader.ReadInt64();
                int indexLength = reader.ReadInt32();
                uint indexCrc = reader.ReadUInt32();
                ulong bakeHash = reader.ReadUInt64();
                if (count < 0 || indexLength != count * EntryBytes || indexOffset < HeaderBytes || indexOffset + indexLength > stream.Length)
                {
                    throw new InvalidDataException("Damaged chunk archive index (bake the world again): " + path);
                }

                stream.Position = indexOffset;
                byte[] index = reader.ReadBytes(indexLength);
                if (new Crc32().Compute(index) != indexCrc)
                {
                    throw new InvalidDataException("Chunk archive index checksum mismatch (bake the world again): " + path);
                }

                var entries = new List<ChunkArchiveEntry>(count);
                for (int i = 0; i < count; i++)
                {
                    int o = i * EntryBytes;
                    var e = new ChunkArchiveEntry
                    {
                        Chunk = new ChunkCoord(BitConverter.ToInt32(index, o), BitConverter.ToInt32(index, o + 4)),
                        Layer = BitConverter.ToInt32(index, o + 8),
                        RawLength = BitConverter.ToInt32(index, o + 12),
                        Offset = BitConverter.ToInt64(index, o + 16),
                        Length = BitConverter.ToInt32(index, o + 24),
                        Checksum = checksums ? BitConverter.ToUInt32(index, o + 28) : 0u,
                    };
                    if (e.Offset < HeaderBytes || e.Length < 0 || e.RawLength < 0 || e.Offset + e.Length > indexOffset)
                    {
                        throw new InvalidDataException("Damaged chunk archive entry (bake the world again): " + path);
                    }

                    entries.Add(e);
                }

                return new ChunkArchive(path, ChunkGrid.FromBricks(voxelSize, brickShift, chunkBricks), bakeHash, entries, checksums);
            }
        }

        /// <summary>
        /// Writes an archive. Blobs are fetched through <paramref name="readBlob"/> in file order (Morton code, then
        /// layer) and written to a temporary file that replaces <paramref name="path"/> at the end.
        /// </summary>
        /// <param name="path">Target file.</param>
        /// <param name="grid">Chunk grid of the bake.</param>
        /// <param name="entries">One entry per blob (offsets are assigned here; lengths must match the blobs).</param>
        /// <param name="readBlob">Returns the compressed blob of an entry.</param>
        /// <param name="beforeReplace">Called after every blob was read, before <paramref name="path"/> is replaced (close
        /// streams on the old archive here).</param>
        /// <returns>The written entries in file order with offsets.</returns>
        public static List<ChunkArchiveEntry> Write(string path, ChunkGrid grid, IEnumerable<ChunkArchiveEntry> entries, Func<ChunkArchiveEntry, byte[]> readBlob,
            Action beforeReplace = null)
        {
            var ordered = new List<ChunkArchiveEntry>(entries);
            ordered.Sort(CompareFileOrder);
            string directory = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = path + ".tmp";
            ulong bakeHash = 0xA5A5_0000_0000_0001UL;
            var crc = new Crc32();
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(new byte[HeaderBytes]);
                for (int i = 0; i < ordered.Count; i++)
                {
                    ChunkArchiveEntry e = ordered[i];
                    byte[] blob = readBlob(e);
                    if (blob == null || blob.Length != e.Length)
                    {
                        throw new InvalidDataException($"Blob of {e.Chunk} layer {e.Layer} is missing or has the wrong length.");
                    }

                    e.Offset = stream.Position;
                    e.Checksum = BlobChecksum(blob, blob.Length);
                    ordered[i] = e;
                    writer.Write(blob);
                    bakeHash = (bakeHash ^ crc.Compute(blob)) * 0x100000001B3UL + (ulong)e.Length;
                }

                long indexOffset = stream.Position;
                byte[] index = new byte[ordered.Count * EntryBytes];
                for (int i = 0; i < ordered.Count; i++)
                {
                    ChunkArchiveEntry e = ordered[i];
                    int o = i * EntryBytes;
                    WriteInt(index, o, e.Chunk.X);
                    WriteInt(index, o + 4, e.Chunk.Z);
                    WriteInt(index, o + 8, e.Layer);
                    WriteInt(index, o + 12, e.RawLength);
                    WriteLong(index, o + 16, e.Offset);
                    WriteInt(index, o + 24, e.Length);
                    WriteInt(index, o + 28, (int)e.Checksum);
                }

                writer.Write(index);
                stream.Position = 0;
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(FlagBlobChecksums);
                writer.Write(grid.VoxelSize);
                writer.Write(grid.BrickShift);
                writer.Write(grid.ChunkBricks);
                writer.Write(ordered.Count);
                writer.Write(indexOffset);
                writer.Write(index.Length);
                writer.Write(crc.Compute(index));
                writer.Write(bakeHash);
                writer.Flush();
                stream.Flush(true);
            }

            beforeReplace?.Invoke();
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            File.Move(temp, path);
            return ordered;
        }

        /// <summary>File order: chunk Morton code, then layer.</summary>
        public static int CompareFileOrder(ChunkArchiveEntry a, ChunkArchiveEntry b)
        {
            int c = a.Chunk.MortonCode.CompareTo(b.Chunk.MortonCode);
            return c != 0 ? c : a.Layer.CompareTo(b.Layer);
        }

        private static long Key(ChunkCoord chunk, int layer) => ((long)chunk.X << 40) ^ ((long)(chunk.Z & 0xFFFFF) << 20) ^ (layer & 0xFFFFF);

        private static void WriteInt(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        private static void WriteLong(byte[] buffer, int offset, long value)
        {
            WriteInt(buffer, offset, (int)value);
            WriteInt(buffer, offset + 4, (int)(value >> 32));
        }
    }

    /// <summary>Where baked archives live (DECISIONS.md T16-5).</summary>
    public static class ArchivePaths
    {
        /// <summary>File name of the archive inside the editor bake cache.</summary>
        public const string ArchiveFileName = "world.lpwa";

        /// <summary>Folder under <c>StreamingAssets</c> that builds copy archives into (T-22).</summary>
        public const string StreamingFolder = "LowPolyWorldbuilder";

        /// <summary>Editor bake cache of a world: <c>&lt;project&gt;/Library/LowPolyWorldbuilder/&lt;worldGuid&gt;/</c>.</summary>
        public static string EditorCacheFolder(string worldGuid)
        {
            string project = System.IO.Path.GetDirectoryName(Application.dataPath) ?? ".";
            return System.IO.Path.Combine(project, "Library", "LowPolyWorldbuilder", worldGuid);
        }

        /// <summary>The archive in the editor bake cache.</summary>
        public static string EditorArchive(string worldGuid) => System.IO.Path.Combine(EditorCacheFolder(worldGuid), ArchiveFileName);

        /// <summary>The archive in a player build: <c>StreamingAssets/LowPolyWorldbuilder/&lt;worldGuid&gt;.lpwa</c>.</summary>
        public static string PlayerArchive(string worldGuid) => System.IO.Path.Combine(Application.streamingAssetsPath, StreamingFolder, worldGuid + ".lpwa");

        /// <summary>The archive a world loads from: the bake cache in the editor, StreamingAssets in a player.</summary>
        public static string Resolve(string worldGuid)
        {
#if UNITY_EDITOR
            return EditorArchive(worldGuid);
#else
            return PlayerArchive(worldGuid);
#endif
        }
    }
}
