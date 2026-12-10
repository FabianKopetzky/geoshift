using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// One foliage instance in 24 bytes (FO-30). Foliage never becomes GameObjects: authoring tiles, files, bake blobs
    /// and (from T-24) the renderer all work on arrays of this struct.
    /// </summary>
    /// <remarks>
    /// <para>Layout (fields ordered so no padding is needed): rotation (smallest-three quaternion, 2 + 3 × 10 bits),
    /// seed, attachment normal (octahedral, 2 × 16 bits), position (3 × 16 bits, quantised by the owner's
    /// <see cref="FoliageQuantizer"/>), type and variant (12 + 4 bits), scale (3 × 8 bits, logarithmic) and flags.</para>
    /// <para><see cref="Seed"/> is random per instance and also its stable ID within its storage tile.</para>
    /// </remarks>
    [StructLayout(LayoutKind.Sequential)]
    public struct FoliageInstance : IEquatable<FoliageInstance>
    {
        /// <summary>Size in bytes.</summary>
        public const int Size = 24;

        /// <summary>Bits of <see cref="TypeVariant"/> that hold the variant.</summary>
        public const int VariantBits = 4;

        /// <summary>Most variants per type (16).</summary>
        public const int MaxVariants = 1 << VariantBits;

        /// <summary>Most types per world (4096).</summary>
        public const int MaxTypes = 1 << (16 - VariantBits);

        /// <summary>Bits 0 to 4 of <see cref="Flags"/>: ground material index.</summary>
        public const byte GroundMaterialMask = 0x1F;

        /// <summary>Packed rotation (<see cref="FoliagePacking.PackRotation"/>).</summary>
        public uint Rotation;

        /// <summary>Random per instance; also the stable instance ID within its tile.</summary>
        public uint Seed;

        /// <summary>Surface attachment direction (<see cref="FoliagePacking.PackNormal"/>), used to re-snap after terrain edits.</summary>
        public uint PackedNormal;

        /// <summary>Quantised position X.</summary>
        public ushort PositionX;

        /// <summary>Quantised position Y.</summary>
        public ushort PositionY;

        /// <summary>Quantised position Z.</summary>
        public ushort PositionZ;

        /// <summary>Type ID (high 12 bits) and variant index (low 4 bits).</summary>
        public ushort TypeVariant;

        /// <summary>Packed scale X (<see cref="FoliagePacking.PackScale"/>).</summary>
        public byte ScaleX;

        /// <summary>Packed scale Y.</summary>
        public byte ScaleY;

        /// <summary>Packed scale Z.</summary>
        public byte ScaleZ;

        /// <summary>Bits 0 to 4: ground material index; bits 5 to 7: reserved.</summary>
        public byte Flags;

        /// <summary>The type ID: an index into the world's foliage type table.</summary>
        public int TypeId
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => TypeVariant >> VariantBits;
        }

        /// <summary>The variant index within the type.</summary>
        public int Variant
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => TypeVariant & (MaxVariants - 1);
        }

        /// <summary>Ground material index (palette entry under the instance).</summary>
        public int GroundMaterial
        {
            get => Flags & GroundMaterialMask;
            set => Flags = (byte)((Flags & ~GroundMaterialMask) | (value & GroundMaterialMask));
        }

        /// <summary>Quantised position.</summary>
        public int3 QuantizedPosition
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => new int3(PositionX, PositionY, PositionZ);
            set
            {
                PositionX = (ushort)value.x;
                PositionY = (ushort)value.y;
                PositionZ = (ushort)value.z;
            }
        }

        /// <summary>Combines a type ID and a variant index.</summary>
        public static ushort MakeTypeVariant(int typeId, int variant)
        {
            if ((uint)typeId >= MaxTypes || (uint)variant >= MaxVariants)
            {
                throw new ArgumentOutOfRangeException(nameof(typeId), $"Type {typeId} / variant {variant} out of range ({MaxTypes} types, {MaxVariants} variants).");
            }

            return (ushort)((typeId << VariantBits) | variant);
        }

        /// <summary>Unpacked rotation.</summary>
        public quaternion GetRotation() => FoliagePacking.UnpackRotation(Rotation);

        /// <summary>Unpacked scale.</summary>
        public float3 GetScale() => new float3(FoliagePacking.UnpackScale(ScaleX), FoliagePacking.UnpackScale(ScaleY), FoliagePacking.UnpackScale(ScaleZ));

        /// <summary>Unpacked attachment normal.</summary>
        public float3 GetNormal() => FoliagePacking.UnpackNormal(PackedNormal);

        /// <summary>Sets the packed scale.</summary>
        public void SetScale(float3 scale)
        {
            ScaleX = FoliagePacking.PackScale(scale.x);
            ScaleY = FoliagePacking.PackScale(scale.y);
            ScaleZ = FoliagePacking.PackScale(scale.z);
        }

        /// <summary>Canonical order for bake output: type and variant, then seed, then position, then the rest.</summary>
        public static int CompareForBake(in FoliageInstance a, in FoliageInstance b)
        {
            if (a.TypeVariant != b.TypeVariant)
            {
                return a.TypeVariant.CompareTo(b.TypeVariant);
            }

            if (a.Seed != b.Seed)
            {
                return a.Seed.CompareTo(b.Seed);
            }

            if (a.PositionX != b.PositionX)
            {
                return a.PositionX.CompareTo(b.PositionX);
            }

            if (a.PositionZ != b.PositionZ)
            {
                return a.PositionZ.CompareTo(b.PositionZ);
            }

            if (a.PositionY != b.PositionY)
            {
                return a.PositionY.CompareTo(b.PositionY);
            }

            if (a.Rotation != b.Rotation)
            {
                return a.Rotation.CompareTo(b.Rotation);
            }

            if (a.PackedNormal != b.PackedNormal)
            {
                return a.PackedNormal.CompareTo(b.PackedNormal);
            }

            uint sa = (uint)(a.ScaleX | (a.ScaleY << 8) | (a.ScaleZ << 16) | (a.Flags << 24));
            uint sb = (uint)(b.ScaleX | (b.ScaleY << 8) | (b.ScaleZ << 16) | (b.Flags << 24));
            return sa.CompareTo(sb);
        }

        /// <inheritdoc/>
        public bool Equals(FoliageInstance other) =>
            Rotation == other.Rotation && Seed == other.Seed && PackedNormal == other.PackedNormal && PositionX == other.PositionX &&
            PositionY == other.PositionY && PositionZ == other.PositionZ && TypeVariant == other.TypeVariant && ScaleX == other.ScaleX &&
            ScaleY == other.ScaleY && ScaleZ == other.ScaleZ && Flags == other.Flags;

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is FoliageInstance other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => (int)Core.Hash.Hash32(new int4((int)Rotation, (int)Seed, PositionX | (PositionZ << 16), TypeVariant), PackedNormal);

        /// <inheritdoc/>
        public override string ToString() => $"Foliage(type {TypeId}.{Variant}, seed {Seed:X8}, pos {QuantizedPosition})";
    }

    /// <summary>Bake sort order of <see cref="FoliageInstance"/> (<see cref="FoliageInstance.CompareForBake"/>).</summary>
    public struct FoliageBakeOrder : System.Collections.Generic.IComparer<FoliageInstance>
    {
        /// <inheritdoc/>
        public int Compare(FoliageInstance a, FoliageInstance b) => FoliageInstance.CompareForBake(a, b);
    }
}
