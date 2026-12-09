using System;

namespace LowPolyWorldbuilder.Settings
{
    /// <summary>
    /// Marks a settings field that may change while a world is loaded (RT-40). <see cref="SettingsTable"/> finds every
    /// marked field once by reflection; the inspector, the Project Settings page, JSON and quality presets all work from
    /// that table, so a new setting needs only this attribute.
    /// </summary>
    /// <remarks>
    /// Put it on leaf fields (float, int, bool or enum). Struct fields of <see cref="WorldSettingsValues"/> (for example
    /// <see cref="LayerRadii"/>) are searched for marked leaves; the struct's field name becomes the group.
    /// </remarks>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class RuntimeAdjustableAttribute : Attribute
    {
        /// <summary>Display label; empty uses the field name split into words.</summary>
        public string Label { get; set; }

        /// <summary>Group heading; empty uses the containing struct's field name (or "General").</summary>
        public string Group { get; set; }
    }
}
