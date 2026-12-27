using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Dynamics;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Zones;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>X-2: new assets start with one slot, and scripts and assets have the icon of their area.</summary>
    public class NewAssetTests
    {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            _created.ForEach(Object.DestroyImmediate);
            _created.Clear();
        }

        private T Create<T>() where T : ScriptableObject
        {
            var asset = ScriptableObject.CreateInstance<T>();
            _created.Add(asset);
            Unsupported.SmartReset(asset); // what the Create menu and the inspector's Reset do
            return asset;
        }

        [Test]
        public void NewAssetsHaveOneSlot()
        {
            var palette = Create<MaterialPalette>();
            Assert.That(palette.Count, Is.EqualTo(1));
            Assert.That(palette.Validate(), Is.Empty);
            Assert.That(Create<ZoneSchema>().Properties.Count, Is.EqualTo(1));
            var rules = Create<MaterialRuleSet>();
            Assert.That(rules.Rules.Count, Is.EqualTo(1));
            Assert.That(rules.ToData()[0].Material, Is.EqualTo(0), "the material a new palette has");
            Assert.That(Create<WorldAsset>().BaseMaterial, Is.EqualTo(0), "the material a new palette has");
        }

        [Test]
        public void MissingToolMaterialsShowTheFirstEntry()
        {
            var palette = Create<MaterialPalette>();
            palette[0].Side.Tint = Color.red;
            palette.MarkChanged();
            using (var binder = new PaletteBinder(palette))
            {
                for (int i = 0; i < 8; i++)
                {
                    Assert.That(binder.GetParam(i, 0), Is.EqualTo(binder.GetParam(0, 0)), "material " + i);
                }

                Assert.That(binder.GetParam(0, 0).g, Is.EqualTo(0f));
            }
        }

        [Test]
        public void EveryScriptHasAGeoshiftIcon()
        {
            string icons = PackagePaths.GetToolPath("Editor/Icons") + "/";
            var missing = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:MonoScript", new[] { PackagePaths.ToolRoot }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (AssetImporter.GetAtPath(path) is MonoImporter importer && !AssetDatabase.GetAssetPath(importer.GetIcon()).StartsWith(icons, StringComparison.Ordinal))
                {
                    missing.Add(path);
                }
            }

            Assert.That(missing, Is.Empty, "select the scripts and set an icon from Editor/Icons in the inspector");
        }

        [TestCase(typeof(WorldAsset), "World")]
        [TestCase(typeof(MaterialPalette), "Materials")]
        [TestCase(typeof(MaterialRule), "Materials")]
        [TestCase(typeof(MaterialRuleSet), "Materials")]
        [TestCase(typeof(ZoneSchema), "Zone")]
        [TestCase(typeof(FoliageType), "Foliage")]
        [TestCase(typeof(FoliageSet), "Foliage")]
        [TestCase(typeof(ObjectSet), "Prefabs")]
        [TestCase(typeof(MapAsset), "Map")]
        [TestCase(typeof(MapMarkerType), "MapMarker")]
        [TestCase(typeof(BrushDefinition), "Brush")]
        [TestCase(typeof(WorldSettings), "Settings")]
        [TestCase(typeof(QualityPreset), "Settings")]
        [TestCase(typeof(DynamicProfile), "Settings")]
        public void AssetsShowTheIconOfTheirArea(Type type, string icon)
        {
            ScriptableObject asset = ScriptableObject.CreateInstance(type);
            _created.Add(asset);
            MonoScript script = MonoScript.FromScriptableObject(asset);
            Assert.That(script, Is.Not.Null, "the class needs its own file, or its assets cannot be loaded");
            var importer = (MonoImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(script));
            Assert.That(importer.GetIcon().name, Is.EqualTo(icon));
        }

        [Test]
        public void SceneViewDoesNotDrawTheIcon()
        {
            SceneIconDefaults.Apply();
            Assert.That(GizmoUtility.TryGetGizmoInfo(typeof(WorldAuthoring), out GizmoInfo known) && known.hasIcon, "Unity knows the icon");
            foreach (Type type in SceneIconDefaults.Components())
            {
                if (GizmoUtility.TryGetGizmoInfo(type, out GizmoInfo info) && info.hasIcon)
                {
                    Assert.That(info.iconEnabled, Is.False, type.FullName);
                }
            }
        }
    }
}
