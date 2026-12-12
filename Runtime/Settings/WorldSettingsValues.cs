using System;
using UnityEngine;

namespace LowPolyWorldbuilder.Settings
{
    /// <summary>
    /// The runtime-adjustable settings of a world (RT-40): what a <see cref="WorldSettings"/> asset stores as defaults, what
    /// a <see cref="QualityPreset"/> overrides and what <see cref="WorldRuntimeSettings"/> mirrors at runtime.
    /// </summary>
    /// <remarks>
    /// Plain public fields; every adjustable leaf carries <see cref="RuntimeAdjustableAttribute"/>, so later tickets add
    /// settings (foliage density, shadow distances, wind quality) by adding a marked field here or in a struct below.
    /// Bake-time settings (chunk size, resolution, LOD levels) live on the <c>WorldAsset</c> and are not runtime-changeable.
    /// </remarks>
    [Serializable]
    public sealed class WorldSettingsValues
    {
        /// <summary>
        /// Scales the terrain visual radius, the LOD ring distances and the far distance (RT-41 options-menu helper);
        /// 1 uses them as set. The collision radius is not scaled.
        /// </summary>
        [RuntimeAdjustable(Group = "View"), Tooltip("Scales view radius, LOD distances and far distance (options menus). Collision is not scaled."), Range(0.25f, 2f)]
        public float ViewDistanceScale = 1f;

        /// <summary>Distance in metres up to which the distant terrain proxy is shown (TC-13); 0 hides it.</summary>
        [RuntimeAdjustable(Group = "View", Label = "Far distance"), Tooltip("Distant terrain is shown up to this many metres (0 = off). Set the camera's far clip plane at least this far."), Min(0f)]
        public float FarDistance = 3000f;

        /// <summary>Streaming radius per content layer (RT-11).</summary>
        public LayerRadii Radii = LayerRadii.Default;

        /// <summary>Streamer tuning (RT-13 to RT-15).</summary>
        public StreamingSettings Streaming = StreamingSettings.Default;

        /// <summary>Terrain LOD rings, hysteresis, bias and cross-fade (TC-10 to TC-12).</summary>
        public LodPolicy Lod = LodPolicy.Default;

        /// <summary>Foliage density, draw distance multipliers and shadow distance (FO-34).</summary>
        public FoliageSettings Foliage = FoliageSettings.Default;

        /// <summary>Global wind and wind quality (T-27, WI-01, WI-07).</summary>
        public WindSettings Wind = WindSettings.Default;

        /// <summary>Light budget of world elements (T-30, WE-05).</summary>
        public ElementSettings Elements = ElementSettings.Default;

        /// <summary>A copy.</summary>
        public WorldSettingsValues Clone()
        {
            var copy = new WorldSettingsValues();
            copy.CopyFrom(this);
            return copy;
        }

        /// <summary>Copies every value from <paramref name="other"/> (no allocation).</summary>
        public void CopyFrom(WorldSettingsValues other)
        {
            if (other == null)
            {
                return;
            }

            ViewDistanceScale = other.ViewDistanceScale;
            FarDistance = other.FarDistance;
            Radii = other.Radii;
            Streaming = other.Streaming;
            Lod = other.Lod;
            Foliage = other.Foliage;
            Wind = other.Wind;
            Elements = other.Elements;
        }

        /// <summary>Clamps values into their valid ranges (after JSON import or code edits).</summary>
        public void Sanitize()
        {
            ViewDistanceScale = Mathf.Clamp(float.IsNaN(ViewDistanceScale) ? 1f : ViewDistanceScale, 0.25f, 2f);
            FarDistance = Mathf.Max(0f, FarDistance);
            Radii.TerrainVisual = Mathf.Max(0f, Radii.TerrainVisual);
            Radii.TerrainCollision = Mathf.Max(0f, Radii.TerrainCollision);
            Radii.Foliage = Mathf.Max(0f, Radii.Foliage);
            Foliage.Sanitize();
            Wind.Sanitize();
            Elements.Sanitize();
            Streaming.FrameBudgetMilliseconds = Mathf.Max(0.1f, Streaming.FrameBudgetMilliseconds);
            Streaming.MaxConcurrentLoads = Mathf.Max(1, Streaming.MaxConcurrentLoads);
            Streaming.UnloadMargin = Mathf.Max(0f, Streaming.UnloadMargin);
            Streaming.ViewDirectionWeight = Mathf.Clamp01(Streaming.ViewDirectionWeight);
            Lod.Lod1Distance = Mathf.Max(0f, Lod.Lod1Distance);
            Lod.Lod2Distance = Mathf.Max(0f, Lod.Lod2Distance);
            Lod.Lod3Distance = Mathf.Max(0f, Lod.Lod3Distance);
            Lod.Lod4Distance = Mathf.Max(0f, Lod.Lod4Distance);
            Lod.Lod5Distance = Mathf.Max(0f, Lod.Lod5Distance);
            Lod.Hysteresis = Mathf.Max(0f, Lod.Hysteresis);
            Lod.Bias = Mathf.Max(0.1f, Lod.Bias);
            Lod.CrossFadeSeconds = Mathf.Max(0f, Lod.CrossFadeSeconds);
        }

        /// <summary>The radii in effect: the visual and foliage radii times <see cref="ViewDistanceScale"/>.</summary>
        public LayerRadii EffectiveRadii
        {
            get
            {
                LayerRadii r = Radii;
                r.TerrainVisual *= ViewDistanceScale;
                r.Foliage *= ViewDistanceScale;
                return r;
            }
        }

        /// <summary>The LOD policy in effect: the bias times <see cref="ViewDistanceScale"/>.</summary>
        public LodPolicy EffectiveLod
        {
            get
            {
                LodPolicy p = Lod;
                p.Bias = Mathf.Max(0.1f, (p.Bias <= 0f ? 1f : p.Bias) * ViewDistanceScale);
                return p;
            }
        }

        /// <summary>The far distance in effect: <see cref="FarDistance"/> times <see cref="ViewDistanceScale"/>.</summary>
        public float EffectiveFarDistance => FarDistance * ViewDistanceScale;
    }
}
