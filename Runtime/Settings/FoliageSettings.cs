using System;
using UnityEngine;

namespace LowPolyWorldbuilder.Settings
{
    /// <summary>
    /// Runtime foliage settings (T-24, FO-34, RT-40): density thinning, draw distance multipliers (global and per size
    /// class) and the foliage shadow distance. Per-type multipliers are set on the world's foliage layer.
    /// </summary>
    [Serializable]
    public struct FoliageSettings
    {
        /// <summary>
        /// Share of instances drawn, 0 to 1. Thinning is deterministic: an instance is drawn while its hash is below the
        /// value, so the same instances disappear and reappear. Default 1.
        /// </summary>
        [RuntimeAdjustable(Label = "Foliage density"), Tooltip("Share of foliage instances drawn (deterministic thinning)."), Range(0f, 1f)]
        public float Density;

        /// <summary>Multiplies every foliage type's draw distance. Default 1.</summary>
        [RuntimeAdjustable(Label = "Foliage draw distance"), Tooltip("Multiplies every foliage type's draw distance."), Range(0f, 4f)]
        public float DrawDistanceScale;

        /// <summary>Extra multiplier for types with grass wind. Default 1.</summary>
        [RuntimeAdjustable(Label = "Grass draw distance"), Tooltip("Extra draw distance multiplier for grass types."), Range(0f, 4f)]
        public float GrassDistanceScale;

        /// <summary>Extra multiplier for types with bush wind. Default 1.</summary>
        [RuntimeAdjustable(Label = "Bush draw distance"), Tooltip("Extra draw distance multiplier for bush types."), Range(0f, 4f)]
        public float BushDistanceScale;

        /// <summary>Extra multiplier for types with tree wind. Default 1.</summary>
        [RuntimeAdjustable(Label = "Tree draw distance"), Tooltip("Extra draw distance multiplier for tree types."), Range(0f, 4f)]
        public float TreeDistanceScale;

        /// <summary>Extra multiplier for types without wind or with custom wind. Default 1.</summary>
        [RuntimeAdjustable(Label = "Other foliage draw distance"), Tooltip("Extra draw distance multiplier for other foliage types."), Range(0f, 4f)]
        public float OtherDistanceScale;

        /// <summary>Foliage farther than this many metres from the camera casts no shadow. Default 120.</summary>
        [RuntimeAdjustable(Label = "Foliage shadow distance"), Tooltip("Foliage beyond this distance casts no shadow (metres)."), Min(0f)]
        public float ShadowDistance;

        /// <summary>Defaults: full density, all multipliers 1, shadows to 120 m.</summary>
        public static FoliageSettings Default => new FoliageSettings
        {
            Density = 1f, DrawDistanceScale = 1f, GrassDistanceScale = 1f, BushDistanceScale = 1f, TreeDistanceScale = 1f, OtherDistanceScale = 1f,
            ShadowDistance = 120f,
        };

        /// <summary>Clamps the values into their ranges.</summary>
        public void Sanitize()
        {
            Density = Mathf.Clamp01(float.IsNaN(Density) ? 1f : Density);
            DrawDistanceScale = Mathf.Clamp(DrawDistanceScale, 0f, 4f);
            GrassDistanceScale = Mathf.Clamp(GrassDistanceScale, 0f, 4f);
            BushDistanceScale = Mathf.Clamp(BushDistanceScale, 0f, 4f);
            TreeDistanceScale = Mathf.Clamp(TreeDistanceScale, 0f, 4f);
            OtherDistanceScale = Mathf.Clamp(OtherDistanceScale, 0f, 4f);
            ShadowDistance = Mathf.Max(0f, ShadowDistance);
        }
    }
}
