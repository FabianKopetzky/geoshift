using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using UnityEditor;

namespace LowPolyWorldbuilder.Editor.Benchmarks
{
    /// <summary>Report folder and other development commands. Nothing in this folder is part of a release (T45-9).</summary>
    internal static class BenchmarkReports
    {
        /// <summary><c>Docs/Benchmarks</c> of the tool, or <c>Logs/LPW/Benchmarks</c> of the release check project.</summary>
        public static string Folder => PackagePaths.IsPackage ? "Logs/LPW/Benchmarks" : PackagePaths.GetToolPath("Docs/Benchmarks");

        [MenuItem("Window/Geoshift/Development/Rebuild Default Brushes")]
        private static void RebuildDefaultBrushes() => BrushLibrary.CreateDefaultAssets();
    }
}
