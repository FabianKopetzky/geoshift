using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>
    /// One sample of the terrain field (6 bytes): quantised signed distance plus surface material data.
    /// Negative distance means solid. Distances are stored in voxel units, so they are independent of the
    /// world's voxel size.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Voxel : IEquatable<Voxel>
    {
        /// <summary>Quantised signed distance, <see cref="FieldConstants.DistanceScale"/> steps per voxel, clamped to ± <see cref="FieldConstants.MaxDistance"/>.</summary>
        public short Distance;

        /// <summary>Primary palette material index.</summary>
        public byte MatA;

        /// <summary>Secondary palette material index.</summary>
        public byte MatB;

        /// <summary>Blend of <see cref="MatB"/> over <see cref="MatA"/>, 0 to 255.</summary>
        public byte Blend;

        /// <summary>Paintable tint: hue nibble and signed brightness nibble (<c>Terrain.Materials.TintCode</c>); 0 is neutral.</summary>
        public byte Tint;

        /// <summary>Creates a voxel from raw values.</summary>
        public Voxel(short distance, byte matA, byte matB, byte blend, byte tint)
        {
            Distance = distance;
            MatA = matA;
            MatB = matB;
            Blend = blend;
            Tint = tint;
        }

        /// <summary>
        /// Creates a voxel from a distance in voxel units (clamped) and a single material. Fully saturated air
        /// becomes the canonical <see cref="FieldConstants.Air"/> value (no material), so empty space collapses.
        /// </summary>
        public static Voxel FromDistance(float distanceInVoxels, byte material)
        {
            short q = Quantize(distanceInVoxels);
            return q == FieldConstants.MaxQuantizedDistance
                ? FieldConstants.Air
                : new Voxel(q, material, material, 0, FieldConstants.NeutralTint);
        }

        /// <summary>Signed distance in voxel units.</summary>
        public float DistanceVoxels
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Distance * (1f / FieldConstants.DistanceScale);
        }

        /// <summary>True if the sample is inside solid terrain.</summary>
        public bool IsSolid => Distance < 0;

        /// <summary>Converts a distance in voxel units to the stored quantised value (clamped to the band).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static short Quantize(float distanceInVoxels)
        {
            float q = math.round(distanceInVoxels * FieldConstants.DistanceScale);
            return (short)math.clamp(q, -FieldConstants.MaxQuantizedDistance, FieldConstants.MaxQuantizedDistance);
        }

        /// <summary>
        /// The four material bytes packed into a uint (<see cref="MatA"/> lowest, <see cref="Tint"/> highest).
        /// The field stores this channel separately from the distance (DECISIONS.md T02-3).
        /// </summary>
        public uint MaterialBits
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => MatA | ((uint)MatB << 8) | ((uint)Blend << 16) | ((uint)Tint << 24);
        }

        /// <summary>Builds a voxel from a quantised distance and packed <see cref="MaterialBits"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Voxel FromBits(short distance, uint materialBits)
        {
            return new Voxel(distance, (byte)materialBits, (byte)(materialBits >> 8), (byte)(materialBits >> 16), (byte)(materialBits >> 24));
        }

        /// <summary>The six bytes packed into a long, for fast comparisons and hashing.</summary>
        public ulong Packed
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => (ushort)Distance | ((ulong)MatA << 16) | ((ulong)MatB << 24) | ((ulong)Blend << 32) | ((ulong)Tint << 40);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(Voxel other) => Packed == other.Packed;

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is Voxel other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => Packed.GetHashCode();

        /// <inheritdoc/>
        public override string ToString() => $"Voxel(d={DistanceVoxels:F3}, A={MatA}, B={MatB}, blend={Blend}, tint={Tint})";
    }
}
