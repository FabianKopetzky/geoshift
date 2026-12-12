using System;
using UnityEngine;

namespace LowPolyWorldbuilder.Settings
{
    /// <summary>Runtime settings of world elements (T-30, WE-05): the light budget.</summary>
    [Serializable]
    public struct ElementSettings
    {
        /// <summary>Most realtime lights of streamed elements enabled at once (priority first, then distance). Default 32.</summary>
        [RuntimeAdjustable(Label = "Max realtime lights"), Tooltip("Most realtime element lights enabled at once (URP Forward+)."), Range(0, 256)]
        public int MaxRealtimeLights;

        /// <summary>Most element lights casting shadows at once. Default 4.</summary>
        [RuntimeAdjustable(Label = "Max shadow-casting lights"), Tooltip("Most element lights that cast shadows at once."), Range(0, 64)]
        public int MaxShadowLights;

        /// <summary>Defaults: 32 realtime lights, 4 with shadows (product owner, 2026-12-12).</summary>
        public static ElementSettings Default => new ElementSettings { MaxRealtimeLights = 32, MaxShadowLights = 4 };

        /// <summary>Clamps values into their valid ranges.</summary>
        public void Sanitize()
        {
            MaxRealtimeLights = Mathf.Clamp(MaxRealtimeLights, 0, 256);
            MaxShadowLights = Mathf.Clamp(MaxShadowLights, 0, Mathf.Min(64, MaxRealtimeLights));
        }
    }
}
