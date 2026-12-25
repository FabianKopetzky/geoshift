namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Path constants and editor-time resolution of the tool's root folder, so no code hard-codes
    /// <c>Assets/LowPolyWorldbuilder</c>. The tool works the same as a folder under <c>Assets</c> and as a package.
    /// </summary>
    public static class PackagePaths
    {
        /// <summary>Unity package name (T-45). Projects reference the package by it, so it never changes.</summary>
        public const string PackageName = "com.fabiankopetzky.geoshift";

        /// <summary>Name of the runtime assembly. Used to locate the tool root in the editor.</summary>
        public const string RuntimeAssemblyName = "LowPolyWorldbuilder.Runtime";

        /// <summary><c>Resources.Load</c> path of the <see cref="WorldResources"/> asset.</summary>
        public const string WorldResourcesPath = "LowPolyWorldbuilder/WorldResources";

        /// <summary>Project-relative folder for user world data. Never inside the tool folder.</summary>
        public const string DefaultWorldDataFolder = "Assets/_WorldData";

#if UNITY_EDITOR
        /// <summary>
        /// Project-relative root folder of the tool, for example <c>Assets/LowPolyWorldbuilder</c> or
        /// <c>Packages/com.fabiankopetzky.geoshift</c>. Editor only. Returns null if it cannot be resolved.
        /// </summary>
        public static string ToolRoot
        {
            get
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PackagePaths).Assembly);
                if (package != null)
                {
                    return package.assetPath;
                }

                string asmdef = UnityEditor.Compilation.CompilationPipeline
                    .GetAssemblyDefinitionFilePathFromAssemblyName(RuntimeAssemblyName);
                if (string.IsNullOrEmpty(asmdef))
                {
                    return null;
                }

                // <root>/Runtime/LowPolyWorldbuilder.Runtime.asmdef -> <root>
                string runtimeFolder = System.IO.Path.GetDirectoryName(asmdef);
                string root = System.IO.Path.GetDirectoryName(runtimeFolder);
                return root?.Replace('\\', '/');
            }
        }

        /// <summary>Combines <see cref="ToolRoot"/> with a relative path using forward slashes. Editor only.</summary>
        /// <param name="relativePath">Path below the tool root, for example <c>Shaders/Terrain</c>.</param>
        /// <returns>The project-relative path, or null if the root cannot be resolved.</returns>
        public static string GetToolPath(string relativePath)
        {
            string root = ToolRoot;
            if (root == null)
            {
                return null;
            }

            return string.IsNullOrEmpty(relativePath) ? root : root + "/" + relativePath.TrimStart('/', '\\').Replace('\\', '/');
        }

        /// <summary>Absolute file-system path of <see cref="ToolRoot"/>. Editor only.</summary>
        public static string ToolRootFullPath
        {
            get
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PackagePaths).Assembly);
                if (package != null)
                {
                    return package.resolvedPath.Replace('\\', '/');
                }

                string root = ToolRoot;
                return root == null ? null : System.IO.Path.GetFullPath(root).Replace('\\', '/');
            }
        }

        /// <summary>True if the tool is installed as a package (read-only), false if it is a folder under <c>Assets</c>. Editor only.</summary>
        public static bool IsPackage => UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PackagePaths).Assembly) != null;

        /// <summary>The tool's version from <c>package.json</c>, for example <c>0.1.0</c> (empty if unknown). Editor only.</summary>
        public static string ToolVersion
        {
            get
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PackagePaths).Assembly);
                if (package != null)
                {
                    return package.version;
                }

                string file = ToolRootFullPath + "/package.json";
                return System.IO.File.Exists(file) ? UnityEngine.JsonUtility.FromJson<Manifest>(System.IO.File.ReadAllText(file)).version ?? "" : "";
            }
        }

        /// <summary>
        /// Folder benchmark reports are written to: <c>Docs/Benchmarks</c> of the tool, or <c>Logs/LPW/Benchmarks</c> of the
        /// project when the tool is a (read-only) package. Editor only.
        /// </summary>
        public static string BenchmarkFolder => IsPackage ? "Logs/LPW/Benchmarks" : GetToolPath("Docs/Benchmarks");

        [System.Serializable]
        private struct Manifest
        {
            public string version;
        }
#endif
    }
}
