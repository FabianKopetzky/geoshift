using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Brushes
{
    /// <summary>
    /// The default brush library (BR-04) and brush discovery. The defaults are assets in
    /// <c>Editor/Brushes/Library/</c>, generated from <see cref="ConfigureDefault"/> so they are reviewable as code.
    /// Every <see cref="BrushDefinition"/> asset in the project is offered to the tools, so users share brushes as assets.
    /// </summary>
    public static class BrushLibrary
    {
        /// <summary>Names of the default brushes, in display order.</summary>
        public static readonly string[] DefaultNames =
        {
            "Soft Round", "Hard Round", "Rocky", "Ridge", "Crater", "Plateau", "Cliff Chisel", "Smooth Blob",
        };

        /// <summary>Tool-relative folder of the default brush assets.</summary>
        public const string LibraryFolder = "Editor/Brushes/Library";

        /// <summary>Applies the settings of a default brush to a definition.</summary>
        /// <returns>False if <paramref name="name"/> is not a default brush.</returns>
        public static bool ConfigureDefault(BrushDefinition brush, string name)
        {
            brush.Proportions = Vector3.one;
            brush.Spacing = 0.25f;
            brush.Rotation = 0f;
            brush.Alignment = BrushAlignment.SurfaceNormal;
            brush.SizeJitter = 0f;
            brush.RotationJitter = 0f;
            brush.StrengthJitter = 0f;
            brush.NoiseAmount = 0f;
            brush.NoiseScale = 0.5f;
            brush.Image = null;
            switch (name)
            {
                case "Soft Round":
                    brush.Shape = BrushShapeKind.Sphere;
                    brush.Falloff = Curve((0f, 1f), (1f, 0f));
                    return true;
                case "Hard Round":
                    brush.Shape = BrushShapeKind.Sphere;
                    brush.Falloff = Curve((0f, 1f), (0.8f, 1f), (1f, 0f));
                    return true;
                case "Rocky":
                    brush.Shape = BrushShapeKind.Sphere;
                    brush.Falloff = Curve((0f, 1f), (0.6f, 0.8f), (1f, 0f));
                    brush.NoiseAmount = 0.7f;
                    brush.NoiseScale = 0.35f;
                    brush.RotationJitter = 180f;
                    brush.SizeJitter = 0.2f;
                    return true;
                case "Ridge":
                    brush.Shape = BrushShapeKind.Sphere;
                    brush.Proportions = new Vector3(0.3f, 1f, 1f);
                    brush.Falloff = Linear();
                    brush.Spacing = 0.15f;
                    return true;
                case "Crater":
                    brush.Shape = BrushShapeKind.Sphere;
                    brush.Falloff = Curve((0f, -0.8f), (0.55f, -0.2f), (0.75f, 0.6f), (1f, 0f));
                    return true;
                case "Plateau":
                    brush.Shape = BrushShapeKind.Cylinder;
                    brush.Alignment = BrushAlignment.WorldUp;
                    brush.Falloff = Curve((0f, 1f), (0.6f, 1f), (1f, 0f));
                    return true;
                case "Cliff Chisel":
                    brush.Shape = BrushShapeKind.Box;
                    brush.Alignment = BrushAlignment.ViewDirection;
                    brush.Proportions = new Vector3(1f, 0.35f, 1f);
                    brush.Falloff = Curve((0f, 1f), (0.9f, 1f), (1f, 0f));
                    brush.Spacing = 0.2f;
                    return true;
                case "Smooth Blob":
                    brush.Shape = BrushShapeKind.Sphere;
                    brush.Falloff = Curve((0f, 1f), (0.35f, 0.75f), (1f, 0f));
                    brush.Spacing = 0.15f;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Creates or updates the default brush assets. Menu entry and batch-mode entry point.</summary>
#if !GEOSHIFT_PACKAGE
        [MenuItem("Window/Geoshift/Development/Rebuild Default Brushes")]
#endif
        public static void CreateDefaultAssets()
        {
            string folder = PackagePaths.GetToolPath(LibraryFolder);
            Directory.CreateDirectory(folder);
            foreach (string name in DefaultNames)
            {
                string path = folder + "/" + name + ".asset";
                var brush = AssetDatabase.LoadAssetAtPath<BrushDefinition>(path);
                bool created = brush == null;
                if (created)
                {
                    brush = ScriptableObject.CreateInstance<BrushDefinition>();
                }

                ConfigureDefault(brush, name);
                if (created)
                {
                    AssetDatabase.CreateAsset(brush, path);
                }
                else
                {
                    EditorUtility.SetDirty(brush);
                }
            }

            AssetDatabase.SaveAssets();
        }

        /// <summary>Every brush asset in the project: the defaults first (in <see cref="DefaultNames"/> order), then the rest by name.</summary>
        public static List<BrushDefinition> FindAll()
        {
            var defaults = new BrushDefinition[DefaultNames.Length];
            var others = new List<BrushDefinition>();
            string libraryPath = PackagePaths.GetToolPath(LibraryFolder) + "/";
            foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(BrushDefinition)))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var brush = AssetDatabase.LoadAssetAtPath<BrushDefinition>(path);
                if (brush == null)
                {
                    continue;
                }

                int index = path.StartsWith(libraryPath) ? System.Array.IndexOf(DefaultNames, brush.name) : -1;
                if (index >= 0)
                {
                    defaults[index] = brush;
                }
                else
                {
                    others.Add(brush);
                }
            }

            others.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            var all = new List<BrushDefinition>();
            foreach (BrushDefinition d in defaults)
            {
                if (d != null)
                {
                    all.Add(d);
                }
            }

            all.AddRange(others);
            return all;
        }

        /// <summary>The default Soft Round brush, or null if the library is missing.</summary>
        public static BrushDefinition LoadDefault()
        {
            return AssetDatabase.LoadAssetAtPath<BrushDefinition>(PackagePaths.GetToolPath(LibraryFolder) + "/" + DefaultNames[0] + ".asset");
        }

        private static AnimationCurve Linear() => Curve((0f, 1f), (1f, 0f));

        private static AnimationCurve Curve(params (float t, float v)[] keys)
        {
            var curve = new AnimationCurve();
            foreach ((float t, float v) in keys)
            {
                curve.AddKey(new Keyframe(t, v));
            }

            for (int i = 0; i < curve.length; i++)
            {
                AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.Auto);
                AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.Auto);
            }

            return curve;
        }
    }
}
