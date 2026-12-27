// Copied into the check project by release.ps1 together with the development files; never part of a release.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LowPolyWorldbuilder.Editor.Benchmarks;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using static PackageCheck;

/// <summary>Builds a player with the installed package.</summary>
public static class PlayerCheck
{
    private const string Variants = "Logs/foliage-variants.txt";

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
