using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Windows;
using LowPolyWorldbuilder.Settings;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-21: settings table, presets, JSON, PlayerPrefs, settings assets and tool presets.</summary>
    public class SettingsTests
    {
        private readonly List<Object> _destroy = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (Object o in _destroy)
            {
                if (o is WorldSettings s)
                {
                    WorldSettings.DestroyWithPresets(s);
                }
                else if (o != null)
                {
                    Object.DestroyImmediate(o);
                }
            }

            _destroy.Clear();
        }

        private WorldRuntimeSettings CreateRuntime()
        {
            WorldSettings defaults = WorldSettings.CreateDefault();
            _destroy.Add(defaults);
            return new WorldRuntimeSettings(defaults);
        }

        [Test]
        public void TableListsEveryAdjustableFieldOnceAndMatchesSerializedPaths()
        {
            SettingsTable table = SettingsTable.Default;
            Assert.That(table.Count, Is.EqualTo(36), "view scale, far distance, 3 radii, 4 streaming, 8 LOD, 7 foliage, 10 wind, 2 light budget");
            Assert.That(table.Find("Foliage.Density").Group, Is.EqualTo("Foliage"));
            var paths = new HashSet<string>();
            WorldSettings asset = WorldSettings.CreateDefault();
            _destroy.Add(asset);
            var so = new SerializedObject(asset);
            for (int i = 0; i < table.Count; i++)
            {
                SettingField f = table[i];
                Assert.That(paths.Add(f.Path), Is.True, "unique " + f.Path);
                Assert.That(so.FindProperty("Values." + f.Path), Is.Not.Null, "inspector path " + f.Path);
                Assert.That(f.Label, Is.Not.Empty);
                Assert.That(f.Tooltip, Is.Not.Empty, "tooltip on " + f.Path);
            }

            Assert.That(table.Find("Radii.TerrainVisual").Group, Is.EqualTo("Radii"));
            Assert.That(table.Find("Streaming.MaxConcurrentLoads").ValueType, Is.EqualTo(typeof(int)));
            Assert.That(table.Find("ViewDistanceScale").Max, Is.EqualTo(2f));
            Assert.That(table.Find("Nope"), Is.Null);
        }

        [Test]
        public void JsonRoundTripPreservesAllValues()
        {
            WorldRuntimeSettings source = CreateRuntime();
            SettingsTable table = SettingsTable.Default;

            // A distinct, valid, non-default value in every setting.
            for (int i = 0; i < table.Count; i++)
            {
                SettingField f = table[i];
                if (f.ValueType == typeof(int))
                {
                    f.SetValue(source.Values, 3 + i);
                }
                else if (f.ValueType.IsEnum)
                {
                    f.SetValue(source.Values, System.Enum.GetValues(f.ValueType).GetValue(1));
                }
                else
                {
                    float v = 0.5f + i * 0.0137f;
                    f.SetValue(source.Values, f.Max < 10f ? Mathf.Clamp(v, f.Min, f.Max) : 100f + i * 37.25f);
                }
            }

            source.NotifyChanged();
            string json = source.ToJson(true);
            WorldRuntimeSettings target = CreateRuntime();
            target.FromJson(json);
            for (int i = 0; i < table.Count; i++)
            {
                SettingField f = table[i];
                Assert.That(f.GetValue(target.Values), Is.EqualTo(f.GetValue(source.Values)), f.Path);
                Assert.That(f.AreEqual(source.Values, target.Values), Is.True);
            }

            Assert.That(target.ToJson(true), Is.EqualTo(json), "second round trip is identical");

            // Settings missing from the JSON keep their value (older files).
            target.FarDistance = 777f;
            target.FromJson("{\"Values\":{\"ViewDistanceScale\":1.5}}");
            Assert.That(target.ViewDistanceScale, Is.EqualTo(1.5f));
            Assert.That(target.FarDistance, Is.EqualTo(777f), "missing keys keep the current value");
            Assert.Throws<System.ArgumentException>(() => target.FromJson(""));
        }

        [Test]
        public void BuiltInPresetsSetViewSettingsOnly()
        {
            WorldRuntimeSettings s = CreateRuntime();
            Assert.That(s.Presets.Count, Is.EqualTo(4));
            float collision = s.Radii.TerrainCollision;
            var expected = new Dictionary<string, (float visual, float far, float bias, float hyst, float budget, int loads)>
            {
                ["Low"] = (750f, 1500f, 0.6f, 24f, 1.5f, 4),
                ["Medium"] = (1000f, 2000f, 0.8f, 16f, 2f, 6),
                ["High"] = (1500f, 3000f, 1f, 16f, 2f, 8),
                ["Ultra"] = (2000f, 4500f, 1.4f, 16f, 3f, 12),
            };
            int events = 0;
            s.OnSettingsChanged += _ => events++;
            foreach (KeyValuePair<string, (float visual, float far, float bias, float hyst, float budget, int loads)> e in expected)
            {
                Assert.That(s.ApplyPreset(e.Key.ToLowerInvariant()), Is.True, "case-insensitive name");
                Assert.That(s.ActivePreset, Is.EqualTo(e.Key));
                Assert.That(s.Radii.TerrainVisual, Is.EqualTo(e.Value.visual));
                Assert.That(s.FarDistance, Is.EqualTo(e.Value.far));
                Assert.That(s.Lod.Bias, Is.EqualTo(e.Value.bias));
                Assert.That(s.Lod.Hysteresis, Is.EqualTo(e.Value.hyst));
                Assert.That(s.Streaming.FrameBudgetMilliseconds, Is.EqualTo(e.Value.budget));
                Assert.That(s.Streaming.MaxConcurrentLoads, Is.EqualTo(e.Value.loads));
                Assert.That(s.Radii.TerrainCollision, Is.EqualTo(collision), "collision is a gameplay setting");
            }

            Assert.That(events, Is.EqualTo(4));
            Assert.That(s.ApplyPreset("Nope"), Is.False);

            // High equals the defaults.
            var defaults = new WorldSettingsValues();
            s.ApplyPreset("High");
            SettingsTable table = SettingsTable.Default;
            for (int i = 0; i < table.Count; i++)
            {
                Assert.That(table[i].AreEqual(defaults, s.Values), Is.True, table[i].Path);
            }

            // The view distance scale multiplies radius, far distance and LOD bias, not collision.
            s.ViewDistanceScale = 0.5f;
            Assert.That(s.EffectiveRadii.TerrainVisual, Is.EqualTo(750f));
            Assert.That(s.EffectiveRadii.TerrainCollision, Is.EqualTo(collision));
            Assert.That(s.EffectiveFarDistance, Is.EqualTo(1500f));
            Assert.That(s.EffectiveLod.Bias, Is.EqualTo(0.5f));
            Assert.That(s.EffectiveLod.StartDistance(1), Is.EqualTo(75f));
            s.ViewDistanceScale = 10f;
            Assert.That(s.ViewDistanceScale, Is.EqualTo(2f), "clamped");
            s.Lod = new LodPolicy { Bias = 1f, Lod1Distance = 10f };
            Assert.That(s.ActivePreset, Is.EqualTo(WorldRuntimeSettings.CustomPresetName));
        }

        [Test]
        public void PlayerPrefsHelperSavesAndRestores()
        {
            const string key = "LowPolyWorldbuilder.Tests.Settings";
            WorldSettingsPrefs.Delete(key);
            try
            {
                WorldRuntimeSettings a = CreateRuntime();
                Assert.That(WorldSettingsPrefs.Load(a, key), Is.False, "nothing saved yet");
                a.ApplyPreset("Ultra");
                a.ViewDistanceScale = 0.75f;
                WorldSettingsPrefs.Save(a, key);
                Assert.That(WorldSettingsPrefs.Has(key), Is.True);

                WorldRuntimeSettings b = CreateRuntime();
                Assert.That(WorldSettingsPrefs.Load(b, key), Is.True);
                Assert.That(b.ActivePreset, Is.EqualTo("Ultra"));
                Assert.That(b.ViewDistanceScale, Is.EqualTo(0.75f));
                Assert.That(b.Radii.TerrainVisual, Is.EqualTo(2000f));
            }
            finally
            {
                WorldSettingsPrefs.Delete(key);
            }
        }

        [Test]
        public void SettingsAssetsAreCreatedWithPresetsAndResolvedInOrder()
        {
            const string folder = "Assets/LPW_T21_Temp";
            try
            {
                WorldSettings created = WorldSettingsAssets.CreateSettingsAsset(folder + "/Resources/Test.asset", folder + "/Presets");
                Assert.That(AssetDatabase.Contains(created), Is.True);
                Assert.That(created.Presets.Count, Is.EqualTo(4));
                Assert.That(created.StartPreset, Is.EqualTo("High"));
                var low = AssetDatabase.LoadAssetAtPath<QualityPreset>(folder + "/Presets/Low.asset");
                Assert.That(low, Is.Not.Null);
                Assert.That(created.FindPreset("low"), Is.EqualTo(low));
                Assert.That(low.Overrides, Is.EquivalentTo(QualityPreset.BuiltInOverrides()));

                // A start preset applies when a world's settings are created.
                created.StartPreset = "Medium";
                var runtime = new WorldRuntimeSettings(created);
                Assert.That(runtime.ActivePreset, Is.EqualTo("Medium"));
                Assert.That(runtime.Radii.TerrainVisual, Is.EqualTo(1000f));
                runtime.ViewDistanceScale = 0.5f;
                runtime.ResetToDefaults();
                Assert.That(runtime.Radii.TerrainVisual, Is.EqualTo(1000f), "reset returns to the start preset");
                Assert.That(runtime.ViewDistanceScale, Is.EqualTo(1f));
                Assert.That(created.Values.Radii.TerrainVisual, Is.EqualTo(1500f), "runtime changes never touch the asset");

                // Resolve: explicit asset first.
                Assert.That(WorldSettings.Resolve(created), Is.EqualTo(created));
                WorldSettings fallback = WorldSettings.Resolve(null);
                Assert.That(fallback, Is.Not.Null);
                if ((fallback.hideFlags & HideFlags.DontSave) != 0)
                {
                    _destroy.Add(fallback);
                }
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void InspectorsBuildOneFieldPerSetting()
        {
            WorldSettings asset = WorldSettings.CreateDefault();
            _destroy.Add(asset);
            var editor = (Editor.Inspectors.WorldSettingsEditor)UnityEditor.Editor.CreateEditor(asset);
            var presetEditor = (Editor.Inspectors.QualityPresetEditor)UnityEditor.Editor.CreateEditor(asset.Presets[0]);
            try
            {
                UnityEngine.UIElements.VisualElement root = editor.CreateInspectorGUI();
                Assert.That(root.Query<UnityEditor.UIElements.PropertyField>().ToList().Count, Is.EqualTo(SettingsTable.Default.Count + 2), "settings, presets, start preset");
                UnityEngine.UIElements.VisualElement presetRoot = presetEditor.CreateInspectorGUI();
                var toggles = presetRoot.Query<UnityEngine.UIElements.Toggle>().ToList();
                Assert.That(toggles.Count, Is.GreaterThanOrEqualTo(SettingsTable.Default.Count));
                int ticked = 0;
                foreach (var t in toggles)
                {
                    ticked += t.value ? 1 : 0;
                }

                Assert.That(ticked, Is.EqualTo(QualityPreset.BuiltInOverrides().Length));
            }
            finally
            {
                Object.DestroyImmediate(editor);
                Object.DestroyImmediate(presetEditor);
            }
        }

        [Test]
        public void ToolPresetsSaveApplyAndDelete()
        {
            BrushSession session = BrushSession.instance;
            string before = EditorJsonUtility.ToJson(session);
            const string name = "LPW Test Preset";
            try
            {
                session.State.Size = 12f;
                session.State.Strength = 0.25f;
                session.Paint.ActiveMaterial = 3;
                session.SavePreset(name);
                session.State.Size = 2f;
                session.State.Strength = 0.9f;
                session.Paint.ActiveMaterial = 1;
                Assert.That(session.ApplyPreset(name.ToUpperInvariant()), Is.True);
                Assert.That(session.State.Size, Is.EqualTo(12f));
                Assert.That(session.State.Strength, Is.EqualTo(0.25f));
                Assert.That(session.Paint.ActiveMaterial, Is.EqualTo(3));
                session.SavePreset(name);
                Assert.That(CountPresets(session, name), Is.EqualTo(1), "saving again replaces");
                Assert.That(session.DeletePreset(name), Is.True);
                Assert.That(session.ApplyPreset(name), Is.False);
            }
            finally
            {
                session.DeletePreset(name);
                EditorJsonUtility.FromJsonOverwrite(before, session);
                session.NotifyChanged();
            }
        }

        private static int CountPresets(BrushSession session, string name)
        {
            int n = 0;
            foreach (ToolPreset p in session.Presets)
            {
                n += p.Name == name ? 1 : 0;
            }

            return n;
        }
    }
}
