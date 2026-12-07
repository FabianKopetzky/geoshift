using System;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>Storage state of a brick.</summary>
    public enum BrickState : byte
    {
        /// <summary>No data: every voxel is <see cref="FieldConstants.Air"/>.</summary>
        Absent = 0,

        /// <summary>Every voxel has the same value, stored once.</summary>
        Uniform = 1,

        /// <summary>One voxel array of BrickSize³ entries.</summary>
        Dense = 2,
    }

    /// <summary>Entry of the brick table. Blittable; jobs read it through <see cref="FieldSnapshot"/>.</summary>
    public struct BrickRecord
    {
        /// <summary>Brick coordinate.</summary>
        public int3 Coord;

        /// <summary>Value of every voxel when the brick is uniform.</summary>
        public Voxel Uniform;

        /// <summary>Pointer to BrickSize³ voxels (x fastest, then y, then z) when dense; zero when uniform.</summary>
        public IntPtr Dense;

        /// <summary>Uniform or Dense.</summary>
        public BrickState State => Dense == IntPtr.Zero ? BrickState.Uniform : BrickState.Dense;
    }
}
