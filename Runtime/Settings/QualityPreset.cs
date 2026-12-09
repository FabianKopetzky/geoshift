using System;
using System.Collections.Generic;
using UnityEngine;

namespace LowPolyWorldbuilder.Settings
{
    /// <summary>
    /// A named quality preset (RT-41): values for a chosen subset of the runtime settings. Applying it copies only the
    /// listed settings, so presets change view quality and leave gameplay settings such as the collision radius alone.
    /// </summary>
    /// <remarks>
    /// The asset name is the preset's name for <see cref="WorldRuntimeSettings.ApplyPreset(string)"/>. Low, Medium, High
    /// and Ultra are created with the project settings; any further preset asset is a custom preset.
    /// </remarks>
    [CreateAssetMenu(menuName = "Low Poly Worldbuilder/Quality Preset", fileName = "QualityPreset", order = 21)]
    public sealed class QualityPreset : ScriptableObject
    {
        /// <summary>Names of the built-in presets, lowest first.</summary>
        public static readonly string[] BuiltInNames = { "Low", "Medium", "High", "Ultra" };

        /// <summary>The preset's values; only the settings named in <see cref="Overrides"/> are applied.</summary>
        public WorldSettingsValues Values = new WorldSettingsValues();

        /// <summary><see cref="SettingField.Path"/>s of the settings this preset sets.</summary>
        public List<string> Overrides = new List<string>();

        /// <summary>True if the preset sets the setting at <paramref name="path"/>.</summary>
        public bool IsOverridden(string path) => Overrides != null && Overrides.Contains(path);

        /// <summary>Copies the overridden settings into <paramref name="target"/>.</summary>
        public void ApplyTo(WorldSettingsValues target)
        {
            if (target == null || Overrides == null || Values == null)
            {
                return;
            }

            SettingsTable table = SettingsTable.Default;
            for (int i = 0; i < Overrides.Count; i++)
            {
                table.Find(Overrides[i])?.Copy(Values, target);
            }
        }

        /// <summary>True if every overridden setting of <paramref name="values"/> equals the preset's.</summary>
        public bool Matches(WorldSettingsValues values)
        {
            if (values == null || Overrides == null || Values == null)
            {
                return false;
            }

            SettingsTable table = SettingsTable.Default;
            for (int i = 0; i < Overrides.Count; i++)
            {
                SettingField f = table.Find(Overrides[i]);
                if (f != null && !f.AreEqual(Values, values))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Creates one of the built-in presets in memory (product owner 2026-12-09, DECISIONS T21-3). It sets view radius,
        /// far distance, LOD bias and hysteresis, frame budget and concurrent loads; High equals the defaults.
        /// </summary>
        /// <param name="name">Low, Medium, High or Ultra.</param>
        /// <exception cref="ArgumentException">Not a built-in name.</exception>
        public static QualityPreset CreateBuiltIn(string name)
        {
            int level = Array.IndexOf(BuiltInNames, name);
            if (level < 0)
            {
                throw new ArgumentException("Not a built-in quality preset: " + name, nameof(name));
            }

            float[] visual = { 750f, 1000f, 1500f, 2000f };
            float[] far = { 1500f, 2000f, 3000f, 4500f };
            float[] bias = { 0.6f, 0.8f, 1f, 1.4f };
            float[] hysteresis = { 24f, 16f, 16f, 16f };
            float[] budget = { 1.5f, 2f, 2f, 3f };
            int[] loads = { 4, 6, 8, 12 };

            var preset = CreateInstance<QualityPreset>();
            preset.name = name;
            WorldSettingsValues v = preset.Values;
            v.Radii.TerrainVisual = visual[level];
            v.FarDistance = far[level];
            v.Lod.Bias = bias[level];
            v.Lod.Hysteresis = hysteresis[level];
            v.Streaming.FrameBudgetMilliseconds = budget[level];
            v.Streaming.MaxConcurrentLoads = loads[level];
            preset.Overrides.AddRange(BuiltInOverrides());
            return preset;
        }

        /// <summary>The settings the built-in presets set.</summary>
        public static string[] BuiltInOverrides() => new[]
        {
            "Radii.TerrainVisual", "FarDistance", "Lod.Bias", "Lod.Hysteresis", "Streaming.FrameBudgetMilliseconds", "Streaming.MaxConcurrentLoads",
        };
    }
}
