using System;
using LowPolyWorldbuilder.Core;
using UnityEngine;

namespace LowPolyWorldbuilder.Settings
{
    /// <summary>
    /// Runtime wind settings (T-27, WI-01, WI-07): the global wind of the world and the wind quality. Local wind comes from
    /// <c>WorldWindZone</c> components.
    /// </summary>
    [Serializable]
    public struct WindSettings
    {
        /// <summary>Quality of the wind animation. Off draws foliage unmoved. Default High.</summary>
        [RuntimeAdjustable(Label = "Wind quality"), Tooltip("Off, Low (sway), Medium (+ gusts), High (+ leaf and branch flutter).")]
        public WindQuality Quality;

        /// <summary>Compass direction the wind blows to, in degrees (0 = +Z, 90 = +X). Default 90.</summary>
        [RuntimeAdjustable(Label = "Wind direction"), Tooltip("Direction the wind blows to, degrees clockwise from +Z."), Range(0f, 360f)]
        public float Direction;

        /// <summary>Wind strength; 1 bends a grass tip by about a third of its height. Default 0.5.</summary>
        [RuntimeAdjustable(Label = "Wind strength"), Tooltip("Wind strength (1 = strong breeze)."), Range(0f, 4f)]
        public float Strength;

        /// <summary>Speed at which gusts travel, metres per second. Default 4.</summary>
        [RuntimeAdjustable(Label = "Gust speed"), Tooltip("Speed at which gusts travel (m/s)."), Range(0f, 40f)]
        public float Speed;

        /// <summary>Sideways variation as a share of the strength. Default 0.3.</summary>
        [RuntimeAdjustable(Label = "Turbulence"), Tooltip("Sideways variation (share of the strength)."), Range(0f, 2f)]
        public float Turbulence;

        /// <summary>How strongly gusts vary the strength. Default 0.5.</summary>
        [RuntimeAdjustable(Label = "Gusts"), Tooltip("How strongly gusts vary the strength."), Range(0f, 2f)]
        public float Gust;

        /// <summary>Gust pulses per second. Default 0.15.</summary>
        [RuntimeAdjustable(Label = "Gust frequency"), Tooltip("Gust pulses per second."), Range(0f, 2f)]
        public float GustFrequency;

        /// <summary>Size of one gust noise tile in metres. Default 60.</summary>
        [RuntimeAdjustable(Label = "Gust size"), Tooltip("Size of the gust pattern (metres)."), Range(1f, 500f)]
        public float NoiseScale;

        /// <summary>Beyond this distance foliage sways without gusts and flutter (metres). Default 80.</summary>
        [RuntimeAdjustable(Label = "Wind detail distance"), Tooltip("Beyond this distance wind is simplified (metres)."), Range(0f, 2000f)]
        public float SimplifyDistance;

        /// <summary>Most wind zones evaluated at once, 1 to 16. Default 16.</summary>
        [RuntimeAdjustable(Label = "Wind zone limit"), Tooltip("Most wind zones evaluated at once."), Range(1, 16)]
        public int ZoneLimit;

        /// <summary>Defaults: High quality, a moderate breeze toward +X.</summary>
        public static WindSettings Default => new WindSettings
        {
            Quality = WindQuality.High, Direction = 90f, Strength = 0.5f, Speed = 4f, Turbulence = 0.3f, Gust = 0.5f, GustFrequency = 0.15f, NoiseScale = 60f,
            SimplifyDistance = 80f, ZoneLimit = 16,
        };

        /// <summary>Clamps the values into their ranges.</summary>
        public void Sanitize()
        {
            Quality = (WindQuality)Mathf.Clamp((int)Quality, 0, 3);
            Direction = float.IsNaN(Direction) ? 90f : Mathf.Repeat(Direction, 360f);
            Strength = Mathf.Clamp(Strength, 0f, 4f);
            Speed = Mathf.Clamp(Speed, 0f, 40f);
            Turbulence = Mathf.Clamp(Turbulence, 0f, 2f);
            Gust = Mathf.Clamp(Gust, 0f, 2f);
            GustFrequency = Mathf.Clamp(GustFrequency, 0f, 2f);
            NoiseScale = Mathf.Clamp(NoiseScale, 1f, 500f);
            SimplifyDistance = Mathf.Clamp(SimplifyDistance, 0f, 2000f);
            ZoneLimit = Mathf.Clamp(ZoneLimit, 1, 16);
        }
    }
}
