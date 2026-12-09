using LowPolyWorldbuilder.Editor.Brushes;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>
    /// The <i>Preferences &gt; Low Poly Worldbuilder</i> page (UX-01, UX-06): saves the current brush, sculpt and paint
    /// settings as named tool presets and applies or deletes them. Presets are per user (preferences folder), so they
    /// persist across sessions and projects.
    /// </summary>
    public static class ToolPresetsProvider
    {
        /// <summary>Settings path of the page.</summary>
        public const string Path = "Preferences/Low Poly Worldbuilder";

        [SettingsProvider]
        private static SettingsProvider Create()
        {
            return new SettingsProvider(Path, SettingsScope.User)
            {
                label = "Low Poly Worldbuilder",
                keywords = new[] { "brush", "preset", "sculpt", "paint", "tool" },
                activateHandler = (search, root) => Build(root),
            };
        }

        /// <summary>Opens the page.</summary>
        [MenuItem("Window/Low Poly Worldbuilder/Tool Presets", priority = 2001)]
        public static void Open() => SettingsService.OpenUserPreferences(Path);

        private static void Build(VisualElement root)
        {
            root.Clear();
            var page = new VisualElement { style = { paddingLeft = 10, paddingRight = 10, paddingTop = 4 } };
            root.Add(page);
            page.Add(new Label("Low Poly Worldbuilder") { style = { fontSize = 19, unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 6 } });
            page.Add(new Label("Tool presets") { style = { unityFontStyleAndWeight = FontStyle.Bold, fontSize = 14 } });
            page.Add(new HelpBox("A preset stores the brush (shape, size, strength), the sculpt tool settings and the paint settings. " +
                                 "The current settings are kept between sessions anyway; presets let you switch between set-ups.", HelpBoxMessageType.None));

            BrushSession session = BrushSession.instance;
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 4, marginBottom = 6 } };
            var name = new TextField("Name") { value = "My Preset", style = { flexGrow = 1 } };
            row.Add(name);
            row.Add(new Button(() =>
            {
                if (!string.IsNullOrWhiteSpace(name.value))
                {
                    session.SavePreset(name.value);
                    Build(root);
                }
            }) { text = "Save Current", tooltip = "Save the current brush and tool settings under this name (replaces a preset of the same name)." });
            page.Add(row);

            if (session.Presets.Count == 0)
            {
                page.Add(new Label("No presets saved yet.") { style = { unityFontStyleAndWeight = FontStyle.Italic } });
            }

            for (int i = 0; i < session.Presets.Count; i++)
            {
                string presetName = session.Presets[i].Name;
                var line = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
                line.Add(new Label(presetName) { style = { flexGrow = 1 } });
                line.Add(new Button(() => session.ApplyPreset(presetName)) { text = "Apply" });
                line.Add(new Button(() =>
                {
                    session.DeletePreset(presetName);
                    Build(root);
                }) { text = "Delete" });
                page.Add(line);
            }
        }
    }
}
