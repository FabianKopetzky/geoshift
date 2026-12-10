using System;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>The result of <see cref="TransformVariation.Evaluate"/>: what to apply to one placed instance.</summary>
    public struct VariedTransform
    {
        /// <summary>Rotation of the instance (surface alignment, tilt and yaw).</summary>
        public quaternion Rotation;

        /// <summary>Scale per axis.</summary>
        public float3 Scale;

        /// <summary>Offset to add to the surface point: horizontal jitter plus the vertical offset along the instance's up axis.</summary>
        public float3 Offset;
    }

    /// <summary>
    /// Random transform variation of placed instances (FO-02, later PO for objects): yaw, tilt, uniform and optional
    /// non-uniform scale, alignment to the surface normal, position jitter and vertical offset. A value type shared by
    /// foliage types and object brushes; <see cref="Evaluate"/> is deterministic for a seed and usable in Burst jobs.
    /// </summary>
    [Serializable]
    public struct TransformVariation
    {
        /// <summary>True: random yaw in 0 to 360°. False: <see cref="FixedYaw"/>.</summary>
        [Tooltip("Random rotation around the up axis; off uses Fixed Yaw.")]
        public bool RandomYaw;

        /// <summary>Yaw in degrees when <see cref="RandomYaw"/> is off.</summary>
        [Range(0f, 360f)] public float FixedYaw;

        /// <summary>Maximum random tilt away from the up axis, in degrees.</summary>
        [Range(0f, 90f)] public float MaxTilt;

        /// <summary>Uniform scale range (min, max).</summary>
        public Vector2 ScaleRange;

        /// <summary>True to multiply the uniform scale by a per-axis factor from <see cref="AxisScaleMin"/> to <see cref="AxisScaleMax"/>.</summary>
        public bool NonUniformScale;

        /// <summary>Smallest per-axis scale factor (non-uniform scale only).</summary>
        public Vector3 AxisScaleMin;

        /// <summary>Largest per-axis scale factor (non-uniform scale only).</summary>
        public Vector3 AxisScaleMax;

        /// <summary>0 keeps the instance upright, 1 aligns its up axis with the surface normal.</summary>
        [Range(0f, 1f)] public float AlignToNormal;

        /// <summary>Maximum random horizontal displacement in metres (in the plane of the instance's up axis).</summary>
        [Min(0f)] public float PositionJitter;

        /// <summary>Vertical offset range in metres along the instance's up axis; negative values sink it into the ground.</summary>
        public Vector2 VerticalOffset;

        /// <summary>Upright, random yaw, scale 1, no tilt, jitter or offset.</summary>
        public static TransformVariation Default => new TransformVariation
        {
            RandomYaw = true,
            ScaleRange = new Vector2(1f, 1f),
            AxisScaleMin = Vector3.one,
            AxisScaleMax = Vector3.one,
        };

        /// <summary>A hash of every setting (bake content hashes).</summary>
        public uint ComputeHash()
        {
            uint h = Hash.Hash32(new int4(RandomYaw ? 1 : 0, NonUniformScale ? 1 : 0, math.asint(FixedYaw), math.asint(MaxTilt)), 0x7A41u);
            h = Hash.Combine(h, Hash.Hash32(new int4(math.asint(ScaleRange.x), math.asint(ScaleRange.y), math.asint(AlignToNormal), math.asint(PositionJitter)), h));
            h = Hash.Combine(h, Hash.Hash32(new int4(math.asint(AxisScaleMin.x), math.asint(AxisScaleMin.y), math.asint(AxisScaleMin.z), math.asint(VerticalOffset.x)), h));
            return Hash.Combine(h, Hash.Hash32(new int4(math.asint(AxisScaleMax.x), math.asint(AxisScaleMax.y), math.asint(AxisScaleMax.z), math.asint(VerticalOffset.y)), h));
        }

        /// <summary>
        /// Draws the variation for one instance. The same seed and normal always give the same result.
        /// </summary>
        /// <param name="seed">Per-instance seed (for foliage, <c>FoliageInstance.Seed</c>).</param>
        /// <param name="surfaceNormal">Normal of the surface the instance stands on (any length; zero means world up).</param>
        public VariedTransform Evaluate(uint seed, float3 surfaceNormal)
        {
            var rng = new Rng(seed, 0x51ED2701u);
            float3 worldUp = new float3(0f, 1f, 0f);
            float3 normal = math.normalizesafe(surfaceNormal, worldUp);
            float3 up = math.normalizesafe(math.lerp(worldUp, normal, math.saturate(AlignToNormal)), normal);
            quaternion align = FromTo(worldUp, up);

            float yaw = math.radians(RandomYaw ? rng.NextFloat(0f, 360f) : FixedYaw);
            float tiltAngle = math.radians(rng.NextFloat(0f, math.max(0f, MaxTilt)));
            float tiltAxisAngle = rng.NextFloat(0f, 2f * math.PI);
            float3 tiltAxis = new float3(math.cos(tiltAxisAngle), 0f, math.sin(tiltAxisAngle));
            quaternion rotation = math.mul(align, math.mul(quaternion.AxisAngle(tiltAxis, tiltAngle), quaternion.RotateY(yaw)));

            float2 range = ScaleRange;
            float uniform = math.lerp(math.min(range.x, range.y), math.max(range.x, range.y), rng.NextFloat());
            float3 scale = new float3(uniform);
            if (NonUniformScale)
            {
                float3 t = rng.NextFloat3();
                scale *= math.lerp((float3)AxisScaleMin, (float3)AxisScaleMax, t);
            }

            float2 jitter = float2.zero;
            if (PositionJitter > 0f)
            {
                // Uniform in a disc without trigonometry on the radius: rejection sampling, bounded attempts.
                for (int i = 0; i < 8; i++)
                {
                    float2 p = rng.NextFloat2() * 2f - 1f;
                    if (math.lengthsq(p) <= 1f)
                    {
                        jitter = p * PositionJitter;
                        break;
                    }
                }
            }

            float2 vertical = VerticalOffset;
            float offset = math.lerp(math.min(vertical.x, vertical.y), math.max(vertical.x, vertical.y), rng.NextFloat());
            float3 offsetWorld = math.mul(align, new float3(jitter.x, 0f, jitter.y)) + up * offset;
            return new VariedTransform { Rotation = rotation, Scale = scale, Offset = offsetWorld };
        }

        /// <summary>Shortest rotation that turns unit vector <paramref name="from"/> into unit vector <paramref name="to"/>.</summary>
        public static quaternion FromTo(float3 from, float3 to)
        {
            float d = math.dot(from, to);
            if (d >= 0.999999f)
            {
                return quaternion.identity;
            }

            if (d <= -0.999999f)
            {
                float3 axis = math.abs(from.x) < 0.9f ? math.cross(from, new float3(1f, 0f, 0f)) : math.cross(from, new float3(0f, 0f, 1f));
                return quaternion.AxisAngle(math.normalize(axis), math.PI);
            }

            float3 c = math.cross(from, to);
            return math.normalize(new quaternion(c.x, c.y, c.z, 1f + d));
        }
    }
}
