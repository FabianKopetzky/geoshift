using System.Collections.Generic;
using System.IO;
using System.Linq;
using LowPolyWorldbuilder.Core;
using NUnit.Framework;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>Enforces the assembly layout, dependency direction and static-state rules of the code base.</summary>
    public class ArchitectureTests
    {
        private static string ToolRoot
        {
            get
            {
                string root = PackagePaths.ToolRootFullPath;
                Assert.That(root, Is.Not.Null, "Tool root could not be resolved.");
                return root;
            }
        }

        private static IEnumerable<string> SourceFiles()
        {
            string root = ToolRoot;
            foreach (string folder in new[] { "Runtime", "Editor", "Tests", "Samples" })
            {
                string dir = Path.Combine(root, folder);
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                foreach (string file in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories))
                {
                    yield return file;
                }
            }
        }

        private static string Relative(string fullPath)
        {
            return fullPath.Replace('\\', '/').Substring(ToolRoot.Length).TrimStart('/');
        }

        [Test]
        public void OnlyTheFourAllowedAssemblyDefinitionsExist()
        {
            string[] asmdefs = Directory.GetFiles(ToolRoot, "*.asmdef", SearchOption.AllDirectories)
                .Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToArray();
            string[] asmrefs = Directory.GetFiles(ToolRoot, "*.asmref", SearchOption.AllDirectories);

            // A release has no tests (T45-9).
            IEnumerable<string> expected = ArchitectureRules.AllowedAssemblies.Where(n => !PackagePaths.IsPackage || !n.Contains(".Tests."));
            CollectionAssert.AreEquivalent(expected, asmdefs);
            Assert.That(asmrefs, Is.Empty, "Assembly definition references (.asmref) are not allowed.");
        }

        [Test]
        public void SourceFilesFollowDependencyDirection()
        {
            var violations = new List<string>();
            int scanned = 0;
            foreach (string file in SourceFiles())
            {
                scanned++;
                violations.AddRange(ArchitectureRules.FindSourceViolations(Relative(file), File.ReadAllText(file)));
            }

            Assert.That(scanned, Is.GreaterThan(0), "No source files found.");
            Assert.That(violations, Is.Empty, string.Join("\n", violations));
        }

        [Test]
        public void CompiledRuntimeAssemblyFollowsDependencyDirection()
        {
            string path = typeof(WorldManager).Assembly.Location;
            Assert.That(File.Exists(path), "Runtime assembly not found at " + path);

            List<string> violations = ArchitectureRules.FindIlViolations(path);
            Assert.That(violations, Is.Empty, string.Join("\n", violations));
        }

        [Test]
        public void RuntimeAssemblyHasNoStaticMutableState()
        {
            List<string> violations = ArchitectureRules.FindStaticMutableState(typeof(WorldManager).Assembly);
            Assert.That(violations, Is.Empty, string.Join("\n", violations));
        }

        // ----- Self-tests: the rules must reject what they are meant to reject. -----

        [Test]
        public void ForbiddenUsingIsDetected()
        {
            const string source = "using LowPolyWorldbuilder.Terrain;\nnamespace LowPolyWorldbuilder.Core\n{\n    internal class Bad { }\n}\n";
            List<string> violations = ArchitectureRules.FindSourceViolations("Runtime/Core/Bad.cs", source);
            Assert.That(violations, Has.Count.EqualTo(1));
            StringAssert.Contains("LowPolyWorldbuilder.Terrain", violations[0]);
        }

        [Test]
        public void ForbiddenFullyQualifiedReferenceIsDetected()
        {
            const string source = "namespace LowPolyWorldbuilder.Terrain.Fields\n{\n    internal class Bad { LowPolyWorldbuilder.Streaming.Foo _foo; }\n}\n";
            List<string> violations = ArchitectureRules.FindSourceViolations("Runtime/Terrain/Fields/Bad.cs", source);
            Assert.That(violations, Has.Count.EqualTo(1));
        }

        [Test]
        public void RuntimeReferencingEditorIsDetected()
        {
            const string source = "using LowPolyWorldbuilder.Editor.Tools;\nnamespace LowPolyWorldbuilder\n{\n    public class Bad { }\n}\n";
            Assert.That(ArchitectureRules.FindSourceViolations("Runtime/Api/Bad.cs", source), Has.Count.EqualTo(1));
        }

        [Test]
        public void AllowedReferencesAndCommentsPass()
        {
            const string source = "using LowPolyWorldbuilder.Core;\n// See LowPolyWorldbuilder.Streaming.ChunkStreamer\n" +
                                  "namespace LowPolyWorldbuilder.Terrain\n{\n    /// <see cref=\"LowPolyWorldbuilder.Streaming.ChunkGrid\"/>\n" +
                                  "    internal class Good { string _s = \"LowPolyWorldbuilder.Streaming\"; }\n}\n";
            Assert.That(ArchitectureRules.FindSourceViolations("Runtime/Terrain/Good.cs", source), Is.Empty);
        }

        [Test]
        public void NamespaceMustMatchFolder()
        {
            const string source = "namespace LowPolyWorldbuilder.Terrain\n{\n    internal class Misplaced { }\n}\n";
            Assert.That(ArchitectureRules.FindSourceViolations("Runtime/Core/Misplaced.cs", source), Has.Count.EqualTo(1));
        }

        [Test]
        public void UnguardedUnityEditorInRuntimeIsDetected()
        {
            const string bad = "namespace LowPolyWorldbuilder.Core\n{\n    internal class A { void F() { UnityEditor.EditorApplication.Beep(); } }\n}\n";
            const string good = "namespace LowPolyWorldbuilder.Core\n{\n#if UNITY_EDITOR\n    internal class A { void F() { UnityEditor.EditorApplication.Beep(); } }\n#endif\n}\n";
            const string elseBranch = "namespace LowPolyWorldbuilder.Core\n{\n#if UNITY_EDITOR\n#else\n    internal class A { void F() { UnityEditor.EditorApplication.Beep(); } }\n#endif\n}\n";

            Assert.That(ArchitectureRules.FindSourceViolations("Runtime/Core/A.cs", bad), Has.Count.EqualTo(1));
            Assert.That(ArchitectureRules.FindSourceViolations("Runtime/Core/A.cs", good), Is.Empty);
            Assert.That(ArchitectureRules.FindSourceViolations("Runtime/Core/A.cs", elseBranch), Has.Count.EqualTo(1));
        }

        [Test]
        public void DependencyTableMatchesSpecification()
        {
            Assert.That(ArchitectureRules.IsAllowed("Data", "Core"));
            Assert.That(ArchitectureRules.IsAllowed("Terrain", "Data"));
            Assert.That(ArchitectureRules.IsAllowed("Streaming", "Terrain"));
            Assert.That(ArchitectureRules.IsAllowed("Foliage", "Streaming"));
            Assert.That(ArchitectureRules.IsAllowed(ArchitectureRules.Root, "Foliage"));
            Assert.That(ArchitectureRules.IsAllowed(ArchitectureRules.Editor, "Terrain"));

            Assert.That(ArchitectureRules.IsAllowed("Core", "Data"), Is.False);
            Assert.That(ArchitectureRules.IsAllowed("Terrain", "Streaming"), Is.False);
            Assert.That(ArchitectureRules.IsAllowed("Wind", "Terrain"), Is.False);
            Assert.That(ArchitectureRules.IsAllowed("Foliage", "Objects"), Is.False);
            Assert.That(ArchitectureRules.IsAllowed("Core", ArchitectureRules.Root), Is.False);
            Assert.That(ArchitectureRules.IsAllowed("Debugging", ArchitectureRules.Root), Is.True, "T21-5: debug tools read worlds");
            Assert.That(ArchitectureRules.IsAllowed(ArchitectureRules.Root, "Debugging"), Is.False, "T21-5: no cycle");
            foreach (string module in ArchitectureRules.RuntimeModules.Concat(new[] { ArchitectureRules.Root }))
            {
                Assert.That(ArchitectureRules.IsAllowed(module, ArchitectureRules.Editor), Is.False, module + " -> Editor");
            }
        }
    }
}
