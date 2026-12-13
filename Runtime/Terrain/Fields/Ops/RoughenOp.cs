using Unity.Mathematics;
using LowPolyWorldbuilder.Core;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>The noise a <see cref="RoughenOp"/> displaces the surface with.</summary>
    public enum RoughenKind : byte
    {
        /// <summary>Smooth gradient noise: rolling bumps.</summary>
        Perlin = 0,

        /// <summary>Ridged noise: sharp crests and cracks.</summary>
        Ridged = 1,

        /// <summary>Cellular noise: rounded cells, like cobbles or scales.</summary>
        Voronoi = 2,

        /// <summary>Four octaves of gradient noise: natural fine detail (used by Naturalize).</summary>
        Fractal = 3,
    }

    /// <summary>Which way a <see cref="RoughenOp"/> moves the surface.</summary>
    public enum RoughenDirection : byte
    {
        /// <summary>Both ways, around the old surface.</summary>
        Both = 0,

        /// <summary>Only outwards: adds bumps.</summary>
        Raise = 1,

        /// <summary>Only inwards: adds pits.</summary>
        Lower = 2,
    }

    /// <summary>
    /// Roughen and Naturalize (T-38, ST-10, ST-11): displaces the surface along the field's gradient by seeded 3D noise.
    /// The noise is a function of the world position, so overlapping dabs add the same pattern, not a new one. Naturalize
    /// is the same op with fractal noise and an amplitude of at most half a voxel (<see cref="Naturalize"/>).
    /// </summary>
    public struct RoughenOp : IFieldOp
    {
        /// <summary>Largest amplitude of <see cref="Naturalize"/> in voxels (ST-10).</summary>
        public const float NaturalizeMaxVoxels = 0.5f;

        /// <summary>
        /// Largest amplitude of one application in voxels: distances saturate two voxels from the surface, so a larger
        /// displacement would not be representable. Repeated dabs add up.
        /// </summary>
        public const float MaxAmplitudeVoxels = 1.5f;

        /// <summary>The placed brush (footprint and falloff).</summary>
        public BrushShape Shape;

        /// <summary>Noise type.</summary>
        public RoughenKind Kind;

        /// <summary>Displacement direction.</summary>
        public RoughenDirection Direction;

        /// <summary>Noise wavelength in metres.</summary>
        public float Scale;

        /// <summary>Largest displacement in metres.</summary>
        public float Amplitude;

        /// <summary>Strength 0 to 1.</summary>
        public float Strength;

        /// <summary>Noise seed.</summary>
        public uint Seed;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>A roughen op; the scale is at least one voxel.</summary>
        public static RoughenOp Create(in BrushShape shape, RoughenKind kind, RoughenDirection direction, float scale, float amplitude, float strength,
            uint seed, float voxelSize)
        {
            return new RoughenOp
            {
                Shape = shape,
                Kind = kind,
                Direction = direction,
                Scale = math.max(scale, voxelSize),
                Amplitude = math.clamp(amplitude, 0f, MaxAmplitudeVoxels * voxelSize),
                Strength = math.saturate(strength),
                Seed = seed,
                VoxelSize = voxelSize,
            };
        }

        /// <summary>A naturalize op: fractal noise with the amplitude limited to <see cref="NaturalizeMaxVoxels"/> voxels.</summary>
        public static RoughenOp Naturalize(in BrushShape shape, float scale, float amplitudeVoxels, float strength, uint seed, float voxelSize)
        {
            float amplitude = math.clamp(amplitudeVoxels, 0f, NaturalizeMaxVoxels) * voxelSize;
            return Create(shape, RoughenKind.Fractal, RoughenDirection.Both, scale, amplitude, strength, seed, voxelSize);
        }

        /// <summary>Noise value in about [-1, 1] at a world position.</summary>
        public static float Sample(RoughenKind kind, float3 position, float scale, uint seed)
        {
            float3 p = position / scale;
            switch (kind)
            {
                case RoughenKind.Ridged:
                    return 2f * Noise.Ridged(p, seed, 3) - 1f;
                case RoughenKind.Voronoi:
                    return math.clamp(1f - 2f * Noise.Voronoi(p, seed).F1, -1f, 1f);
                case RoughenKind.Fractal:
                    return Noise.Fbm(p, seed, 4);
                default:
                    return Noise.Perlin(p, seed);
            }
        }

        /// <inheritdoc/>
        public Aabb Bounds
        {
            get
            {
                Aabb b = Shape.WorldBounds;
                float m = Amplitude + 2f * VoxelSize;
                return new Aabb(b.Min - m, b.Max + m);
            }
        }

        /// <inheritdoc/>
        public int ReadMargin => 1;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
        }

        /// <inheritdoc/>
        public FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)
        {
            var result = new FieldSample { Distance = current.DistanceVoxels, MaterialBits = current.MaterialBits };
            float amplitude = Amplitude / VoxelSize;
            if (amplitude <= 0f || math.abs(result.Distance) >= FieldConstants.MaxDistance - 0.01f)
            {
                return result; // saturated: too far from the surface to be displaced
            }

            float3 position = (float3)voxel * VoxelSize;
            float w = math.saturate(BrushMath.BrushWeightWorld(position, Shape) * Strength);
            if (w <= 0f)
            {
                return result;
            }

            float n = Sample(Kind, position, Scale, Seed);
            float move = Direction == RoughenDirection.Both ? n : (0.5f * n + 0.5f);
            if (Direction == RoughenDirection.Lower)
            {
                move = -move;
            }

            // Positive noise moves the surface outwards (the distance falls).
            result.Distance = math.clamp(result.Distance - amplitude * move * w, -FieldConstants.MaxDistance, FieldConstants.MaxDistance);
            return result;
        }
    }
}
