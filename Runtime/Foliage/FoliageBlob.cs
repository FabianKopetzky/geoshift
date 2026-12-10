using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>Header of a baked foliage chunk (64 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FoliageBlobHeader
    {
        /// <summary>"LPFB" in little-endian byte order.</summary>
        public const uint MagicValue = 0x4246504C;

        /// <summary>Current blob version.</summary>
        public const ushort CurrentVersion = 1;

        /// <summary>Header size in bytes.</summary>
        public const int Size = 64;

        /// <summary><see cref="MagicValue"/>.</summary>
        public uint Magic;

        /// <summary>Blob version.</summary>
        public ushort Version;

        /// <summary>Reserved (0).</summary>
        public ushort Reserved;

        /// <summary>Number of instances.</summary>
        public int InstanceCount;

        /// <summary>Number of runs.</summary>
        public int RunCount;

        /// <summary>World position of quantised (0, 0, 0): the chunk's corner and the lowest instance's whole metre.</summary>
        public float3 Origin;

        /// <summary>Metres per position step on X and Z.</summary>
        public float StepXZ;

        /// <summary>Metres per position step on Y.</summary>
        public float StepY;

        /// <summary>Smallest instance position (pivots, not mesh bounds).</summary>
        public float3 BoundsMin;

        /// <summary>Largest instance position.</summary>
        public float3 BoundsMax;

        /// <summary>Reserved (0).</summary>
        public int Reserved2;

        /// <summary>The position quantiser of the blob's instances.</summary>
        public FoliageQuantizer Quantizer => new FoliageQuantizer { Origin = Origin, StepXZ = StepXZ, StepY = StepY };
    }

    /// <summary>A run of instances with the same type and variant in a foliage blob.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FoliageRun
    {
        /// <summary>Size in bytes.</summary>
        public const int Size = 12;

        /// <summary>Type ID (high 12 bits) and variant (low 4 bits), as in <see cref="FoliageInstance.TypeVariant"/>.</summary>
        public ushort TypeVariant;

        /// <summary>Reserved (0).</summary>
        public ushort Reserved;

        /// <summary>Index of the run's first instance.</summary>
        public int Start;

        /// <summary>Number of instances.</summary>
        public int Count;

        /// <summary>The type ID.</summary>
        public int TypeId => TypeVariant >> FoliageInstance.VariantBits;

        /// <summary>The variant index.</summary>
        public int Variant => TypeVariant & (FoliageInstance.MaxVariants - 1);
    }

    /// <summary>
    /// The baked foliage of one chunk (archive layer <c>BakeLayers.Foliage</c>, T-23): a <see cref="FoliageBlobHeader"/>,
    /// <see cref="FoliageRun"/>s sorted by type and variant, then the instances (24 bytes each) with positions
    /// re-quantised relative to the chunk (FO-30). The archive stores it LZ4-compressed like every blob.
    /// </summary>
    public static class FoliageBlob
    {
        /// <summary>Uncompressed size of a blob.</summary>
        public static int RawSize(int runs, int instances) => FoliageBlobHeader.Size + runs * FoliageRun.Size + instances * FoliageInstance.Size;

        /// <summary>
        /// Reads an uncompressed blob without copying: <paramref name="runs"/> and <paramref name="instances"/> are
        /// views into <paramref name="raw"/>.
        /// </summary>
        /// <returns>False if the blob is not a valid foliage blob.</returns>
        public static unsafe bool TryRead(NativeArray<byte> raw, out FoliageBlobHeader header, out NativeArray<FoliageRun> runs, out NativeArray<FoliageInstance> instances)
        {
            runs = default;
            instances = default;
            header = default;
            if (!raw.IsCreated || raw.Length < FoliageBlobHeader.Size)
            {
                return false;
            }

            UnsafeUtility.MemCpy(UnsafeUtility.AddressOf(ref header), raw.GetUnsafeReadOnlyPtr(), FoliageBlobHeader.Size);
            if (header.Magic != FoliageBlobHeader.MagicValue || header.Version != FoliageBlobHeader.CurrentVersion || header.RunCount < 0 ||
                header.InstanceCount < 0 || raw.Length != RawSize(header.RunCount, header.InstanceCount))
            {
                return false;
            }

            runs = raw.GetSubArray(FoliageBlobHeader.Size, header.RunCount * FoliageRun.Size).Reinterpret<FoliageRun>(1);
            instances = raw.GetSubArray(FoliageBlobHeader.Size + header.RunCount * FoliageRun.Size, header.InstanceCount * FoliageInstance.Size)
                .Reinterpret<FoliageInstance>(1);
            return true;
        }
    }
}
