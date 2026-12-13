using System;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Maps;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// Reads and writes the always-resident marker section of a baked archive (T-34): one LZ4 blob under
    /// <see cref="BakeLayers.Markers"/> at chunk (0, 0).
    /// </summary>
    internal static class MarkerArchive
    {
        /// <summary>The chunk key the marker blob is stored under.</summary>
        public static ChunkCoord Key => new ChunkCoord(0, 0);

        /// <summary>Compresses a set for the archive.</summary>
        public static unsafe byte[] Compress(MapMarkerSet set, out int rawLength)
        {
            byte[] raw = set.ToBytes();
            rawLength = raw.Length;
            var output = new byte[Lz4.MaxCompressedLength(raw.Length)];
            int size;
            fixed (byte* src = raw)
            fixed (byte* dst = output)
            {
                size = Lz4.Compress(src, raw.Length, dst, output.Length);
            }

            Array.Resize(ref output, size);
            return output;
        }

        /// <summary>Reads the authored markers of an archive; an archive without markers gives an empty set. Safe on a background thread.</summary>
        public static unsafe MapMarkerSet Load(ChunkArchive archive)
        {
            if (archive == null || !archive.TryGetEntry(Key, BakeLayers.Markers, out ChunkArchiveEntry e))
            {
                return new MapMarkerSet();
            }

            var compressed = new byte[e.Length];
            using (var stream = new FileStream(archive.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                stream.Position = e.Offset;
                int read = 0;
                while (read < e.Length)
                {
                    int n = stream.Read(compressed, read, e.Length - read);
                    if (n <= 0)
                    {
                        throw new InvalidDataException("The marker section of the archive is truncated.");
                    }

                    read += n;
                }
            }

            var raw = new byte[e.RawLength];
            int length;
            fixed (byte* src = compressed)
            fixed (byte* dst = raw)
            {
                length = Lz4.Decompress(src, e.Length, dst, e.RawLength);
            }

            if (length != e.RawLength)
            {
                throw new InvalidDataException("The marker section of the archive does not decompress.");
            }

            return MapMarkerSet.FromBytes(raw);
        }
    }
}
