namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Path constants and editor-time resolution of the tool's root folder, so no code hard-codes
    /// <c>Assets/LowPolyWorldbuilder</c>. The tool works the same as a folder under <c>Assets</c> and as a package.
    /// </summary>
    public static class PackagePaths
    {
        /// <summary>Planned Unity package name, used once the tool is converted to a package (T-45).</summary>
        public const string PackageName = "com.yourcompany.lowpolyworldbuilder";

        /// <summary>Name of the runtime assembly. Used to locate the tool root in the editor.</summary>
        public const string RuntimeAssemblyName = "LowPolyWorldbuilder.Runtime";

        /// <summary><c>Resources.Load</c> path of the <see cref="WorldResources"/> asset.</summary>
        public const string WorldResourcesPath = "LowPolyWorldbuilder/WorldResources";

        /// <summary>Project-relative folder for user world data. Never inside the tool folder.</summary>
        public const string DefaultWorldDataFolder = "Assets/_WorldData";

#if UNITY_EDITOR
        /// <summary>
        /// Project-relative root folder of the tool, for example <c>Assets/LowPolyWorldbuilder</c> or
        /// <c>Packages/com.yourcompany.lowpolyworldbuilder</c>. Editor only. Returns null if it cannot be resolved.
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
                string root = ToolRoot;
                return root == null ? null : System.IO.Path.GetFullPath(root).Replace('\\', '/');
            }
        }
#endif
    }
}
