using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// LZ4 block codec (standard LZ4 block format, no frame) in Burst-compatible unsafe code: deterministic, allocation
    /// free, and fast to decode on worker threads. Used for baked chunk blobs (DECISIONS.md T16-4).
    /// </summary>
    /// <remarks>Both methods can be called from jobs or from managed code (Burst direct call).</remarks>
    [BurstCompile]
    public static unsafe class Lz4
    {
        private const int MinMatch = 4;
        private const int LastLiterals = 5;
        private const int MatchFindLimit = 12;
        private const int HashLog = 12;
        private const int MaxOffset = 65535;

        /// <summary>Largest possible compressed size of <paramref name="length"/> input bytes.</summary>
        public static int MaxCompressedLength(int length) => length + length / 255 + 16;

        /// <summary>
        /// Compresses <paramref name="length"/> bytes from <paramref name="source"/> into <paramref name="destination"/>.
        /// </summary>
        /// <returns>The compressed length, or -1 if <paramref name="capacity"/> is too small
        /// (<see cref="MaxCompressedLength"/> is always enough).</returns>
        [BurstCompile]
        public static int Compress(byte* source, int length, byte* destination, int capacity)
        {
            int* table = stackalloc int[1 << HashLog];
            UnsafeUtility.MemSet(table, 0xFF, sizeof(int) << HashLog);
            int anchor = 0;
            int op = 0;
            int ip = 0;
            int matchStartLimit = length - MatchFindLimit;
            int matchEndLimit = length - LastLiterals;
            int misses = 0;
            while (ip < matchStartLimit)
            {
                uint sequence = Read32(source + ip);
                int h = (int)((sequence * 2654435761u) >> (32 - HashLog));
                int candidate = table[h];
                table[h] = ip;
                if (candidate < 0 || ip - candidate > MaxOffset || Read32(source + candidate) != sequence)
                {
                    ip += 1 + (misses++ >> 6);
                    continue;
                }

                misses = 0;
                int matchLength = MinMatch;
                while (ip + matchLength < matchEndLimit && source[candidate + matchLength] == source[ip + matchLength])
                {
                    matchLength++;
                }

                int literals = ip - anchor;
                if (op + 1 + literals + literals / 255 + 1 + 2 + matchLength / 255 + 1 > capacity)
                {
                    return -1;
                }

                byte* token = destination + op++;
                *token = 0;
                op = WriteLength(destination, op, literals, token, 4);
                UnsafeUtility.MemCpy(destination + op, source + anchor, literals);
                op += literals;
                int offset = ip - candidate;
                destination[op++] = (byte)offset;
                destination[op++] = (byte)(offset >> 8);
                op = WriteLength(destination, op, matchLength - MinMatch, token, 0);
                ip += matchLength;
                anchor = ip;
                if (ip < matchStartLimit)
                {
                    uint seq2 = Read32(source + ip - 2);
                    table[(int)((seq2 * 2654435761u) >> (32 - HashLog))] = ip - 2;
                }
            }

            int last = length - anchor;
            if (op + 1 + last + last / 255 + 1 > capacity)
            {
                return -1;
            }

            byte* lastToken = destination + op++;
            *lastToken = 0;
            op = WriteLength(destination, op, last, lastToken, 4);
            UnsafeUtility.MemCpy(destination + op, source + anchor, last);
            return op + last;
        }

        /// <summary>Decompresses an LZ4 block.</summary>
        /// <returns>The decompressed length, or -1 if the input is malformed or does not fit into <paramref name="capacity"/>.</returns>
        [BurstCompile]
        public static int Decompress(byte* source, int length, byte* destination, int capacity)
        {
            int ip = 0;
            int op = 0;
            while (ip < length)
            {
                int token = source[ip++];
                int literals = token >> 4;
                if (literals == 15)
                {
                    int b;
                    do
                    {
                        if (ip >= length)
                        {
                            return -1;
                        }

                        b = source[ip++];
                        literals += b;
                    }
                    while (b == 255);
                }

                if (ip + literals > length || op + literals > capacity)
                {
                    return -1;
                }

                UnsafeUtility.MemCpy(destination + op, source + ip, literals);
                ip += literals;
                op += literals;
                if (ip >= length)
                {
                    break; // the last sequence has literals only
                }

                if (ip + 2 > length)
                {
                    return -1;
                }

                int offset = source[ip] | (source[ip + 1] << 8);
                ip += 2;
                if (offset == 0 || offset > op)
                {
                    return -1;
                }

                int matchLength = token & 15;
                if (matchLength == 15)
                {
                    int b;
                    do
                    {
                        if (ip >= length)
                        {
                            return -1;
                        }

                        b = source[ip++];
                        matchLength += b;
                    }
                    while (b == 255);
                }

                matchLength += MinMatch;
                if (op + matchLength > capacity)
                {
                    return -1;
                }

                byte* from = destination + op - offset;
                byte* to = destination + op;
                if (offset >= matchLength)
                {
                    UnsafeUtility.MemCpy(to, from, matchLength);
                }
                else
                {
                    for (int i = 0; i < matchLength; i++)
                    {
                        to[i] = from[i];
                    }
                }

                op += matchLength;
            }

            return op;
        }

        private static int WriteLength(byte* destination, int op, int value, byte* token, int shift)
        {
            if (value < 15)
            {
                *token |= (byte)(value << shift);
                return op;
            }

            *token |= (byte)(15 << shift);
            value -= 15;
            while (value >= 255)
            {
                destination[op++] = 255;
                value -= 255;
            }

            destination[op++] = (byte)value;
            return op;
        }

        private static uint Read32(byte* p) => (uint)(p[0] | (p[1] << 8) | (p[2] << 16) | (p[3] << 24));
    }
}
