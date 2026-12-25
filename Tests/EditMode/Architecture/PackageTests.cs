using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Baking;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-45: package manifest, the list of public and serialized names the release script compares, build settings.</summary>
    public class PackageTests
    {
        /// <summary>Environment variable with the file <see cref="WritesTheApiSurface"/> writes to.</summary>
        public const string SurfaceVariable = "LPW_API_SURFACE";

        [Test]
        public void ManifestMatchesTheCode()
        {
            string manifest = File.ReadAllText(PackagePaths.ToolRootFullPath + "/package.json");
            StringAssert.Contains("\"name\": \"" + PackagePaths.PackageName + "\"", manifest);
            StringAssert.IsMatch(@"^\d+\.\d+\.\d+$", PackagePaths.ToolVersion);
            StringAssert.Contains("\"version\": \"" + PackagePaths.ToolVersion + "\"", manifest);
        }

        [Test]
        public void WritesTheApiSurface()
        {
            List<string> lines = ApiSurface.Read(typeof(WorldManager).Assembly.Location, typeof(WorldBuildProcessor).Assembly.Location);
            foreach (string expected in new[]
                     {
                         "LowPolyWorldbuilder.Runtime|T|LowPolyWorldbuilder.WorldManager",
                         "LowPolyWorldbuilder.Runtime|S|LowPolyWorldbuilder.WorldBootstrap._world : LowPolyWorldbuilder.WorldAsset",
                         "LowPolyWorldbuilder.Runtime|E|LowPolyWorldbuilder.Streaming.WorldContainerMode.AdditiveScene=0",
                     })
            {
                Assert.That(lines.Contains(expected), "the list contains " + expected);
            }

            Assert.That(lines.Any(l => l.Contains("|I|") && l.Contains("IWorldBakeProcessor.OnChunkBaked")), "interface members are marked");

            string path = Environment.GetEnvironmentVariable(SurfaceVariable);
            if (string.IsNullOrEmpty(path))
            {
                path = "Logs/LPW/api-surface.txt";
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
            File.WriteAllText(path, string.Join("\n", lines) + "\n");
        }

        [Test]
        public void BuildsKeepTheInstancingVariants()
        {
            // Without this project setting foliage and instanced objects are invisible in builds.
            var settings = new SerializedObject(GraphicsSettings.GetGraphicsSettings());
            SerializedProperty stripping = settings.FindProperty("m_BrgStripping");
            Assert.That(stripping, Is.Not.Null, "Unity renamed the setting; update BuildRequirements");
            int before = stripping.intValue;
            try
            {
                stripping.intValue = 0;
                settings.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(BuildRequirements.KeepInstancingVariants(), Is.True, "changed");
                settings.Update();
                Assert.That(stripping.intValue, Is.EqualTo(2), "Keep All");
                Assert.That(BuildRequirements.KeepInstancingVariants(), Is.False, "already set");
            }
            finally
            {
                settings.Update();
                stripping.intValue = before;
                settings.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssetIfDirty(settings.targetObject);
            }
        }
    }
}
