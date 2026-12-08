using LowPolyWorldbuilder.Core;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>Layer dropdown for fields marked with <see cref="LayerFieldAttribute"/>.</summary>
    [CustomPropertyDrawer(typeof(LayerFieldAttribute))]
    internal sealed class LayerFieldDrawer : PropertyDrawer
    {
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            EditorGUI.BeginProperty(position, label, property);
            property.intValue = EditorGUI.LayerField(position, label, property.intValue);
            EditorGUI.EndProperty();
        }
    }

    /// <summary>Tag dropdown for fields marked with <see cref="TagFieldAttribute"/>.</summary>
    [CustomPropertyDrawer(typeof(TagFieldAttribute))]
    internal sealed class TagFieldDrawer : PropertyDrawer
    {
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            EditorGUI.BeginProperty(position, label, property);
            property.stringValue = EditorGUI.TagField(position, label, string.IsNullOrEmpty(property.stringValue) ? "Untagged" : property.stringValue);
            EditorGUI.EndProperty();
        }
    }
}
