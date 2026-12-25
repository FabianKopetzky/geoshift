// Copied into the check project by release.ps1; never part of the package. It must compile against the previous release
// and the new one, so it uses only long-lived API.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using LowPolyWorldbuilder;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Benchmarks;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.PackageManager.UI;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>Steps of the package check, each an -executeMethod entry point.</summary>
public static class PackageCheck
{
    private const string WizardWorld = "Assets/_WorldData/UpgradeFlat";
    private const string HillyWorld = "Assets/_WorldData/UpgradeHills";
    private const string Record = "Logs/upgrade-record.txt";
    private const string Variants = "Logs/foliage-variants.txt";

    /// <summary>URP and Linear colour space as in Unity's URP templates, and Unity's default stripping.</summary>
    public static void Prepare() => Step(() =>
    {
        if (GraphicsSettings.defaultRenderPipeline == null)
        {
            Directory.CreateDirectory("Assets/Settings");
            AssetDatabase.Refresh();
            var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
            AssetDatabase.CreateAsset(renderer, "Assets/Settings/Renderer.asset");
            UniversalRenderPipelineAsset pipeline = UniversalRenderPipelineAsset.Create(renderer);
            AssetDatabase.CreateAsset(pipeline, "Assets/Settings/Pipeline.asset");
            GraphicsSettings.defaultRenderPipeline = pipeline;
        }

        PlayerSettings.colorSpace = ColorSpace.Linear;
        var graphics = new SerializedObject(GraphicsSettings.GetGraphicsSettings());
        graphics.FindProperty("m_BrgStripping").intValue = 0;
        graphics.ApplyModifiedPropertiesWithoutUndo();
        AssetDatabase.SaveAssets();
    });

    /// <summary>Imports every sample of the installed version.</summary>
    public static void ImportSamples() => Step(() =>
    {
        var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(WorldManager).Assembly);
        List<Sample> samples = Sample.FindByPackage(package.name, package.version).ToList();
        Require(samples.Count > 0, "the package lists samples");
        foreach (Sample sample in samples)
        {
            Require(sample.Import(Sample.ImportOptions.OverridePreviousImports), "sample imports: " + sample.displayName);
        }
    });

    /// <summary>Creates worlds with the installed version, bakes them and records their content.</summary>
    public static void CreateWorlds() => Step(() =>
    {
        WorldCreator.Create(new WorldCreationSettings { Name = Path.GetFileName(WizardWorld), Folder = "Assets/_WorldData", TileCount = new int2(2, 2) });
        PlayerStreamingCheck.CreateHillyWorld("Assets/_WorldData", Path.GetFileName(HillyWorld), new int2(2, 2), 20f, 45u, lodLevels: 2);
        Bake("the new worlds bake");
        File.WriteAllLines(Record, Describe());
    });

    /// <summary>Opens the recorded worlds with the installed version: same content, no file changed, no missing script, bakes.</summary>
    public static void VerifyWorlds() => Step(() =>
    {
        string[] before = File.ReadAllLines(Record);
        string[] after = Describe().ToArray();
        Require(before.SequenceEqual(after), "existing worlds are unchanged. Differences:\n" + string.Join("\n", before.Except(after).Concat(after.Except(before))));

        EditorSceneManager.OpenScene(WizardWorld + ".unity");
        foreach (GameObject go in UnityEngine.Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include))
        {
            Require(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go) == 0, "no missing script on " + go.name);
        }

        WorldAuthoring world = UnityEngine.Object.FindAnyObjectByType<WorldAuthoring>();
        Require(world != null && world.Asset != null, "the World Scene still references its world");
        Bake("existing worlds bake");
        Require(before.SequenceEqual(Describe()), "opening and baking changes no world data");
    });

    /// <summary>Builds and runs a player (GEOSHIFT_CHECK_BACKEND = Mono2x or IL2CPP) and checks the foliage shader variants in it.</summary>
    public static void BuildPlayer() => Step(() =>
    {
        string backend = Environment.GetEnvironmentVariable("GEOSHIFT_CHECK_BACKEND") ?? "Mono2x";
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, (ScriptingImplementation)Enum.Parse(typeof(ScriptingImplementation), backend));
        File.Delete(Variants);
        string player = Path.Combine(PlayerStreamingCheck.OutputFolder, "Player");
        if (Directory.Exists(player))
        {
            Directory.Delete(player, true); // Unity refuses to build over a player of the other backend
        }

        Require(PlayerStreamingCheck.Run(), backend + " player builds, runs and streams the world");
        Require(File.Exists(Variants), "the foliage shader is in the build");
        string[] kept = File.ReadAllLines(Variants);
        foreach (string pass in new[] { "ForwardLit", "ShadowCaster", "DepthOnly", "DepthNormals" })
        {
            Require(kept.Contains(pass), "instanced alpha clip variants in the build: " + pass);
        }
    });

    private static void Bake(string what) =>
        Require(BakeCommand.RunWithArgs(new[] { "-lpwWorld", WizardWorld + ".asset", "-lpwWorld", HillyWorld + ".asset" }) == 0, what);

    /// <summary>One line per terrain and per file of the check worlds.</summary>
    private static List<string> Describe()
    {
        var lines = new List<string>();
        foreach (string world in new[] { WizardWorld, HillyWorld })
        {
            var asset = AssetDatabase.LoadAssetAtPath<WorldAsset>(world + ".asset");
            Require(asset != null, "world asset loads: " + world);
            using (var scope = new NativeScope("PackageCheck"))
            using (var storage = new WorldStorage(asset, new WorldDataStore(asset.GetDataFolderPath())))
            {
                TerrainField field = storage.CreateField(scope);
                int tiles = storage.LoadAll(field);
                lines.Add(world + " tiles " + tiles + " terrain " + field.ComputeContentHash() + " voxel " + asset.VoxelSize + " chunk " + asset.ChunkSize);
                field.Dispose();
            }
        }

        using (var sha = SHA256.Create())
        {
            IEnumerable<string> files = Directory.GetFiles("Assets/_WorldData", "*", SearchOption.AllDirectories)
                .Select(f => f.Replace('\\', '/')).Where(f => f.StartsWith("Assets/_WorldData/Upgrade")).OrderBy(f => f, StringComparer.Ordinal);
            foreach (string file in files)
            {
                lines.Add(file + " " + BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))));
            }
        }

        return lines;
    }

    private static void Require(bool condition, string what)
    {
        if (!condition)
        {
            throw new Exception("FAILED: " + what);
        }

        Debug.Log("PACKAGECHECK ok: " + what.Split('\n')[0]);
    }

    private static void Step(Action action)
    {
        int code = 0;
        try
        {
            Directory.CreateDirectory("Logs");
            action();
        }
        catch (Exception e)
        {
            Debug.Log("PACKAGECHECK " + e.Message);
            Debug.LogException(e);
            code = 1;
        }

        EditorApplication.Exit(code);
    }

    /// <summary>Records the passes whose cutout + instancing variants survive all strippers.</summary>
    private sealed class VariantProbe : IPreprocessShaders
    {
        public int callbackOrder => int.MaxValue;

        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
        {
            if (shader.name != "Geoshift/FoliageLit" || snippet.shaderType != ShaderType.Fragment)
            {
                return;
            }

            foreach (ShaderCompilerData variant in data)
            {
                string[] names = variant.shaderKeywordSet.GetShaderKeywords().Select(k => k.name).ToArray();
                if (names.Contains("_ALPHATEST_ON") && names.Contains("DOTS_INSTANCING_ON"))
                {
                    File.AppendAllText(Variants, snippet.passName + "\n");
                    return;
                }
            }
        }
    }
}
