using System.Collections.Generic;
using LowPolyWorldbuilder.Settings;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Inspectors
{
    /// <summary>
    /// UI Toolkit inspector of <see cref="WorldSettings"/> (T-21): the runtime-adjustable values grouped as
    /// <see cref="SettingsTable"/> lists them, the quality presets and the start preset. Also used inline by the
    /// <i>Project Settings &gt; Low Poly Worldbuilder</i> page.
    /// </summary>
    [CustomEditor(typeof(WorldSettings))]
    public sealed class WorldSettingsEditor : UnityEditor.Editor
    {
        /// <inheritdoc/>
        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            root.Add(new HelpBox("Defaults of loaded worlds. At runtime, world.Settings holds a copy that scripts and presets change live. " +
                                 "Chunk size, resolution and LOD levels are bake settings on the World asset.", HelpBoxMessageType.None));
            AddValueFields(root, serializedObject, "Values");

            root.Add(Header("Quality presets"));
            root.Add(new PropertyField(serializedObject.FindProperty("Presets"), "Presets") { tooltip = "Presets offered by ApplyPreset, lowest first." });
            var start = new PropertyField(serializedObject.FindProperty("StartPreset"), "Start preset")
            {
                tooltip = "Preset applied on top of the values when a world loads (empty: none).",
            };
            root.Add(start);
            return root;
        }

        /// <summary>
        /// Adds one property field per <see cref="SettingsTable"/> entry below <paramref name="valuesPath"/>, with a header
        /// per group. Optionally wraps each field (presets add an override toggle).
        /// </summary>
        internal static void AddValueFields(VisualElement root, SerializedObject so, string valuesPath,
            System.Func<SettingField, PropertyField, VisualElement> wrap = null)
        {
            SettingsTable table = SettingsTable.Default;
            string group = null;
            for (int i = 0; i < table.Count; i++)
            {
                SettingField f = table[i];
                if (f.Group != group)
                {
                    group = f.Group;
                    root.Add(Header(group));
                }

                SerializedProperty property = so.FindProperty(valuesPath + "." + f.Path);
                if (property == null)
                {
                    continue;
                }

                var field = new PropertyField(property, f.Label) { tooltip = f.Tooltip };
                field.Bind(so);
                root.Add(wrap != null ? wrap(f, field) : field);
            }
        }

        internal static Label Header(string text) =>
            new Label(text) { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 8, marginBottom = 2 } };
    }

    /// <summary>
    /// UI Toolkit inspector of <see cref="QualityPreset"/> (T-21): a toggle per setting chooses whether the preset sets it;
    /// only toggled settings are editable and applied.
    /// </summary>
    [CustomEditor(typeof(QualityPreset))]
    public sealed class QualityPresetEditor : UnityEditor.Editor
    {
        /// <inheritdoc/>
        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            root.Add(new HelpBox("Tick the settings this preset sets; the others keep their value when it is applied. " +
                                 "The asset name is the preset name for ApplyPreset.", HelpBoxMessageType.None));
            var preset = (QualityPreset)target;
            WorldSettingsEditor.AddValueFields(root, serializedObject, "Values", (f, field) =>
            {
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                var toggle = new Toggle { value = preset.IsOverridden(f.Path), tooltip = "Set by this preset", style = { marginRight = 4 } };
                field.style.flexGrow = 1f;
                field.SetEnabled(toggle.value);
                toggle.RegisterValueChangedCallback(e =>
                {
                    Undo.RecordObject(preset, "Change Preset Overrides");
                    List<string> list = preset.Overrides;
                    list.Remove(f.Path);
                    if (e.newValue)
                    {
                        list.Add(f.Path);
                    }

                    EditorUtility.SetDirty(preset);
                    field.SetEnabled(e.newValue);
                });
                row.Add(toggle);
                row.Add(field);
                return row;
            });
            return root;
        }
    }
}
