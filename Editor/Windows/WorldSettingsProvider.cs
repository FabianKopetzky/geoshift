using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>Creates and finds the project-wide <see cref="WorldSettings"/> asset (T-21).</summary>
    public static class WorldSettingsAssets
    {
        /// <summary>Where the project-wide settings asset is created (a Resources folder, so players can load it).</summary>
        public const string ProjectSettingsPath = PackagePaths.DefaultWorldDataFolder + "/Resources/" + WorldSettings.ResourcesPath + ".asset";

        /// <summary>Where the built-in quality preset assets are created.</summary>
        public const string PresetFolder = PackagePaths.DefaultWorldDataFolder + "/Settings/Quality Presets";

        /// <summary>The project-wide settings asset, or null if the project has none yet.</summary>
        public static WorldSettings FindProjectSettings() => WorldSettings.LoadProjectSettings();

        /// <summary>Returns the project-wide settings, creating them (with Low, Medium, High and Ultra presets) if missing.</summary>
        public static WorldSettings GetOrCreateProjectSettings()
        {
            WorldSettings existing = FindProjectSettings();
            return existing != null ? existing : CreateSettingsAsset(ProjectSettingsPath, PresetFolder);
        }

        /// <summary>
        /// Creates a settings asset at <paramref name="assetPath"/> with the four built-in presets as assets in
        /// <paramref name="presetFolder"/> (existing preset assets of the same name are reused). High is the start preset.
        /// </summary>
        public static WorldSettings CreateSettingsAsset(string assetPath, string presetFolder)
        {
            EnsureFolder(Path.GetDirectoryName(assetPath)?.Replace('\\', '/'));
            EnsureFolder(presetFolder);
            var settings = ScriptableObject.CreateInstance<WorldSettings>();
            foreach (string name in QualityPreset.BuiltInNames)
            {
                string path = presetFolder + "/" + name + ".asset";
                var preset = AssetDatabase.LoadAssetAtPath<QualityPreset>(path);
                if (preset == null)
                {
                    preset = QualityPreset.CreateBuiltIn(name);
                    AssetDatabase.CreateAsset(preset, path);
                }

                settings.Presets.Add(preset);
            }

            settings.StartPreset = "High";
            AssetDatabase.CreateAsset(settings, assetPath);
            AssetDatabase.SaveAssets();
            return settings;
        }

        private static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }

    /// <summary>
    /// The <i>Project Settings &gt; Low Poly Worldbuilder</i> page (UX-01, T-21): the project-wide runtime settings and quality
    /// presets (created on first use), and editor options of later tickets.
    /// </summary>
    public static class WorldSettingsProvider
    {
        /// <summary>Settings path of the page.</summary>
        public const string Path = "Project/Low Poly Worldbuilder";

        [SettingsProvider]
        private static SettingsProvider Create()
        {
            return new SettingsProvider(Path, SettingsScope.Project)
            {
                label = "Low Poly Worldbuilder",
                keywords = new[] { "world", "streaming", "radius", "LOD", "quality", "preset", "far distance", "bake" },
                activateHandler = (search, root) => Build(root),
            };
        }

        /// <summary>Opens the page.</summary>
        [MenuItem("Window/Low Poly Worldbuilder/Project Settings", priority = 2000)]
        public static void Open() => SettingsService.OpenProjectSettings(Path);

        private static void Build(VisualElement root)
        {
            root.Clear();
            var scroll = new ScrollView { style = { paddingLeft = 10, paddingRight = 10, paddingTop = 4 } };
            root.Add(scroll);
            scroll.Add(new Label("Low Poly Worldbuilder") { style = { fontSize = 19, unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 6 } });

            scroll.Add(new Label("Runtime settings") { style = { unityFontStyleAndWeight = FontStyle.Bold, fontSize = 14, marginTop = 4 } });
            WorldSettings settings = WorldSettingsAssets.FindProjectSettings();
            if (settings == null)
            {
                scroll.Add(new HelpBox("No project settings yet; worlds use the built-in defaults. Create them to edit the defaults and quality presets. " +
                                       "They are saved at " + WorldSettingsAssets.ProjectSettingsPath + ".", HelpBoxMessageType.Info));
                scroll.Add(new Button(() =>
                {
                    WorldSettingsAssets.GetOrCreateProjectSettings();
                    Build(root);
                }) { text = "Create Settings" });
            }
            else
            {
                var asset = new ObjectField("Asset") { objectType = typeof(WorldSettings), value = settings };
                asset.SetEnabled(false);
                scroll.Add(asset);
                scroll.Add(new InspectorElement(settings));
            }

            foreach (System.Action<VisualElement> section in ExtraSections())
            {
                section(scroll);
            }
        }

        /// <summary>Further page sections (Play Mode and build options, T-22).</summary>
        private static System.Collections.Generic.IEnumerable<System.Action<VisualElement>> ExtraSections()
        {
            yield return AddPlayModeAndBuild;
        }

        private static void AddPlayModeAndBuild(VisualElement page)
        {
            Editor.Core.WorldEditorSettings s = Editor.Core.WorldEditorSettings.instance;
            page.Add(new Label("Play Mode, builds and preview") { style = { unityFontStyleAndWeight = FontStyle.Bold, fontSize = 14, marginTop = 12 } });
            var bake = new Toggle("Bake before Play Mode") { value = s.BakeBeforePlayMode, tooltip = "Bake changed chunks of the open worlds before Play Mode starts (an unchanged world only checks)." };
            bake.RegisterValueChangedCallback(e => s.BakeBeforePlayMode = e.newValue);
            var stream = new Toggle("Stream World Scenes") { value = s.StreamWorldScenes,
                tooltip = "World Scenes without a World Bootstrap stream their baked world around the main camera in Play Mode and in builds. Off: the authoring view in Play Mode, nothing in builds." };
            stream.RegisterValueChangedCallback(e => s.StreamWorldScenes = e.newValue);
            var build = new Toggle("Bake on build") { value = s.BakeOnBuild, tooltip = "Bake the worlds a player build uses before building. Off: the build fails if a world was never baked." };
            build.RegisterValueChangedCallback(e => s.BakeOnBuild = e.newValue);
            var preview = new Slider("Preview view distance", 0.1f, 2f) { value = s.PreviewViewDistanceScale, showInputField = true,
                tooltip = "Scales the view distances of the Streaming Preview (Window > Low Poly Worldbuilder > Streaming Preview)." };
            preview.RegisterValueChangedCallback(e => s.PreviewViewDistanceScale = e.newValue);
            page.Add(bake);
            page.Add(stream);
            page.Add(build);
            page.Add(preview);
            page.Add(new HelpBox("Command-line bake for CI: -executeMethod LowPolyWorldbuilder.Editor.Baking.BakeCommand.Run [-lpwWorld <name>] [-lpwClean] [-lpwOut <folder>]",
                HelpBoxMessageType.None));
        }
    }
}
