namespace LowPolyWorldbuilder.Wind
{
    /// <summary>Something that supplies a wind zone each frame, such as the <c>WorldWindZone</c> component.</summary>
    public interface IWindZoneSource
    {
        /// <summary>False while the zone should be ignored (disabled component).</summary>
        bool IsZoneActive { get; }

        /// <summary>The zone as it is now (read every frame; must not allocate).</summary>
        WindZoneData Zone { get; }
    }
}
