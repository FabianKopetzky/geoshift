using System.Collections.Generic;
using UnityEngine;

namespace LowPolyWorldbuilder.Settings
{
    /// <summary>
    /// Default runtime settings and quality presets (RT-40, RT-41), edited in the editor. Loaded worlds copy the values
    /// into their own <see cref="WorldRuntimeSettings"/> (<c>world.Settings</c>), so changing a loaded world never changes
    /// the asset.
    /// </summary>
    /// <remarks>
    /// One project-wide asset lives at <c>Resources/LowPolyWorldbuilderSettings</c> (created and edited on
    /// <i>Project Settings &gt; Low Poly Worldbuilder</i>, saved under <c>Assets/_WorldData/Resources/</c>). A world asset or a World
    /// Bootstrap may reference another <see cref="WorldSettings"/> asset to override it (product owner 2026-12-09).
    /// </remarks>
    [CreateAssetMenu(menuName = "Low Poly Worldbuilder/World Settings", fileName = "WorldSettings", order = 20)]
    public sealed class WorldSettings : ScriptableObject
    {
        /// <summary>Resources path of the project-wide settings asset.</summary>
        public const string ResourcesPath = "LowPolyWorldbuilderSettings";

        /// <summary>Default values.</summary>
        public WorldSettingsValues Values = new WorldSettingsValues();

        /// <summary>Quality presets offered by <see cref="WorldRuntimeSettings.ApplyPreset(string)"/>, lowest first.</summary>
        public List<QualityPreset> Presets = new List<QualityPreset>();

        /// <summary>Preset applied on top of <see cref="Values"/> when a world loads; empty applies none.</summary>
        public string StartPreset = "";

        /// <summary>
        /// The project-wide settings asset, or null if the project has none (then <see cref="CreateDefault"/> applies).
        /// Not cached: the caller keeps the result.
        /// </summary>
        public static WorldSettings LoadProjectSettings() => Resources.Load<WorldSettings>(ResourcesPath);

        /// <summary>
        /// The settings a world uses: <paramref name="preferred"/> if set, else the project-wide asset, else built-in
        /// defaults created in memory.
        /// </summary>
        public static WorldSettings Resolve(WorldSettings preferred)
        {
            if (preferred != null)
            {
                return preferred;
            }

            WorldSettings project = LoadProjectSettings();
            return project != null ? project : CreateDefault();
        }

        /// <summary>
        /// Creates default settings with the four built-in presets, in memory (not saved). The caller destroys them with
        /// <see cref="DestroyWithPresets"/>.
        /// </summary>
        public static WorldSettings CreateDefault()
        {
            var settings = CreateInstance<WorldSettings>();
            settings.name = "Default World Settings";
            settings.hideFlags = HideFlags.DontSave;
            foreach (string name in QualityPreset.BuiltInNames)
            {
                QualityPreset preset = QualityPreset.CreateBuiltIn(name);
                preset.hideFlags = HideFlags.DontSave;
                settings.Presets.Add(preset);
            }

            return settings;
        }

        /// <summary>Destroys in-memory settings and their presets (from <see cref="CreateDefault"/>). Ignores saved assets.</summary>
        public static void DestroyWithPresets(WorldSettings settings)
        {
            if (settings == null || (settings.hideFlags & HideFlags.DontSave) == 0)
            {
                return;
            }

            foreach (QualityPreset p in settings.Presets)
            {
                if (p != null && (p.hideFlags & HideFlags.DontSave) != 0)
                {
                    DestroySafe(p);
                }
            }

            DestroySafe(settings);
        }

        private static void DestroySafe(Object obj)
        {
            if (Application.isPlaying)
            {
                Destroy(obj);
            }
            else
            {
                DestroyImmediate(obj);
            }
        }

        /// <summary>The preset with this name (case-insensitive), or null.</summary>
        public QualityPreset FindPreset(string presetName)
        {
            if (Presets == null || string.IsNullOrEmpty(presetName))
            {
                return null;
            }

            foreach (QualityPreset p in Presets)
            {
                if (p != null && string.Equals(p.name, presetName, System.StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }

            return null;
        }

        private void OnValidate() => Values?.Sanitize();
    }
}
