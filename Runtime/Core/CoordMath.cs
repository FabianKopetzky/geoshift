using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Integer coordinate math that is correct for negative values, plus conversions between world positions,
    /// voxel coordinates and brick coordinates (Implementation Tickets 3.1). Burst compatible.
    /// </summary>
    /// <remarks>Never use <c>/</c> or <c>%</c> on coordinates that can be negative: they truncate toward zero.</remarks>
    public static class CoordMath
    {
        /// <summary>Division rounding toward negative infinity: <c>FloorDiv(-1, 32) == -1</c>.</summary>
        /// <param name="a">Dividend.</param>
        /// <param name="b">Divisor, not zero.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int FloorDiv(int a, int b)
        {
            int q = a / b;
            return (a % b != 0) && ((a < 0) != (b < 0)) ? q - 1 : q;
        }

        /// <summary>Component-wise <see cref="FloorDiv(int, int)"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int2 FloorDiv(int2 a, int b) => new int2(FloorDiv(a.x, b), FloorDiv(a.y, b));

        /// <summary>Component-wise <see cref="FloorDiv(int, int)"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int3 FloorDiv(int3 a, int b) => new int3(FloorDiv(a.x, b), FloorDiv(a.y, b), FloorDiv(a.z, b));

        /// <summary>Modulo with the sign of the divisor: <c>FloorMod(-1, 32) == 31</c>. Satisfies <c>a == FloorDiv(a, b) * b + FloorMod(a, b)</c>.</summary>
        /// <param name="a">Dividend.</param>
        /// <param name="b">Divisor, not zero.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int FloorMod(int a, int b)
        {
            int m = a % b;
            return m != 0 && ((m < 0) != (b < 0)) ? m + b : m;
        }

        /// <summary>Component-wise <see cref="FloorMod(int, int)"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int2 FloorMod(int2 a, int b) => new int2(FloorMod(a.x, b), FloorMod(a.y, b));

        /// <summary>Component-wise <see cref="FloorMod(int, int)"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int3 FloorMod(int3 a, int b) => new int3(FloorMod(a.x, b), FloorMod(a.y, b), FloorMod(a.z, b));

        /// <summary>Floor division by a power of two (<c>2^shift</c>) using an arithmetic shift. Fastest form for brick math.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int3 FloorDivPow2(int3 a, int shift) => a >> shift;

        /// <summary>Floor modulo by a power of two (<c>mask = 2^shift - 1</c>) using a bit mask. Correct for negative values.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int3 FloorModPow2(int3 a, int mask) => a & mask;

        /// <summary>Voxel whose cell contains the world position (floor).</summary>
        /// <param name="world">World position in metres.</param>
        /// <param name="voxelSize">Voxel edge length in metres.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int3 WorldToVoxelFloor(float3 world, float voxelSize) => (int3)math.floor(world / voxelSize);

        /// <summary>Voxel sample nearest to the world position.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int3 WorldToVoxelRound(float3 world, float voxelSize) => (int3)math.floor(world / voxelSize + 0.5f);

        /// <summary>World position of a voxel sample (voxel × voxel size).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float3 VoxelToWorld(int3 voxel, float voxelSize) => (float3)voxel * voxelSize;

        /// <summary>Brick containing a voxel.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int3 VoxelToBrick(int3 voxel, int brickSize) => FloorDiv(voxel, brickSize);

        /// <summary>First (minimum) voxel of a brick.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int3 BrickToVoxel(int3 brick, int brickSize) => brick * brickSize;

        /// <summary>Position of a voxel inside its brick, each component in <c>[0, brickSize)</c>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int3 VoxelToLocal(int3 voxel, int brickSize) => FloorMod(voxel, brickSize);

        /// <summary>Linear index of a local voxel position (x fastest, then y, then z).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int LocalToIndex(int3 local, int size) => local.x + size * (local.y + size * local.z);

        /// <summary>Inverse of <see cref="LocalToIndex"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int3 IndexToLocal(int index, int size)
        {
            int x = index % size;
            int yz = index / size;
            return new int3(x, yz % size, yz / size);
        }
    }
}
