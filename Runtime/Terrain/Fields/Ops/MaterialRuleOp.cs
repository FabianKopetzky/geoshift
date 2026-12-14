using System;
using LowPolyWorldbuilder.Core;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>
    /// One range condition of a material rule (T-40, MP-13): passes fully between <see cref="Min"/> and <see cref="Max"/>
    /// and fades to zero over <see cref="Softness"/> outside them. Disabled conditions always pass.
    /// </summary>
    [Serializable]
    public struct RuleRange
    {
        /// <summary>True if the condition is tested.</summary>
        public bool Enabled;

        /// <summary>Lower bound.</summary>
        public float Min;

        /// <summary>Upper bound.</summary>
        public float Max;

        /// <summary>Width of the fade outside the bounds (same unit as the bounds); 0 is a hard edge.</summary>
        public float Softness;

        /// <summary>Creates an enabled range.</summary>
        public static RuleRange Between(float min, float max, float softness = 0f) => new RuleRange { Enabled = true, Min = min, Max = max, Softness = softness };

        /// <summary>Weight of a value, 0 to 1.</summary>
        public float Weight(float value)
        {
            if (!Enabled)
            {
                return 1f;
            }

            float outside = math.max(Min - value, value - Max);
            if (outside <= 0f)
            {
                return 1f;
            }

            return Softness > 0f ? math.saturate(1f - outside / Softness) : 0f;
        }
    }

    /// <summary>Shape of a world-position mask of a material rule.</summary>
    public enum RuleMaskKind : byte
    {
        /// <summary>No mask.</summary>
        None,

        /// <summary>Axis-aligned box (centre and half extents).</summary>
        Box,

        /// <summary>Sphere (centre and radius in <c>Extents.x</c>).</summary>
        Sphere,

        /// <summary>Vertical cylinder (centre, radius in <c>Extents.x</c>, half height in <c>Extents.y</c>), as zone footprints use.</summary>
        Cylinder,
    }

    /// <summary>
    /// Blittable form of one material rule (T-40, MP-13), as the Burst job evaluates it. Built from
    /// <c>Terrain.Materials.MaterialRule</c> assets; usable directly from code and tests.
    /// </summary>
    [Serializable]
    public struct MaterialRuleData
    {
        /// <summary>Palette material the rule paints.</summary>
        public byte Material;

        /// <summary>Strength (blend) of the rule where all conditions pass, 0 to 1.</summary>
        public float Opacity;

        /// <summary>Surface slope in degrees (0 flat ground, 90 wall, 180 ceiling).</summary>
        public RuleRange Slope;

        /// <summary>World height in metres.</summary>
        public RuleRange Altitude;

        /// <summary>Mean curvature in 1/m (divergence of the field gradient): positive on ridges and bumps, negative in hollows.</summary>
        public RuleRange Curvature;

        /// <summary>Enclosure 0 (open sky) to 1 (fully enclosed, cave): blocked fraction of rays over the normal hemisphere.</summary>
        public RuleRange Enclosure;

        /// <summary>Noise mask (0 to 1 fractal noise) range; disabled means no noise.</summary>
        public RuleRange Noise;

        /// <summary>Noise feature size in metres.</summary>
        public float NoiseScale;

        /// <summary>Noise seed.</summary>
        public uint NoiseSeed;

        /// <summary>World-position mask shape.</summary>
        public RuleMaskKind Mask;

        /// <summary>Mask centre in world space.</summary>
        public float3 MaskCenter;

        /// <summary>Mask half extents (see <see cref="RuleMaskKind"/>).</summary>
        public float3 MaskExtents;

        /// <summary>Fade width at the mask border in metres.</summary>
        public float MaskSoftness;

        /// <summary>Paint outside the mask instead of inside.</summary>
        public bool MaskInvert;

        /// <summary>A rule that paints <paramref name="material"/> everywhere at full strength.</summary>
        public static MaterialRuleData Everywhere(byte material) => new MaterialRuleData { Material = material, Opacity = 1f, NoiseScale = 16f };

        /// <summary>True if the rule needs the enclosure rays (the expensive condition).</summary>
        public bool UsesEnclosure => Enclosure.Enabled;

        /// <summary>Mask weight at a world position, 0 to 1.</summary>
        public float MaskWeight(float3 p)
        {
            if (Mask == RuleMaskKind.None)
            {
                return 1f;
            }

            float3 local = p - MaskCenter;
            float outside;
            switch (Mask)
            {
                case RuleMaskKind.Box:
                    outside = math.cmax(math.abs(local) - MaskExtents);
                    break;
                case RuleMaskKind.Sphere:
                    outside = math.length(local) - MaskExtents.x;
                    break;
                default:
                    outside = math.max(math.length(local.xz) - MaskExtents.x, math.abs(local.y) - MaskExtents.y);
                    break;
            }

            float w = outside <= 0f ? 1f : MaskSoftness > 0f ? math.saturate(1f - outside / MaskSoftness) : 0f;
            return MaskInvert ? 1f - w : w;
        }

        /// <summary>Noise weight at a world position, 0 to 1.</summary>
        public float NoiseWeight(float3 p)
        {
            if (!Noise.Enabled)
            {
                return 1f;
            }

            float n = math.saturate(Core.Noise.Fbm(p / math.max(0.01f, NoiseScale), NoiseSeed, 3) * 0.5f + 0.5f);
            return Noise.Weight(n);
        }
    }

    /// <summary>What part of the world a rule set is applied to.</summary>
    public enum RuleAreaKind : byte
    {
        /// <summary>The whole world (inside its extent).</summary>
        World,

        /// <summary>An axis-aligned box (a selection).</summary>
        Box,

        /// <summary>A brush stamp; its falloff scales the rules.</summary>
        Brush,
    }

    /// <summary>The area of a rule-paint application (T-40).</summary>
    public struct RuleArea
    {
        /// <summary>Area kind.</summary>
        public RuleAreaKind Kind;

        /// <summary>Box bounds (<see cref="RuleAreaKind.Box"/>).</summary>
        public Aabb Box;

        /// <summary>Brush stamp (<see cref="RuleAreaKind.Brush"/>).</summary>
        public BrushShape Shape;

        /// <summary>The whole world.</summary>
        public static RuleArea World => new RuleArea { Kind = RuleAreaKind.World };

        /// <summary>A box selection.</summary>
        public static RuleArea InBox(Aabb box) => new RuleArea { Kind = RuleAreaKind.Box, Box = box };

        /// <summary>A brush stamp.</summary>
        public static RuleArea InBrush(in BrushShape shape) => new RuleArea { Kind = RuleAreaKind.Brush, Shape = shape };

        /// <summary>World bounds of the area (invalid for <see cref="RuleAreaKind.World"/>).</summary>
        public Aabb Bounds => Kind == RuleAreaKind.Box ? Box : Kind == RuleAreaKind.Brush ? Shape.WorldBounds : Aabb.Empty;

        /// <summary>Weight of a world position, 0 to 1.</summary>
        public float Weight(float3 p)
        {
            switch (Kind)
            {
                case RuleAreaKind.Box:
                    return math.all(p >= Box.Min & p <= Box.Max) ? 1f : 0f;
                case RuleAreaKind.Brush:
                    return BrushMath.BrushWeightWorld(p, Shape);
                default:
                    return 1f;
            }
        }
    }

    /// <summary>Surface measurements of one voxel that rules test (T-40).</summary>
    public struct SurfaceMetrics
    {
        /// <summary>Outward unit normal.</summary>
        public float3 Normal;

        /// <summary>Slope in degrees from flat ground (0) over wall (90) to ceiling (180).</summary>
        public float Slope;

        /// <summary>World height in metres.</summary>
        public float Altitude;

        /// <summary>Mean curvature in 1/m: positive on convex shapes (ridges), negative in hollows.</summary>
        public float Curvature;

        /// <summary>Slope from a normal.</summary>
        public static float SlopeOf(float3 normal) => math.degrees(math.acos(math.clamp(normal.y, -1f, 1f)));

        /// <summary>
        /// Measures a voxel: normal from the central-difference gradient, curvature from the Laplacian of the distance
        /// over two voxels (the divergence of the gradient of a distance field).
        /// </summary>
        public static SurfaceMetrics Measure<TReader>(int3 voxel, float voxelSize, ref TReader reader) where TReader : struct, IVoxelReader
        {
            float c = reader.Get(voxel).DistanceVoxels;
            float sum = 0f;
            for (int axis = 0; axis < 3; axis++)
            {
                int3 o = int3.zero;
                o[axis] = 2;
                sum += reader.Get(voxel + o).DistanceVoxels + reader.Get(voxel - o).DistanceVoxels;
            }

            float3 n = PaintOp.Gradient(voxel, ref reader);
            return new SurfaceMetrics
            {
                Normal = n,
                Slope = SlopeOf(n),
                Altitude = voxel.y * voxelSize,
                Curvature = (sum - 6f * c) / 4f / voxelSize,
            };
        }
    }
}
