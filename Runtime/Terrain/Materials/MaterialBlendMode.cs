namespace LowPolyWorldbuilder.Terrain.Materials
{
    /// <summary>
    /// World-level material blend mode (MP-03). The value is the global shader float <c>_LPW_BlendMode</c>, so switching
    /// is instant and needs neither a remesh nor a material change.
    /// </summary>
    public enum MaterialBlendMode
    {
        /// <summary>Smooth transitions between the materials of a surface.</summary>
        Blended = 0,

        /// <summary>Each triangle shows its dominant material only (crisp low poly look).</summary>
        HardEdged = 1,
    }
}
