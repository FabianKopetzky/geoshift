namespace LowPolyWorldbuilder.Terrain.Materials
{
    /// <summary>Terrain shading style (TC-04). The value is the terrain shader's <c>_ShadingStyle</c> property.</summary>
    public enum ShadingStyle
    {
        /// <summary>Flat shaded facets.</summary>
        Faceted = 0,

        /// <summary>Smooth vertex normals.</summary>
        Smooth = 1,

        /// <summary>Faceted where the surface bends more than the hybrid angle, smooth elsewhere.</summary>
        Hybrid = 2,

        /// <summary>
        /// Stylised low-poly rock: flat shaded, on a surface the mesher chisels into larger flat facets, thin bevels and
        /// patches of small facets (<c>RockFacets</c>; size, relief, detail and bevel on the world asset).
        /// </summary>
        Rocky = 3,
    }
}
