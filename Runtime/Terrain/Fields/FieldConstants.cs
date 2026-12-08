namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>Compile-time constants of the terrain field format (Implementation Tickets 3.1 and 3.2).</summary>
    public static class FieldConstants
    {
        /// <summary>
        /// log2 of the default brick edge length in voxels. 8³ was chosen by the T-02 benchmark at the 1 m target
        /// resolution (see <c>Docs/Benchmarks/T-02_BrickSize_1m.md</c> and DECISIONS.md T02-1).
        /// </summary>
        public const int BrickShift = 3;

        /// <summary>Entries of a brick's material palette (4-bit indices).</summary>
        public const int PaletteCapacity = 16;

        /// <summary>Bytes of the palette header of a palette-encoded material block.</summary>
        public const int PaletteHeaderBytes = PaletteCapacity * sizeof(uint);

        /// <summary>Ground level meaning "no ground": all space without data is air.</summary>
        public const int NoGround = int.MinValue;

        /// <summary>Default brick edge length in voxels.</summary>
        public const int BrickSize = 1 << BrickShift;

        /// <summary>Largest distance magnitude stored, in voxels. The field is a narrow band; farther values saturate.</summary>
        public const float MaxDistance = 2f;

        /// <summary>Largest stored quantised distance. Kept one step below <see cref="short.MaxValue"/> so negation is safe.</summary>
        public const short MaxQuantizedDistance = 32766;

        /// <summary>Quantisation steps per voxel of distance (about 1/16383 voxel resolution).</summary>
        public const float DistanceScale = MaxQuantizedDistance / MaxDistance;

        /// <summary>Material index used for new solid space when nothing else is known.</summary>
        public const byte DefaultMaterial = 0;

        /// <summary>Tint value meaning "no tint" (encoding: <c>Terrain.Materials.TintCode</c>, DECISIONS.md T13-2).</summary>
        public const byte NeutralTint = 0;

        /// <summary>The value of every voxel in space without data: empty air at maximum distance.</summary>
        public static Voxel Air => new Voxel(MaxQuantizedDistance, 0, 0, 0, NeutralTint);

        /// <summary>A fully solid voxel at maximum depth with the given material.</summary>
        public static Voxel Solid(byte material) => new Voxel(-MaxQuantizedDistance, material, material, 0, NeutralTint);
    }
}
