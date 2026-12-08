using System.Runtime.CompilerServices;
using LowPolyWorldbuilder.Core;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>Whether a <see cref="SweptOp"/> adds or removes its solid.</summary>
    public enum SweptOpMode : byte
    {
        /// <summary>Smooth union: adds the swept solid (Extrude).</summary>
        Add = 0,

        /// <summary>Smooth difference: carves the swept solid (Undercut, inverted Extrude).</summary>
        Subtract = 1,
    }

    /// <summary>
    /// A sphere swept along a straight path with a varying radius (T-10), added to or carved from the field by smooth union
    /// or difference (ST-16). The radius profile has <see cref="ProfileSamples"/> samples from start to end; the solid is
    /// the union of the round cones between neighbouring samples. An optional lip capsule is kept out of a carve, so a rim
    /// of the old terrain remains (ST-06). Used by Extrude (ST-05) and Undercut (ST-06).
    /// </summary>
    public unsafe struct SweptOp : IFieldOp
    {
        /// <summary>Radius samples along the path.</summary>
        public const int ProfileSamples = 9;

        /// <summary>Start of the path in metres.</summary>
        public float3 Start;

        /// <summary>End of the path in metres.</summary>
        public float3 End;

        /// <summary>Radius in metres at <c>i / (ProfileSamples - 1)</c> along the path.</summary>
        public fixed float Radii[ProfileSamples];

        /// <summary>Add or carve.</summary>
        public SweptOpMode Mode;

        /// <summary>Blend width with the old surface, 0 (hard) to 1 (two voxels).</summary>
        public float Blend;

        /// <summary>Start of the lip capsule (metres).</summary>
        public float3 LipStart;

        /// <summary>End of the lip capsule (metres).</summary>
        public float3 LipEnd;

        /// <summary>Lip capsule radius in metres; 0 means no lip.</summary>
        public float LipRadius;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>Largest radius of the profile.</summary>
        public float MaxRadius
        {
            get
            {
                float r = 0f;
                for (int i = 0; i < ProfileSamples; i++)
                {
                    r = math.max(r, Radii[i]);
                }

                return r;
            }
        }

        /// <summary>Path length in metres.</summary>
        public float Length => math.distance(Start, End);

        /// <summary>
        /// A swept op whose radius follows a brush falloff: <c>radius × lerp(tip, 1, falloff(t))</c> at the fraction
        /// <c>t</c> along the path, so a constant falloff gives a cylinder and a soft one a tapering ridge.
        /// </summary>
        /// <param name="start">Path start (metres).</param>
        /// <param name="end">Path end (metres).</param>
        /// <param name="radius">Radius at full falloff, in metres.</param>
        /// <param name="profile">Brush whose falloff table shapes the profile (only the falloff is used).</param>
        /// <param name="tip">Smallest radius fraction, 0 to 1.</param>
        /// <param name="mode">Add or carve.</param>
        /// <param name="blend">Blend width, 0 to 1.</param>
        /// <param name="voxelSize">Voxel edge length in metres.</param>
        public static SweptOp Create(float3 start, float3 end, float radius, in BrushShape profile, float tip, SweptOpMode mode, float blend,
            float voxelSize)
        {
            var op = new SweptOp
            {
                Start = start,
                End = end,
                Mode = mode,
                Blend = math.saturate(blend),
                VoxelSize = voxelSize,
            };
            tip = math.saturate(tip);
            for (int i = 0; i < ProfileSamples; i++)
            {
                float f = math.saturate(BrushMath.EvaluateFalloff(profile, i / (float)(ProfileSamples - 1)));
                op.Radii[i] = math.max(radius * math.lerp(tip, 1f, f), 0.5f * voxelSize);
            }

            return op;
        }

        /// <summary>
        /// Extrude (ST-05): pulls terrain from <paramref name="surfacePoint"/> along <paramref name="direction"/> for
        /// <paramref name="length"/> metres. The path starts half a radius inside the surface so the root blends in.
        /// </summary>
        public static SweptOp Extrude(float3 surfacePoint, float3 direction, float length, float radius, in BrushShape profile, float tip,
            float blend, float voxelSize, bool carve = false)
        {
            float3 dir = math.normalizesafe(direction, new float3(0f, 1f, 0f));
            float3 start = surfacePoint - dir * (0.5f * radius);
            return Create(start, surfacePoint + dir * math.max(length, 0f), radius, profile, tip, carve ? SweptOpMode.Subtract : SweptOpMode.Add,
                blend, voxelSize);
        }

        /// <summary>
        /// Undercut (ST-06): carves horizontally into a wall from <paramref name="wallPoint"/>, along the reversed
        /// horizontal part of <paramref name="wallNormal"/>, for <paramref name="depth"/> metres. With
        /// <paramref name="lip"/> above 0, a rim of the wall of about <c>lip × radius</c> is kept at the top of the opening.
        /// </summary>
        /// <param name="wallPoint">Clicked point on the wall (metres).</param>
        /// <param name="wallNormal">Wall normal there; when it is nearly vertical, <paramref name="fallbackInward"/> is used.</param>
        /// <param name="depth">Carve depth into the wall, in metres.</param>
        /// <param name="radius">Opening radius in metres.</param>
        /// <param name="profile">Brush whose falloff shapes the profile.</param>
        /// <param name="tip">Smallest radius fraction at the back of the carve.</param>
        /// <param name="lip">Lip size as a fraction of the radius, 0 (none) to 0.5.</param>
        /// <param name="blend">Blend width, 0 to 1.</param>
        /// <param name="voxelSize">Voxel edge length in metres.</param>
        /// <param name="fallbackInward">Inward direction when the normal has no horizontal part (for example the view direction).</param>
        public static SweptOp Undercut(float3 wallPoint, float3 wallNormal, float depth, float radius, in BrushShape profile, float tip, float lip,
            float blend, float voxelSize, float3 fallbackInward)
        {
            float3 inward = UndercutDirection(wallNormal, fallbackInward);
            float3 start = wallPoint - inward * (0.25f * radius);
            SweptOp op = Create(start, wallPoint + inward * math.max(depth, 0f), radius, profile, tip, SweptOpMode.Subtract, blend, voxelSize);
            lip = math.clamp(lip, 0f, 0.5f);
            if (lip > 0f)
            {
                float lipRadius = lip * radius;
                float3 up = new float3(0f, 1f, 0f);
                float3 tangent = math.normalize(math.cross(up, inward));
                float3 centre = wallPoint + up * (radius - lipRadius) + inward * (0.5f * lipRadius);
                op.LipStart = centre - tangent * (1.25f * radius);
                op.LipEnd = centre + tangent * (1.25f * radius);
                op.LipRadius = lipRadius;
            }

            return op;
        }

        /// <summary>Horizontal direction into a wall with the given normal (falls back when the normal is nearly vertical).</summary>
        public static float3 UndercutDirection(float3 wallNormal, float3 fallbackInward)
        {
            float2 h = -wallNormal.xz;
            if (math.lengthsq(h) < 0.01f)
            {
                h = fallbackInward.xz;
            }

            h = math.normalizesafe(h, new float2(0f, 1f));
            return new float3(h.x, 0f, h.y);
        }

        /// <inheritdoc/>
        public Aabb Bounds
        {
            get
            {
                float r = MaxRadius + 2f * VoxelSize;
                return new Aabb(math.min(Start, End) - r, math.max(Start, End) + r);
            }
        }

        /// <inheritdoc/>
        public int ReadMargin => 1;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
        }

        /// <summary>Signed distance of the swept solid (minus the lip) at a world position, in metres.</summary>
        public float ShapeDistance(float3 p)
        {
            float d = float.MaxValue;
            float3 step = (End - Start) * (1f / (ProfileSamples - 1));
            for (int i = 0; i < ProfileSamples - 1; i++)
            {
                float3 a = Start + step * i;
                d = math.min(d, RoundCone(p, a, a + step, Radii[i], Radii[i + 1]));
            }

            if (LipRadius > 0f)
            {
                d = math.max(d, -Capsule(p, LipStart, LipEnd, LipRadius));
            }

            return d;
        }

        /// <inheritdoc/>
        public FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)
        {
            var result = new FieldSample { Distance = current.DistanceVoxels, MaterialBits = current.MaterialBits };
            float s = ShapeDistance((float3)voxel * VoxelSize) / VoxelSize;
            float k = Blend * 2f;
            if (s > FieldConstants.MaxDistance + k)
            {
                return result;
            }

            result.Distance = Mode == SweptOpMode.Add
                ? SdfCombine.SmoothUnion(result.Distance, s, k)
                : SdfCombine.SmoothDifference(result.Distance, s, k);
            return result;
        }

        /// <summary>Exact distance to a capsule.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Capsule(float3 p, float3 a, float3 b, float r)
        {
            float3 pa = p - a;
            float3 ba = b - a;
            float h = math.saturate(math.dot(pa, ba) / math.max(math.dot(ba, ba), 1e-12f));
            return math.length(pa - ba * h) - r;
        }

        /// <summary>Exact distance to a round cone: the hull of spheres of radius <paramref name="r1"/> at <paramref name="a"/> and <paramref name="r2"/> at <paramref name="b"/>.</summary>
        public static float RoundCone(float3 p, float3 a, float3 b, float r1, float r2)
        {
            float3 ba = b - a;
            float l2 = math.dot(ba, ba);
            float rr = r1 - r2;
            float a2 = l2 - rr * rr;
            if (l2 < 1e-10f || a2 <= 1e-10f)
            {
                // Degenerate: one sphere contains the other.
                return math.min(math.distance(p, a) - r1, math.distance(p, b) - r2);
            }

            float il2 = 1f / l2;
            float3 pa = p - a;
            float y = math.dot(pa, ba);
            float z = y - l2;
            float3 q = pa * l2 - ba * y;
            float x2 = math.dot(q, q);
            float y2 = y * y * l2;
            float z2 = z * z * l2;
            float k = math.sign(rr) * rr * rr * x2;
            if (math.sign(z) * a2 * z2 > k)
            {
                return math.sqrt(x2 + z2) * il2 - r2;
            }

            if (math.sign(y) * a2 * y2 < k)
            {
                return math.sqrt(x2 + y2) * il2 - r1;
            }

            return (math.sqrt(x2 * a2 * il2) + y * rr) * il2 - r1;
        }
    }
}
