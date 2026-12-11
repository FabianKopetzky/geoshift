namespace LowPolyWorldbuilder.Wind
{
    /// <summary>How a wind zone combines with the wind beneath it (WI-01).</summary>
    public enum WindBlendMode
    {
        /// <summary>Adds the zone's wind vector, turbulence and gust to the wind beneath.</summary>
        Additive = 0,

        /// <summary>Replaces the wind beneath, fading over the falloff distance.</summary>
        Override = 1,
    }
}
