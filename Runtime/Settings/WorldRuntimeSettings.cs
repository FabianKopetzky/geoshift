using System;
using System.Collections.Generic;
using UnityEngine;

namespace LowPolyWorldbuilder.Settings
{
    /// <summary>
    /// The runtime-mutable settings of one loaded world (RT-40), at <c>world.Settings</c>. Starts as a copy of the
    /// world's <see cref="WorldSettings"/> asset; every change raises <see cref="OnSettingsChanged"/> and the world applies
    /// it to streaming, LOD and the distant terrain on the spot (no reload).
    /// </summary>
    /// <remarks>
    /// Change a group through its property (<see cref="Radii"/>, <see cref="Streaming"/>, <see cref="Lod"/>,
    /// <see cref="FarDistance"/>, <see cref="ViewDistanceScale"/>), apply a preset, or edit <see cref="Values"/> directly
    /// and call <see cref="NotifyChanged"/>. Applying a change to a world allocates nothing.
    /// </remarks>
    public sealed class WorldRuntimeSettings
    {
        /// <summary>Preset name reported by <see cref="ActivePreset"/> when the values match no preset.</summary>
        public const string CustomPresetName = "Custom";

        private readonly WorldSettingsValues _defaults;
        private readonly List<QualityPreset> _presets = new List<QualityPreset>();
        private string _appliedPreset = "";

        /// <summary>Creates the mirror of a settings asset (see <see cref="WorldSettings.Resolve"/>).</summary>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
        public WorldRuntimeSettings(WorldSettings source)
        {
            WorldSettings settings = source != null ? source : throw new ArgumentNullException(nameof(source));
            _defaults = (settings.Values ?? new WorldSettingsValues()).Clone();
            _defaults.Sanitize();
            Values = _defaults.Clone();
            if (settings.Presets != null)
            {
                foreach (QualityPreset p in settings.Presets)
                {
                    if (p != null)
                    {
                        _presets.Add(p);
                    }
                }
            }

            QualityPreset start = settings.FindPreset(settings.StartPreset);
            if (start != null)
            {
                start.ApplyTo(Values);
                start.ApplyTo(_defaults);
                _appliedPreset = start.name;
            }

            Source = source;
        }

        /// <summary>The asset these settings were created from.</summary>
        public WorldSettings Source { get; }

        /// <summary>The live values. After editing them directly, call <see cref="NotifyChanged"/>.</summary>
        public WorldSettingsValues Values { get; }

        /// <summary>Raised after any change, with these settings (RT-40, RT-52).</summary>
        public event Action<WorldRuntimeSettings> OnSettingsChanged;

        /// <summary>Incremented on every change.</summary>
        public int Version { get; private set; }

        /// <summary>The available quality presets, lowest first.</summary>
        public IReadOnlyList<QualityPreset> Presets => _presets;

        /// <summary>
        /// The name of the preset whose values are in effect, or <see cref="CustomPresetName"/> after an edit that differs
        /// from the last applied preset.
        /// </summary>
        public string ActivePreset
        {
            get
            {
                QualityPreset applied = FindPreset(_appliedPreset);
                return applied != null && applied.Matches(Values) ? applied.name : CustomPresetName;
            }
        }

        /// <summary>Scales view radius, LOD distances and far distance (RT-41 options-menu helper), 0.25 to 2.</summary>
        public float ViewDistanceScale
        {
            get => Values.ViewDistanceScale;
            set
            {
                Values.ViewDistanceScale = value;
                NotifyChanged();
            }
        }

        /// <summary>Far distance of the distant terrain in metres (before <see cref="ViewDistanceScale"/>).</summary>
        public float FarDistance
        {
            get => Values.FarDistance;
            set
            {
                Values.FarDistance = value;
                NotifyChanged();
            }
        }

        /// <summary>Layer radii (before <see cref="ViewDistanceScale"/>). Applies to the world's own interest sources.</summary>
        public LayerRadii Radii
        {
            get => Values.Radii;
            set
            {
                Values.Radii = value;
                NotifyChanged();
            }
        }

        /// <summary>Streamer tuning: frame budget, concurrent loads, unload margin, view weight.</summary>
        public StreamingSettings Streaming
        {
            get => Values.Streaming;
            set
            {
                Values.Streaming = value;
                NotifyChanged();
            }
        }

        /// <summary>LOD rings, hysteresis, bias and cross-fade (before <see cref="ViewDistanceScale"/>).</summary>
        public LodPolicy Lod
        {
            get => Values.Lod;
            set
            {
                Values.Lod = value;
                NotifyChanged();
            }
        }

        /// <summary>Foliage density, draw distance multipliers and shadow distance (FO-34).</summary>
        public FoliageSettings Foliage
        {
            get => Values.Foliage;
            set
            {
                Values.Foliage = value;
                NotifyChanged();
            }
        }

        /// <summary>Global wind and wind quality (T-27).</summary>
        public WindSettings Wind
        {
            get => Values.Wind;
            set
            {
                Values.Wind = value;
                NotifyChanged();
            }
        }

        /// <summary>Light budget of world elements (T-30).</summary>
        public ElementSettings Elements
        {
            get => Values.Elements;
            set
            {
                Values.Elements = value;
                NotifyChanged();
            }
        }

        /// <summary>Foliage density, 0 to 1 (FO-34): a shortcut for <see cref="Foliage"/>.Density.</summary>
        public float FoliageDensity
        {
            get => Values.Foliage.Density;
            set
            {
                Values.Foliage.Density = value;
                NotifyChanged();
            }
        }

        /// <summary>Radii in effect (visual radius scaled).</summary>
        public LayerRadii EffectiveRadii => Values.EffectiveRadii;

        /// <summary>LOD policy in effect (bias scaled).</summary>
        public LodPolicy EffectiveLod => Values.EffectiveLod;

        /// <summary>Far distance in effect (scaled).</summary>
        public float EffectiveFarDistance => Values.EffectiveFarDistance;

        /// <summary>Clamps the values and raises <see cref="OnSettingsChanged"/>. Call after editing <see cref="Values"/>.</summary>
        public void NotifyChanged()
        {
            Values.Sanitize();
            Version++;
            OnSettingsChanged?.Invoke(this);
        }

        /// <summary>The preset with this name (case-insensitive), or null.</summary>
        public QualityPreset FindPreset(string presetName)
        {
            if (string.IsNullOrEmpty(presetName))
            {
                return null;
            }

            for (int i = 0; i < _presets.Count; i++)
            {
                if (string.Equals(_presets[i].name, presetName, StringComparison.OrdinalIgnoreCase))
                {
                    return _presets[i];
                }
            }

            return null;
        }

        /// <summary>Applies a preset by name (RT-41). Returns false if there is no such preset.</summary>
        public bool ApplyPreset(string presetName)
        {
            QualityPreset preset = FindPreset(presetName);
            if (preset == null)
            {
                return false;
            }

            ApplyPreset(preset);
            return true;
        }

        /// <summary>Applies a preset (custom presets need not be in <see cref="Presets"/>).</summary>
        public void ApplyPreset(QualityPreset preset)
        {
            if (preset == null)
            {
                throw new ArgumentNullException(nameof(preset));
            }

            preset.ApplyTo(Values);
            _appliedPreset = preset.name;
            if (FindPreset(preset.name) == null)
            {
                _presets.Add(preset);
            }

            NotifyChanged();
        }

        /// <summary>
        /// Makes the current values the ones <see cref="ResetToDefaults"/> returns to (used when a world loads with explicit
        /// start values). Raises no event.
        /// </summary>
        public void CaptureDefaults()
        {
            Values.Sanitize();
            _defaults.CopyFrom(Values);
        }

        /// <summary>Restores the values the world loaded with.</summary>
        public void ResetToDefaults()
        {
            Values.CopyFrom(_defaults);
            QualityPreset start = Source != null ? Source.FindPreset(Source.StartPreset) : null; // destroyed source: no preset
            _appliedPreset = start != null ? start.name : "";
            NotifyChanged();
        }

        /// <summary>Serialises the values and the active preset name to JSON (RT-42).</summary>
        public string ToJson(bool prettyPrint = false)
        {
            var doc = new SettingsDocument { Preset = ActivePreset, Values = Values };
            return JsonUtility.ToJson(doc, prettyPrint);
        }

        /// <summary>
        /// Reads values from JSON written by <see cref="ToJson"/> (RT-42). Settings missing from the JSON keep their
        /// current value, so files from older versions still load. Raises <see cref="OnSettingsChanged"/>.
        /// </summary>
        /// <exception cref="ArgumentException">The text is not valid JSON.</exception>
        public void FromJson(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                throw new ArgumentException("Empty settings JSON.", nameof(json));
            }

            var doc = new SettingsDocument { Values = Values.Clone() };
            JsonUtility.FromJsonOverwrite(json, doc);
            Values.CopyFrom(doc.Values);
            _appliedPreset = doc.Preset ?? "";
            NotifyChanged();
        }

        [Serializable]
        private sealed class SettingsDocument
        {
            public string Preset;
            public WorldSettingsValues Values;
        }
    }

    /// <summary>Saves and restores <see cref="WorldRuntimeSettings"/> in <see cref="PlayerPrefs"/> as JSON (RT-42).</summary>
    public static class WorldSettingsPrefs
    {
        /// <summary>Default PlayerPrefs key.</summary>
        public const string DefaultKey = "LowPolyWorldbuilder.Settings";

        /// <summary>Writes the settings under <paramref name="key"/> and saves PlayerPrefs.</summary>
        public static void Save(WorldRuntimeSettings settings, string key = DefaultKey)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            PlayerPrefs.SetString(key, settings.ToJson());
            PlayerPrefs.Save();
        }

        /// <summary>Reads the settings stored under <paramref name="key"/>; false (nothing changed) if there are none.</summary>
        public static bool Load(WorldRuntimeSettings settings, string key = DefaultKey)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            string json = PlayerPrefs.GetString(key, "");
            if (string.IsNullOrEmpty(json))
            {
                return false;
            }

            try
            {
                settings.FromJson(json);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>True if settings are stored under <paramref name="key"/>.</summary>
        public static bool Has(string key = DefaultKey) => PlayerPrefs.HasKey(key);

        /// <summary>Removes the stored settings.</summary>
        public static void Delete(string key = DefaultKey) => PlayerPrefs.DeleteKey(key);
    }
}
