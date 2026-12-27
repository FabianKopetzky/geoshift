using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Zones;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>X-2: new assets start with one slot, and every script has the Geoshift icon.</summary>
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
        public void EveryScriptHasTheIcon()
        {
            var icon = AssetDatabase.LoadAssetAtPath<Texture2D>(PackagePaths.GetToolPath("Editor/Icons/Geoshift.png"));
            Assert.That(icon, Is.Not.Null);
            var missing = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:MonoScript", new[] { PackagePaths.ToolRoot }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (AssetImporter.GetAtPath(path) is MonoImporter importer && importer.GetIcon() != icon)
                {
                    missing.Add(path);
                }
            }

            Assert.That(missing, Is.Empty, "select the scripts and set Editor/Icons/Geoshift.png as icon in the inspector");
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
