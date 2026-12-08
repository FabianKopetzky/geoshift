using System;
using System.Runtime.CompilerServices;
using LowPolyWorldbuilder.Core;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>Volume of a brush stamp (BR-02, BR-05).</summary>
    public enum BrushShapeKind : byte
    {
        /// <summary>Ellipsoid with half extents <see cref="BrushShape.Extents"/>.</summary>
        Sphere = 0,

        /// <summary>Cylinder along the brush axis (local Y): elliptic cross section, flat caps.</summary>
        Cylinder = 1,

        /// <summary>Box with half extents <see cref="BrushShape.Extents"/>.</summary>
        Box = 2,

        /// <summary>
        /// A grayscale mask projected along the brush axis (local Y) onto the square local XZ footprint, multiplied by
        /// the radial falloff. The stamp reaches <see cref="BrushShape.Extents"/>.y along the axis.
        /// </summary>
        Image = 3,
    }

    /// <summary>
    /// One placed brush stamp in blittable form, so Burst jobs (T-09) can evaluate it: shape, placement (centre and
    /// rotation), size, falloff curve baked into a 256-entry lookup table, noise modulation and an optional image mask.
    /// The editor's <c>BrushDefinition</c> converts to this struct. Evaluate it with <see cref="BrushMath"/>.
    /// </summary>
    /// <remarks>
    /// The brush frame's local Y is the brush axis (surface normal, world up or view direction). The image mask is
    /// not owned by the struct: whoever fills <see cref="ImageMask"/> keeps the memory alive while the shape is used.
    /// </remarks>
    public unsafe struct BrushShape
    {
        /// <summary>Entries of the falloff lookup table.</summary>
        public const int FalloffResolution = 256;

        /// <summary>Volume of the stamp.</summary>
        public BrushShapeKind Kind;

        /// <summary>World position of the stamp centre.</summary>
        public float3 Center;

        /// <summary>Rotation from brush-local to world space.</summary>
        public quaternion Rotation;

        /// <summary>Half extents in metres along local X, Y (the brush axis) and Z.</summary>
        public float3 Extents;

        /// <summary>How much noise cuts into the weight, 0 (none) to 1 (full). Used by the Rocky brush (BR-04).</summary>
        public float NoiseAmount;

        /// <summary>Noise frequency in cycles per metre, in brush-local space (the pattern turns with the brush).</summary>
        public float NoiseFrequency;

        /// <summary>Noise seed (vary it per dab for a fresh pattern).</summary>
        public uint NoiseSeed;

        /// <summary>
        /// Pointer to <see cref="ImageSize"/>² bytes of mask (row-major, row 0 at local -Z), or zero. Read only; the
        /// owner keeps it alive until jobs using the shape have completed.
        /// </summary>
        [NativeDisableUnsafePtrRestriction] public IntPtr ImageMask;

        /// <summary>Edge length of the square image mask in pixels.</summary>
        public int ImageSize;

        /// <summary>
        /// Falloff curve: weight at normalised distance i / 255 from the centre (0 centre, 1 boundary). Values may be
        /// negative (the Crater brush pushes the centre the opposite way).
        /// </summary>
        public fixed float Falloff[FalloffResolution];

        /// <summary>Largest distance from the centre the stamp can reach, in metres.</summary>
        public float BoundingRadius => Kind == BrushShapeKind.Sphere ? math.cmax(Extents) : math.length(Extents);

        /// <summary>World-space box that contains every point with a non-zero weight.</summary>
        public Aabb WorldBounds
        {
            get
            {
                float r = BoundingRadius;
                return new Aabb(Center - r, Center + r);
            }
        }

        /// <summary>Converts a world position to brush-local metres.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float3 WorldToLocal(float3 world) => math.mul(math.conjugate(Rotation), world - Center);

        /// <summary>Fills the falloff table with a constant (a hard-edged brush).</summary>
        public void SetConstantFalloff(float value)
        {
            for (int i = 0; i < FalloffResolution; i++)
            {
                Falloff[i] = value;
            }
        }

        /// <summary>Fills the falloff table from <see cref="FalloffResolution"/> values.</summary>
        public void SetFalloff(float[] values)
        {
            if (values == null || values.Length != FalloffResolution)
            {
                throw new ArgumentException("Expected " + FalloffResolution + " falloff values.", nameof(values));
            }

            for (int i = 0; i < FalloffResolution; i++)
            {
                Falloff[i] = values[i];
            }
        }
    }

    /// <summary>Pure, Burst-compatible brush evaluation (T-08). Jobs in T-09 call these for every affected voxel.</summary>
    public static unsafe class BrushMath
    {
        /// <summary>
        /// Weight of a brush at a brush-local position in metres: falloff of the normalised distance, times the image
        /// mask and the noise modulation. Zero outside the volume.
        /// </summary>
        public static float BrushWeight(float3 localPos, in BrushShape shape)
        {
            float r = NormalizedDistance(localPos, shape);
            if (!(r < 1f))
            {
                return 0f;
            }

            float weight = EvaluateFalloff(shape, r);
            if (shape.Kind == BrushShapeKind.Image)
            {
                weight *= SampleImage(localPos, shape);
            }

            if (shape.NoiseAmount > 0f)
            {
                float n = Noise.Perlin(localPos * shape.NoiseFrequency, shape.NoiseSeed) * 0.5f + 0.5f;
                weight *= 1f - shape.NoiseAmount * (1f - math.saturate(n));
            }

            return weight;
        }

        /// <summary>Weight of a brush at a world position.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float BrushWeightWorld(float3 world, in BrushShape shape) => BrushWeight(shape.WorldToLocal(world), shape);

        /// <summary>
        /// Normalised distance of a brush-local position: 0 at the centre, 1 on the boundary of the volume. Sphere:
        /// ellipsoid distance. Cylinder: the larger of radial and axial distance. Box: the largest axis ratio. Image:
        /// radial distance in the XZ footprint, or more than 1 beyond the axial reach or the square footprint.
        /// </summary>
        public static float NormalizedDistance(float3 localPos, in BrushShape shape)
        {
            float3 q = localPos / math.max(shape.Extents, 1e-6f);
            switch (shape.Kind)
            {
                case BrushShapeKind.Cylinder:
                    return math.max(math.length(q.xz), math.abs(q.y));
                case BrushShapeKind.Box:
                    return math.cmax(math.abs(q));
                case BrushShapeKind.Image:
                    if (math.abs(q.y) > 1f || math.abs(q.x) > 1f || math.abs(q.z) > 1f)
                    {
                        return 2f;
                    }

                    return math.length(q.xz);
                default:
                    return math.length(q);
            }
        }

        /// <summary>Falloff table lookup with linear interpolation; <paramref name="r"/> in [0, 1].</summary>
        public static float EvaluateFalloff(in BrushShape shape, float r)
        {
            float x = math.saturate(r) * (BrushShape.FalloffResolution - 1);
            int i = math.min((int)x, BrushShape.FalloffResolution - 2);
            fixed (float* table = shape.Falloff)
            {
                return math.lerp(table[i], table[i + 1], x - i);
            }
        }

        /// <summary>Bilinear image mask sample (0 to 1) at a brush-local position; 1 when the shape has no image.</summary>
        public static float SampleImage(float3 localPos, in BrushShape shape)
        {
            if (shape.ImageMask == IntPtr.Zero || shape.ImageSize < 2)
            {
                return 1f;
            }

            float2 uv = math.saturate(localPos.xz / math.max(shape.Extents.xz, 1e-6f) * 0.5f + 0.5f);
            int size = shape.ImageSize;
            float2 p = uv * (size - 1);
            int2 i0 = math.min((int2)p, size - 2);
            float2 f = p - i0;
            byte* mask = (byte*)shape.ImageMask;
            int row = i0.y * size + i0.x;
            float a = math.lerp(mask[row], mask[row + 1], f.x);
            float b = math.lerp(mask[row + size], mask[row + size + 1], f.x);
            return math.lerp(a, b, f.y) * (1f / 255f);
        }

        /// <summary>
        /// Normalised distance at which the falloff first drops to <paramref name="level"/> or below (for cursor
        /// rings); 1 if it never does.
        /// </summary>
        public static float FalloffRadiusAt(in BrushShape shape, float level)
        {
            fixed (float* table = shape.Falloff)
            {
                for (int i = 0; i < BrushShape.FalloffResolution; i++)
                {
                    if (table[i] <= level)
                    {
                        return i / (float)(BrushShape.FalloffResolution - 1);
                    }
                }
            }

            return 1f;
        }
    }
}
