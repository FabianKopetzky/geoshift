using UnityEngine;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>Shows an <c>int</c> field as a GameObject layer dropdown in the inspector.</summary>
    public sealed class LayerFieldAttribute : PropertyAttribute
    {
    }

    /// <summary>Shows a <c>string</c> field as a tag dropdown in the inspector.</summary>
    public sealed class TagFieldAttribute : PropertyAttribute
    {
    }
}
