namespace LowPolyWorldbuilder.Wind
{
    /// <summary>Where a foliage type's wind mask comes from (WI-04, T-27).</summary>
    public enum WindMaskSource
    {
        /// <summary>
        /// Flexibility grows with the height above the pivot (0 at the pivot, 1 at the top of the mesh); the phase comes from
        /// the instance position. Works for every mesh, painted or not.
        /// </summary>
        HeightAbovePivot = 0,

        /// <summary>Painted vertex colours: R = flexibility (0 rigid, 1 free), G = phase (0 to 1).</summary>
        VertexColor = 1,
    }
}
