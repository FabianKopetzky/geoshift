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
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.PackageManager.UI;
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
        CreateHillyWorld();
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

    /// <summary>
    /// The installed release has no development files (benchmarks, recorders, tests, their menus), and is the form it should
    /// be: GEOSHIFT_CHECK_FORM = package or asset (a folder under Assets).
    /// </summary>
    public static void VerifyRelease() => Step(() =>
    {
        bool asset = Environment.GetEnvironmentVariable("GEOSHIFT_CHECK_FORM") == "asset";
        Require(PackagePaths.ToolRoot == (asset ? "Assets/Geoshift" : "Packages/" + PackagePaths.PackageName), "installed at " + PackagePaths.ToolRoot);
        List<System.Reflection.Assembly> tool = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.StartsWith("LowPolyWorldbuilder")).ToList();
        Require(tool.Count == 2, "only the runtime and editor assemblies: " + string.Join(", ", tool.Select(a => a.GetName().Name)));
        string[] types = tool.SelectMany(a => a.GetTypes()).Select(t => t.FullName)
            .Where(n => n.Contains(".Benchmarks.") || n.Contains("Recorder") && n.Contains(".Debugging.")).ToArray();
        Require(types.Length == 0, "no development types " + string.Join(", ", types));
        string[] menus = TypeCache.GetMethodsWithAttribute<MenuItem>().Where(m => tool.Contains(m.DeclaringType.Assembly))
            .SelectMany(m => m.GetCustomAttributes(typeof(MenuItem), false)).Select(m => ((MenuItem)m).menuItem).ToArray();
        Require(menus.Length > 0 && !menus.Any(m => m.Contains("Development")), "no development menus");
        Require(menus.Any(m => m.EndsWith("Update Package")) != asset, "Update Package exists only in the package");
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

    internal static void Require(bool condition, string what)
    {
        if (!condition)
        {
            throw new Exception("FAILED: " + what);
        }

        Debug.Log("PACKAGECHECK ok: " + what.Split('\n')[0]);
    }

    internal static void Step(Action action)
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

    /// <summary>A world with hills and caves, built only with long-lived API.</summary>
    private static void CreateHillyWorld()
    {
        var tiles = new int2(2, 2);
        WorldAsset asset = WorldCreator.Create(new WorldCreationSettings
        {
            Name = Path.GetFileName(HillyWorld), Folder = "Assets/_WorldData", TileCount = tiles, TileSize = 128,
            StartState = WorldStartState.Empty, CreateScene = false,
        });
        SyntheticTerrainSource source = SyntheticTerrainSource.Create(45u, 128f, 0, Allocator.Persistent);
        try
        {
            source.SolidGround = true;
            source.GroundY = -8f;
            source.HillAmplitude = 20f;
            asset.GroundBrickY = source.GroundBrickY(asset.VoxelSize, FieldConstants.BrickSize);
            asset.LodLevels = 2;
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            using (var scope = new NativeScope("PackageCheck"))
            using (var storage = new WorldStorage(asset, new WorldDataStore(asset.GetDataFolderPath())))
            {
                TerrainField field = storage.CreateField(scope, 1 << 16);
                IntAabb all = source.BrickBounds(asset.VoxelSize, field.BrickSize);
                int2 half = tiles / 2 * asset.TileSizeBricks;
                FieldGenerator.Generate(field, source, new IntAabb(new int3(-half.x, all.Min.y, -half.y), new int3(half.x - 1, all.Max.y, half.y - 1)));
                storage.SaveAll(field);
                field.Dispose();
            }
        }
        finally
        {
            source.Dispose();
        }

        AssetDatabase.Refresh();
    }
}
