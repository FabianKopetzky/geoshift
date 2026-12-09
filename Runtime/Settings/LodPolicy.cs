using System;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Settings
{
    /// <summary>
    /// Maps a chunk's distance to a terrain LOD index (T-19, TC-10): distance rings with hysteresis and a bias, plus the
    /// cross-fade time (TC-12). LOD0 is used up to <see cref="Lod1Distance"/>, LOD1 up to <see cref="Lod2Distance"/>,
    /// and so on; the last baked level covers everything beyond.
    /// </summary>
    [Serializable]
    public struct LodPolicy
    {
        /// <summary>Distance (m) where LOD1 starts.</summary>
        [RuntimeAdjustable(Label = "LOD1 distance"), Tooltip("Distance in metres where LOD1 starts (before bias and view distance scale)."), Min(0f)]
        public float Lod1Distance;

        /// <summary>Distance (m) where LOD2 starts.</summary>
        [RuntimeAdjustable(Label = "LOD2 distance"), Tooltip("Distance in metres where LOD2 starts (before bias and view distance scale)."), Min(0f)]
        public float Lod2Distance;

        /// <summary>Distance (m) where LOD3 starts.</summary>
        [RuntimeAdjustable(Label = "LOD3 distance"), Tooltip("Distance in metres where LOD3 starts (before bias and view distance scale)."), Min(0f)]
        public float Lod3Distance;

        /// <summary>Distance (m) where LOD4 starts.</summary>
        [RuntimeAdjustable(Label = "LOD4 distance"), Tooltip("Distance in metres where LOD4 starts (before bias and view distance scale)."), Min(0f)]
        public float Lod4Distance;

        /// <summary>Distance (m) where LOD5 starts.</summary>
        [RuntimeAdjustable(Label = "LOD5 distance"), Tooltip("Distance in metres where LOD5 starts (before bias and view distance scale)."), Min(0f)]
        public float Lod5Distance;

        /// <summary>A chunk must cross a ring boundary by this many metres before it switches (no flicker at the edge).</summary>
        [RuntimeAdjustable(Label = "LOD hysteresis"), Tooltip("Metres a chunk must cross a ring boundary before it switches level."), Min(0f)]
        public float Hysteresis;

        /// <summary>Multiplies every ring distance: above 1 keeps more detail, below 1 less (quality presets, T-21).</summary>
        [RuntimeAdjustable(Label = "LOD bias"), Tooltip("Multiplies every ring distance: above 1 keeps more detail."), Min(0.1f)]
        public float Bias;

        /// <summary>Duration of the dithered cross-fade between levels in seconds; 0 switches at once.</summary>
        [RuntimeAdjustable(Label = "Cross-fade (s)"), Tooltip("Duration of the dithered cross-fade between levels; 0 switches at once."), Min(0f)]
        public float CrossFadeSeconds;

        /// <summary>
        /// Defaults: rings at 150, 350, 750, 1,500 and 3,000 m, 16 m hysteresis, 0.3 s cross-fade. With 64 m chunks a
        /// ring is at least three chunks wide, so neighbouring chunks differ by at most one level.
        /// </summary>
        public static LodPolicy Default => new LodPolicy
        {
            Lod1Distance = 150f,
            Lod2Distance = 350f,
            Lod3Distance = 750f,
            Lod4Distance = 1500f,
            Lod5Distance = 3000f,
            Hysteresis = 16f,
            Bias = 1f,
            CrossFadeSeconds = 0.3f,
        };

        /// <summary>Distance where a level starts (scaled by <see cref="Bias"/>); 0 for LOD0.</summary>
        public float StartDistance(int lod)
        {
            float d;
            switch (lod)
            {
                case 0: return 0f;
                case 1: d = Lod1Distance; break;
                case 2: d = Lod2Distance; break;
                case 3: d = Lod3Distance; break;
                case 4: d = Lod4Distance; break;
                default: d = Lod5Distance; break;
            }

            return d * math.max(0.1f, Bias <= 0f ? 1f : Bias);
        }

        /// <summary>
        /// The level for a chunk at <paramref name="distance"/>, given its current level (-1 if none) and the number of
        /// baked levels. A chunk changes level only once its distance is past the ring boundary by <see cref="Hysteresis"/>.
        /// </summary>
        public int Select(float distance, int current, int levels)
        {
            int last = math.max(0, levels - 1);
            int target = 0;
            for (int lod = 1; lod <= last; lod++)
            {
                if (distance >= StartDistance(lod))
                {
                    target = lod;
                }
            }

            if (current < 0 || current > last)
            {
                return target;
            }

            while (current < target && distance >= StartDistance(current + 1) + Hysteresis)
            {
                current++;
            }

            while (current > target && distance < StartDistance(current) - Hysteresis)
            {
                current--;
            }

            return current;
        }
    }
}
