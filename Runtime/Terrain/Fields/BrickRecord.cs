using System;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>Storage state of a brick.</summary>
    public enum BrickState : byte
    {
        /// <summary>No data: every voxel has the field's default value for that brick (air, or solid below the ground level).</summary>
        Absent = 0,

        /// <summary>Every voxel has the same value, stored once.</summary>
        Uniform = 1,

        /// <summary>At least one channel (distance or material) is stored per voxel.</summary>
        Dense = 2,
    }

    /// <summary>How the material channel of a brick is stored (DECISIONS.md T02-3).</summary>
    public enum MaterialEncoding : byte
    {
        /// <summary>One value for the whole brick, held in <see cref="BrickRecord.Uniform"/>.</summary>
        Uniform = 0,

        /// <summary>A palette of up to <see cref="FieldConstants.PaletteCapacity"/> values plus a 4-bit index per voxel.</summary>
        Palette = 1,

        /// <summary>A packed 32-bit material value per voxel.</summary>
        Raw = 2,
    }

    /// <summary>
    /// Entry of the brick table. Blittable; jobs read it through <see cref="FieldSnapshot"/>.
    /// Distance and material are separate channels, each uniform or stored per voxel (x fastest, then y, then z).
    /// </summary>
    public struct BrickRecord
    {
        /// <summary>Brick coordinate.</summary>
        public int3 Coord;

        /// <summary>
        /// Uniform values: the distance is valid while <see cref="Distances"/> is zero, the material bytes while
        /// <see cref="Encoding"/> is <see cref="MaterialEncoding.Uniform"/>.
        /// </summary>
        public Voxel Uniform;

        /// <summary>Pointer to BrickSize³ quantised distances (<c>short</c>), or zero when the distance is uniform.</summary>
        public IntPtr Distances;

        /// <summary>
        /// Material block: for <see cref="MaterialEncoding.Palette"/> a <c>uint</c>[16] palette followed by BrickSize³
        /// 4-bit indices (two per byte, low nibble first); for <see cref="MaterialEncoding.Raw"/> BrickSize³ <c>uint</c>
        /// values. Zero when uniform.
        /// </summary>
        public IntPtr Materials;

        /// <summary>Encoding of the material channel.</summary>
        public MaterialEncoding Encoding;

        /// <summary>Used palette entries when <see cref="Encoding"/> is <see cref="MaterialEncoding.Palette"/>.</summary>
        public byte PaletteCount;

        /// <summary>Uniform when both channels are uniform, otherwise Dense.</summary>
        public BrickState State => Distances == IntPtr.Zero && Materials == IntPtr.Zero ? BrickState.Uniform : BrickState.Dense;
    }
}
