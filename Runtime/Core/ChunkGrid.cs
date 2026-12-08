using System;
using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// The runtime chunk grid (CH-01 to CH-04): converts between world positions, chunk columns and vertical sections.
    /// Blittable, so jobs can use it.
    /// </summary>
    /// <remarks>
    /// <para>A chunk is an XZ column over the whole height of the world, anchored at the world origin (negative
    /// coordinates are valid). It is split into cubic <b>sections</b> of the same edge length (DECISIONS.md T16-1).</para>
    /// <para>A chunk is a whole number of bricks, so a chunk size is rounded to whole bricks, the same way tiles are
    /// (DECISIONS.md T06-2, T16-2). At 1 m voxels and 8³ bricks every size that is a multiple of 8 m is exact.</para>
    /// <para>Lives in <c>Core</c> rather than <c>Streaming</c> because the bake (<c>Baking</c>), which may not reference
    /// <c>Streaming</c>, needs the same math (DECISIONS.md T16-2).</para>
    /// </remarks>
    [Serializable]
    public struct ChunkGrid : IEquatable<ChunkGrid>
    {
        /// <summary>Smallest chunk size the editor offers, in metres (CH-02).</summary>
        public const float MinChunkSize = 16f;

        /// <summary>Largest chunk size the editor offers, in metres (CH-02).</summary>
        public const float MaxChunkSize = 512f;

        /// <summary>Default chunk size in metres (CH-02).</summary>
        public const float DefaultChunkSize = 64f;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>log2 of the brick edge length in voxels.</summary>
        public int BrickShift;

        /// <summary>Chunk (and section) edge length in bricks.</summary>
        public int ChunkBricks;

        /// <summary>Creates a grid whose chunk size is <paramref name="chunkSize"/> metres rounded to whole bricks.</summary>
        public ChunkGrid(float voxelSize, int brickShift, float chunkSize)
        {
            if (!(voxelSize > 0f))
            {
                throw new ArgumentOutOfRangeException(nameof(voxelSize));
            }

            VoxelSize = voxelSize;
            BrickShift = brickShift;
            float brickWorld = (1 << brickShift) * voxelSize;
            ChunkBricks = math.max(1, (int)math.round(chunkSize / brickWorld));
        }

        /// <summary>Creates a grid from an exact chunk size in bricks.</summary>
        public static ChunkGrid FromBricks(float voxelSize, int brickShift, int chunkBricks)
        {
            return new ChunkGrid { VoxelSize = voxelSize, BrickShift = brickShift, ChunkBricks = math.max(1, chunkBricks) };
        }

        /// <summary>Brick edge length in voxels.</summary>
        public int BrickSize => 1 << BrickShift;

        /// <summary>Brick edge length in metres.</summary>
        public float BrickWorldSize => BrickSize * VoxelSize;

        /// <summary>Chunk edge length in voxels.</summary>
        public int ChunkVoxels => ChunkBricks << BrickShift;

        /// <summary>Chunk (and section) edge length in metres.</summary>
        public float ChunkWorldSize => ChunkVoxels * VoxelSize;

        /// <summary>Chunk column containing a world position.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ChunkCoord WorldToChunk(float3 world) => new ChunkCoord((int2)math.floor(world.xz / ChunkWorldSize));

        /// <summary>Section index containing a world height.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int WorldToSection(float y) => (int)math.floor(y / ChunkWorldSize);

        /// <summary>Chunk column containing a brick.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ChunkCoord BrickToChunk(int3 brick) => new ChunkCoord(CoordMath.FloorDiv(brick.xz, ChunkBricks));

        /// <summary>Section index containing a brick.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int BrickToSection(int brickY) => CoordMath.FloorDiv(brickY, ChunkBricks);

        /// <summary>First brick of a section (its minimum corner).</summary>
        public int3 SectionBrickMin(ChunkCoord chunk, int section) => new int3(chunk.X, section, chunk.Z) * ChunkBricks;

        /// <summary>First brick column (x, z) of a chunk.</summary>
        public int2 ChunkBrickMin(ChunkCoord chunk) => chunk.Value * ChunkBricks;

        /// <summary>World position of a section's minimum corner.</summary>
        public float3 SectionOrigin(ChunkCoord chunk, int section) => (float3)new int3(chunk.X, section, chunk.Z) * ChunkWorldSize;

        /// <summary>World-space XZ rectangle of a chunk (min x, min z, max x, max z).</summary>
        public float4 ChunkRect(ChunkCoord chunk)
        {
            float size = ChunkWorldSize;
            return new float4((float2)chunk.Value * size, (float2)(chunk.Value + 1) * size);
        }

        /// <summary>World bounds of a section.</summary>
        public Aabb SectionBounds(ChunkCoord chunk, int section)
        {
            float3 min = SectionOrigin(chunk, section);
            return new Aabb(min, min + ChunkWorldSize);
        }

        /// <summary>Horizontal distance from a point to the nearest point of a chunk's column (0 inside).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float DistanceToChunk(float2 xz, ChunkCoord chunk)
        {
            float4 rect = ChunkRect(chunk);
            float2 d = math.max(math.max(rect.xy - xz, xz - rect.zw), 0f);
            return math.length(d);
        }

        /// <summary>Inclusive range of chunks whose column comes within <paramref name="radius"/> of a point.</summary>
        public void ChunksInRadius(float2 xz, float radius, out int2 min, out int2 max)
        {
            float size = ChunkWorldSize;
            min = (int2)math.floor((xz - radius) / size);
            max = (int2)math.floor((xz + radius) / size);
        }

        /// <summary>
        /// Inclusive range of chunks whose bake reads a brick: meshing a chunk reads one brick around its columns
        /// (two voxels below, one above, DECISIONS.md T03-1), so a brick on a chunk border affects the neighbour too.
        /// </summary>
        public void AffectedChunks(int3 brick, out int2 min, out int2 max)
        {
            min = CoordMath.FloorDiv(brick.xz - 1, ChunkBricks);
            max = CoordMath.FloorDiv(brick.xz + 1, ChunkBricks);
        }

        /// <summary>The 8 neighbours plus the chunk itself are <c>chunk.Offset(dx, dz)</c> for dx, dz in -1..1.</summary>
        public static ChunkCoord Neighbour(ChunkCoord chunk, int dx, int dz) => chunk.Offset(dx, dz);

        /// <inheritdoc/>
        public bool Equals(ChunkGrid other) => VoxelSize.Equals(other.VoxelSize) && BrickShift == other.BrickShift && ChunkBricks == other.ChunkBricks;

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is ChunkGrid other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => (int)Hash.Hash32(new int3(math.asint(VoxelSize), BrickShift, ChunkBricks), 0u);

        /// <inheritdoc/>
        public override string ToString() => $"ChunkGrid({ChunkWorldSize} m, {ChunkBricks} bricks)";
    }
}
