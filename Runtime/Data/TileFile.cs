using System;
using System.IO;
using System.IO.Compression;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Data
{
    /// <summary>
    /// Binary terrain tile file (<c>tile_x_z.lpwt</c>, Implementation Tickets 3.6).
    /// </summary>
    /// <remarks>
    /// <para>Header (16 bytes, never changes): magic "LPWT", format version (ushort), reserved (ushort), CRC-32 of the
    /// body, body length.</para>
    /// <para>Body (version 1): tile x, tile z, brick shift, brick count; a brick table with coordinate (3 × int), flags
    /// (byte, 3 padding bytes), blob offset from the body start, compressed length and raw length; then one
    /// Deflate-compressed blob per brick. Single bricks can be read without decompressing the others.</para>
    /// </remarks>
    public static class TileFile
    {
        /// <summary>"LPWT" in little-endian byte order.</summary>
        public const uint Magic = 0x5457504C;

        /// <summary>Current body format version.</summary>
        public const int CurrentVersion = 1;

        /// <summary>Header size in bytes.</summary>
        public const int HeaderSize = 16;

        private const int BodyHeaderSize = 16;
        private const int TableEntrySize = 28;

        /// <summary>Encodes a tile into a complete file (header and body) at the given version.</summary>
        public static byte[] Write(TileData tile, Crc32 crc, int version = CurrentVersion)
        {
            byte[] body = WriteBody(tile);
            return Wrap(Magic, version, body, crc);
        }

        /// <summary>Builds a file from a body: adds the header with version and checksum.</summary>
        public static byte[] Wrap(uint magic, int version, byte[] body, Crc32 crc)
        {
            var file = new byte[HeaderSize + body.Length];
            using (var writer = new BinaryWriter(new MemoryStream(file)))
            {
                writer.Write(magic);
                writer.Write((ushort)version);
                writer.Write((ushort)0);
                writer.Write(crc.Compute(body));
                writer.Write(body.Length);
            }

            Buffer.BlockCopy(body, 0, file, HeaderSize, body.Length);
            return file;
        }

        /// <summary>Checks the header and checksum and upgrades the body to the current version.</summary>
        /// <exception cref="InvalidDataException">Wrong magic, truncated file or checksum mismatch.</exception>
        public static byte[] Unwrap(byte[] file, uint magic, Crc32 crc, FormatRegistry registry, out int fileVersion)
        {
            if (file.Length < HeaderSize)
            {
                throw new InvalidDataException("File too short.");
            }

            using (var reader = new BinaryReader(new MemoryStream(file, 0, HeaderSize)))
            {
                if (reader.ReadUInt32() != magic)
                {
                    throw new InvalidDataException("Wrong file type.");
                }

                fileVersion = reader.ReadUInt16();
                reader.ReadUInt16();
                uint checksum = reader.ReadUInt32();
                int length = reader.ReadInt32();
                if (length != file.Length - HeaderSize)
                {
                    throw new InvalidDataException("Truncated file.");
                }

                var body = new byte[length];
                Buffer.BlockCopy(file, HeaderSize, body, 0, length);
                if (crc.Compute(body) != checksum)
                {
                    throw new InvalidDataException("Checksum mismatch.");
                }

                return registry.MigrateToCurrent(magic, fileVersion, body);
            }
        }

        /// <summary>Decodes a complete file (checksum verified, migrated to the current version).</summary>
        public static TileData Read(byte[] file, Crc32 crc, FormatRegistry registry)
        {
            byte[] body = Unwrap(file, Magic, crc, registry, out _);
            return ReadBody(body);
        }

        /// <summary>Reads one brick from a current-version body without decompressing the others.</summary>
        /// <returns>False if the tile does not contain the brick.</returns>
        public static bool TryReadBrick(byte[] body, int3 coord, out TileBrick brick)
        {
            using (var reader = new BinaryReader(new MemoryStream(body)))
            {
                reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadInt32();
                int count = reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    var c = new int3(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                    byte flags = reader.ReadByte();
                    reader.ReadBytes(3);
                    int offset = reader.ReadInt32();
                    int compressed = reader.ReadInt32();
                    int raw = reader.ReadInt32();
                    if (c.Equals(coord))
                    {
                        brick = new TileBrick { Coord = c, Flags = flags, Payload = Inflate(body, offset, compressed, raw) };
                        return true;
                    }
                }
            }

            brick = default;
            return false;
        }

        private static byte[] WriteBody(TileData tile)
        {
            var blobs = new byte[tile.Bricks.Count][];
            int offset = BodyHeaderSize + tile.Bricks.Count * TableEntrySize;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(tile.Tile.x);
                writer.Write(tile.Tile.y);
                writer.Write(tile.BrickShift);
                writer.Write(tile.Bricks.Count);
                for (int i = 0; i < tile.Bricks.Count; i++)
                {
                    TileBrick b = tile.Bricks[i];
                    blobs[i] = Deflate(b.Payload);
                    writer.Write(b.Coord.x);
                    writer.Write(b.Coord.y);
                    writer.Write(b.Coord.z);
                    writer.Write(b.Flags);
                    writer.Write((byte)0);
                    writer.Write((byte)0);
                    writer.Write((byte)0);
                    writer.Write(offset);
                    writer.Write(blobs[i].Length);
                    writer.Write(b.Payload.Length);
                    offset += blobs[i].Length;
                }

                foreach (byte[] blob in blobs)
                {
                    writer.Write(blob);
                }

                writer.Flush();
                return stream.ToArray();
            }
        }

        private static TileData ReadBody(byte[] body)
        {
            using (var reader = new BinaryReader(new MemoryStream(body)))
            {
                var tile = new TileData { Tile = new int2(reader.ReadInt32(), reader.ReadInt32()), BrickShift = reader.ReadInt32() };
                int count = reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    var coord = new int3(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                    byte flags = reader.ReadByte();
                    reader.ReadBytes(3);
                    int offset = reader.ReadInt32();
                    int compressed = reader.ReadInt32();
                    int raw = reader.ReadInt32();
                    tile.Bricks.Add(new TileBrick { Coord = coord, Flags = flags, Payload = Inflate(body, offset, compressed, raw) });
                }

                return tile;
            }
        }

        private static byte[] Deflate(byte[] raw)
        {
            using (var output = new MemoryStream())
            {
                using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, true))
                {
                    deflate.Write(raw, 0, raw.Length);
                }

                return output.ToArray();
            }
        }

        private static byte[] Inflate(byte[] source, int offset, int length, int rawLength)
        {
            var result = new byte[rawLength];
            using (var deflate = new DeflateStream(new MemoryStream(source, offset, length), CompressionMode.Decompress))
            {
                int read = 0;
                while (read < rawLength)
                {
                    int n = deflate.Read(result, read, rawLength - read);
                    if (n == 0)
                    {
                        throw new InvalidDataException("Brick blob ended early.");
                    }

                    read += n;
                }
            }

            return result;
        }
    }
}
