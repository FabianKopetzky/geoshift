namespace LowPolyWorldbuilder.Wind
{
    /// <summary>The volume of a wind zone (WI-01).</summary>
    public enum WindZoneShape
    {
        /// <summary>An oriented box; size and falloff in metres.</summary>
        Box = 0,

        /// <summary>A sphere; radius and falloff in metres.</summary>
        Sphere = 1,

        /// <summary>Everywhere: a global override of the world's wind, blended by priority.</summary>
        Global = 2,
    }
}
