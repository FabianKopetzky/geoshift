namespace LowPolyWorldbuilder.Wind
{
    /// <summary>How wind moves a foliage type (WI-03). The animation itself comes in T-27; T-23 stores the setting.</summary>
    public enum WindMode
    {
        /// <summary>Never affected by wind.</summary>
        None = 0,

        /// <summary>Bends from the base, strongest at the tip.</summary>
        Grass = 1,

        /// <summary>Whole-plant sway plus leaf flutter.</summary>
        Bush = 2,

        /// <summary>Trunk sway, branch and leaf flutter.</summary>
        Tree = 3,

        /// <summary>The type's own shader, using the provided subgraph.</summary>
        Custom = 4,
    }
}
