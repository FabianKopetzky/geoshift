using System;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Wind
{
    /// <summary>One wind zone as the <see cref="WindSystem"/> evaluates it (WI-01). Built by <c>WorldWindZone</c> components.</summary>
    [Serializable]
    public struct WindZoneData
    {
        /// <summary>Volume of the zone.</summary>
        public WindZoneShape Shape;

        /// <summary>Centre in world space.</summary>
        public float3 Center;

        /// <summary>Orientation of a box zone.</summary>
        public quaternion Rotation;

        /// <summary>Half size of a box zone; x is the radius of a sphere zone.</summary>
        public float3 HalfExtents;

        /// <summary>Distance in metres outside the volume over which the zone fades out (0 = hard edge).</summary>
        public float Falloff;

        /// <summary>Direction the zone's wind blows to (normalised on use).</summary>
        public float3 Direction;

        /// <summary>Strength of the zone's wind.</summary>
        public float Strength;

        /// <summary>Gust travel speed in metres per second.</summary>
        public float Speed;

        /// <summary>Sideways variation, as a share of the strength.</summary>
        public float Turbulence;

        /// <summary>Gust pulse amount.</summary>
        public float Gust;

        /// <summary>Zones are applied from low to high priority; with more zones than the limit, the lowest are dropped.</summary>
        public int Priority;

        /// <summary>Additive or override.</summary>
        public WindBlendMode Blend;

        /// <summary>Weight of the zone at <paramref name="position"/>: 1 inside, fading smoothly to 0 across the falloff.</summary>
        public float WeightAt(float3 position)
        {
            float distance;
            switch (Shape)
            {
                case WindZoneShape.Global:
                    return 1f;
                case WindZoneShape.Sphere:
                    distance = math.length(position - Center) - HalfExtents.x;
                    break;
                default:
                    float3 q = math.abs(math.mul(math.conjugate(math.normalizesafe(Rotation)), position - Center)) - HalfExtents;
                    distance = math.length(math.max(q, 0f));
                    break;
            }

            return WindSystem.FalloffWeight(distance, Falloff);
        }
    }
}
