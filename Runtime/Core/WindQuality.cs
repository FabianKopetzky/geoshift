namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Wind quality levels (WI-07, T-27). Shared by the runtime settings and the wind system, which may not reference each
    /// other (DECISIONS.md T27-3).
    /// </summary>
    public enum WindQuality
    {
        /// <summary>No wind animation; materials draw their meshes unmoved.</summary>
        Off = 0,

        /// <summary>Sway only: no gust noise, no leaf or branch flutter.</summary>
        Low = 1,

        /// <summary>Sway with gusts from the noise texture, no flutter.</summary>
        Medium = 2,

        /// <summary>Sway, gusts and leaf and branch flutter (flutter and gusts only inside the simplify distance).</summary>
        High = 3,
    }
}
