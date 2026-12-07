using System;

namespace LowPolyWorldbuilder.Data
{
    /// <summary>
    /// CRC-32 (IEEE 802.3, the zip/PNG polynomial). The lookup table belongs to the instance (no static state, PK-04);
    /// keep one instance per owner.
    /// </summary>
    public sealed class Crc32
    {
        private readonly uint[] _table = new uint[256];

        /// <summary>Creates the lookup table.</summary>
        public Crc32()
        {
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                }

                _table[i] = c;
            }
        }

        /// <summary>CRC-32 of a byte range.</summary>
        public uint Compute(ReadOnlySpan<byte> data)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < data.Length; i++)
            {
                crc = _table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            }

            return crc ^ 0xFFFFFFFFu;
        }
    }
}
