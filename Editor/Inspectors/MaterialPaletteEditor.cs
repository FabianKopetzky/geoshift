using LowPolyWorldbuilder.Terrain.Materials;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Inspectors
{
    /// <summary>
    /// UI Toolkit inspector of <see cref="MaterialPalette"/> (T-13): one foldout per entry with its index and a colour
    /// swatch, texture fields only for textured entries, top settings only when used, validation messages, and buttons
    /// to add, remove (last) or reset entries. Every edit goes through serialized properties, so undo works and the
    /// terrain updates immediately (<see cref="PaletteBinder"/> follows <see cref="MaterialPalette.Version"/>).
    /// </summary>
    [CustomEditor(typeof(MaterialPalette))]
    public sealed class MaterialPaletteEditor : UnityEditor.Editor
    {
        private VisualElement _entries;
        private VisualElement _issues;
        private SerializedProperty _entriesProperty;
        private int _builtCount = -1;

        /// <inheritdoc/>
        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            _entriesProperty = serializedObject.FindProperty("_entries");

            root.Add(new PropertyField(serializedObject.FindProperty("_textureSize"), "Texture Size")
            {
                tooltip = "Edge length of the texture array slices. Every texture is resampled to it.",
            });

            root.Add(new PropertyField(serializedObject.FindProperty("_blendNoise"), "Border Noise"));
            root.Add(new PropertyField(serializedObject.FindProperty("_blendNoiseScale"), "Border Noise Size (m)"));

            _issues = new VisualElement();
            root.Add(_issues);

            var header = new Label("Entries (material index: name)") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 6 } };
            root.Add(header);
            _entries = new VisualElement();
            root.Add(_entries);

            var buttons = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 6 } };
            buttons.Add(new Button(AddEntry) { text = "Add Entry", tooltip = "Append a new solid entry (at most 32)." });
            buttons.Add(new Button(RemoveLast) { text = "Remove Last", tooltip = "Remove the last entry. Entries in the middle keep their index." });
            buttons.Add(new Button(ResetDefaults) { text = "Reset to Defaults", tooltip = "Replace all entries with the default colours." });
            root.Add(buttons);

            Rebuild();
            root.TrackSerializedObjectValue(serializedObject, _ =>
            {
                if (_entriesProperty.arraySize != _builtCount)
                {
                    Rebuild();
                }

                RefreshIssues();
            });
            return root;
        }

        private void Rebuild()
        {
            serializedObject.Update();
            _entries.Clear();
            _builtCount = _entriesProperty.arraySize;
            for (int i = 0; i < _builtCount; i++)
            {
                _entries.Add(CreateEntry(_entriesProperty.GetArrayElementAtIndex(i), i));
            }

            _entries.Bind(serializedObject);
            RefreshIssues();
        }

        private static VisualElement CreateEntry(SerializedProperty entry, int index)
        {
            SerializedProperty nameProperty = entry.FindPropertyRelative(nameof(PaletteEntry.Name));
            SerializedProperty typeProperty = entry.FindPropertyRelative(nameof(PaletteEntry.Type));
            SerializedProperty side = entry.FindPropertyRelative(nameof(PaletteEntry.Side));
            SerializedProperty useTop = entry.FindPropertyRelative(nameof(PaletteEntry.UseTopSurface));
            SerializedProperty top = entry.FindPropertyRelative(nameof(PaletteEntry.Top));

            var foldout = new Foldout { value = false };
            var swatch = new VisualElement { style = { width = 14, height = 14, marginRight = 4, borderTopLeftRadius = 2 } };
            var titleRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            titleRow.Add(swatch);
            var title = new Label();
            titleRow.Add(title);
            foldout.hierarchy[0].Add(titleRow);

            void UpdateTitle()
            {
                title.text = index + ": " + nameProperty.stringValue + (typeProperty.enumValueIndex == (int)PaletteEntryType.Textured ? "  (textured)" : "");
                swatch.style.backgroundColor = side.FindPropertyRelative(nameof(PaletteSurface.Tint)).colorValue;
            }

            foldout.Add(new PropertyField(nameProperty));
            foldout.Add(new PropertyField(typeProperty));
            foldout.Add(new PropertyField(entry.FindPropertyRelative(nameof(PaletteEntry.SurfaceTag)), "Surface Tag"));

            VisualElement sideBox = CreateSurface(side, "All Surfaces / Sides", typeProperty);
            foldout.Add(sideBox);
            foldout.Add(new PropertyField(useTop, "Separate Top Surface"));
            var topGroup = new VisualElement();
            topGroup.Add(new PropertyField(entry.FindPropertyRelative(nameof(PaletteEntry.TopBlendAngle)), "Top Blend Angle"));
            topGroup.Add(new PropertyField(entry.FindPropertyRelative(nameof(PaletteEntry.TopBlendSoftness)), "Top Blend Softness"));
            topGroup.Add(CreateSurface(top, "Top Surface", typeProperty));
            foldout.Add(topGroup);

            void UpdateVisibility()
            {
                topGroup.style.display = useTop.boolValue ? DisplayStyle.Flex : DisplayStyle.None;
                UpdateTitle();
            }

            foldout.TrackPropertyValue(entry, _ => UpdateVisibility());
            UpdateVisibility();
            return foldout;
        }

        private static VisualElement CreateSurface(SerializedProperty surface, string label, SerializedProperty typeProperty)
        {
            var box = new VisualElement { style = { marginLeft = 8, marginTop = 4, marginBottom = 4 } };
            box.Add(new Label(label) { style = { unityFontStyleAndWeight = FontStyle.Bold } });
            box.Add(new PropertyField(surface.FindPropertyRelative(nameof(PaletteSurface.Tint)), "Colour / Tint"));
            var textures = new VisualElement();
            textures.Add(new PropertyField(surface.FindPropertyRelative(nameof(PaletteSurface.Albedo))));
            textures.Add(new PropertyField(surface.FindPropertyRelative(nameof(PaletteSurface.Normal)), "Normal Map"));
            textures.Add(new PropertyField(surface.FindPropertyRelative(nameof(PaletteSurface.Mask)), "Mask Map (R metal, G AO, A smooth)"));
            textures.Add(new PropertyField(surface.FindPropertyRelative(nameof(PaletteSurface.Scale)), "Scale (m per repeat)"));
            textures.Add(new PropertyField(surface.FindPropertyRelative(nameof(PaletteSurface.Sharpness)), "Triplanar Sharpness"));
            textures.Add(new PropertyField(surface.FindPropertyRelative(nameof(PaletteSurface.NormalStrength)), "Normal Strength"));
            box.Add(textures);

            void UpdateTextures() => textures.style.display =
                typeProperty.enumValueIndex == (int)PaletteEntryType.Textured ? DisplayStyle.Flex : DisplayStyle.None;
            box.TrackPropertyValue(typeProperty, _ => UpdateTextures());
            UpdateTextures();
            return box;
        }

        private void RefreshIssues()
        {
            _issues.Clear();
            foreach (string issue in ((MaterialPalette)target).Validate())
            {
                _issues.Add(new HelpBox(issue, HelpBoxMessageType.Warning));
            }
        }

        private void AddEntry()
        {
            var palette = (MaterialPalette)target;
            if (palette.Count >= MaterialPalette.MaxEntries)
            {
                return;
            }

            Undo.RecordObject(palette, "Add Palette Entry");
            palette.Add(PaletteEntry.CreateSolid("Material " + palette.Count, Color.gray));
            EditorUtility.SetDirty(palette);
            Rebuild();
        }

        private void RemoveLast()
        {
            var palette = (MaterialPalette)target;
            Undo.RecordObject(palette, "Remove Palette Entry");
            palette.RemoveLast();
            EditorUtility.SetDirty(palette);
            Rebuild();
        }

        private void ResetDefaults()
        {
            var palette = (MaterialPalette)target;
            if (!EditorUtility.DisplayDialog("Reset Palette", "Replace all entries with the default colours?", "Reset", "Cancel"))
            {
                return;
            }

            Undo.RecordObject(palette, "Reset Palette");
            palette.ResetToDefaults();
            EditorUtility.SetDirty(palette);
            Rebuild();
        }
    }
}
