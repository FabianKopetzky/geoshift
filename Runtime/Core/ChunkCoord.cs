using System;
using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Coordinate of a runtime chunk column on the XZ plane, anchored at the world origin. Negative values are valid.
    /// The chunk size itself is owned by <c>Streaming.ChunkGrid</c> (T-16).
    /// </summary>
    [Serializable]
    public readonly struct ChunkCoord : IEquatable<ChunkCoord>
    {
        /// <summary>Chunk index along X and Z.</summary>
        public readonly int2 Value;

        /// <summary>Creates a coordinate from X and Z indices.</summary>
        public ChunkCoord(int x, int z)
        {
            Value = new int2(x, z);
        }

        /// <summary>Creates a coordinate from an (x, z) pair.</summary>
        public ChunkCoord(int2 value)
        {
            Value = value;
        }

        /// <summary>Chunk index along X.</summary>
        public int X => Value.x;

        /// <summary>Chunk index along Z.</summary>
        public int Z => Value.y;

        /// <summary>Chunk containing a world position for the given chunk size.</summary>
        /// <param name="world">World position in metres (Y is ignored).</param>
        /// <param name="chunkSize">Chunk edge length in metres.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ChunkCoord FromWorld(float3 world, float chunkSize) =>
            new ChunkCoord((int2)math.floor(world.xz / chunkSize));

        /// <summary>World-space XZ position of the chunk's minimum corner.</summary>
        public float2 WorldMin(float chunkSize) => (float2)Value * chunkSize;

        /// <summary>Neighbouring coordinate offset by (dx, dz).</summary>
        public ChunkCoord Offset(int dx, int dz) => new ChunkCoord(Value + new int2(dx, dz));

        /// <summary>Morton code, for stable spatial ordering.</summary>
        public ulong MortonCode => Morton.EncodeSigned2(Value);

        /// <inheritdoc/>
        public bool Equals(ChunkCoord other) => Value.Equals(other.Value);

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is ChunkCoord other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => (int)Hash.Hash32(Value, 0u);

        /// <summary>Equality operator.</summary>
        public static bool operator ==(ChunkCoord a, ChunkCoord b) => a.Equals(b);

        /// <summary>Inequality operator.</summary>
        public static bool operator !=(ChunkCoord a, ChunkCoord b) => !a.Equals(b);

        /// <inheritdoc/>
        public override string ToString() => $"Chunk({Value.x}, {Value.y})";
    }
}
