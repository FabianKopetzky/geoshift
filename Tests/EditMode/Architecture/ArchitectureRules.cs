using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// The project's architecture rules (Implementation Tickets 2.2 and 2.3) as pure functions, so they can be
    /// checked against the real code base and against synthetic sources in self-tests.
    /// </summary>
    internal static class ArchitectureRules
    {
        public const string Root = "Root";
        public const string Editor = "Editor";
        public const string Tests = "Tests";
        public const string Samples = "Samples";
        public const string SamplesEditor = "SamplesEditor";

        /// <summary>The only assembly definitions allowed inside the tool folder.</summary>
        public static readonly string[] AllowedAssemblies =
        {
            "LowPolyWorldbuilder.Runtime",
            "LowPolyWorldbuilder.Editor",
            "LowPolyWorldbuilder.Tests.EditMode",
            "LowPolyWorldbuilder.Tests.PlayMode",
        };

        /// <summary>Second namespace segments that name a module. Anything else directly under the root is the public API.</summary>
        public static readonly string[] RuntimeModules =
        {
            "Core", "Data", "Terrain", "Baking", "Streaming", "Foliage", "Objects", "Dynamics", "Elements",
            "Wind", "Zones", "Maps", "Settings", "Debugging",
        };

        /// <summary>Static fields allowed to hold mutable state (PK-04).</summary>
        public static readonly string[] AllowedStaticState =
        {
            "LowPolyWorldbuilder.WorldManager.s_Instances",
            "LowPolyWorldbuilder.WorldManager.OnWorldLoading", // T-33: global world events (product owner T33-0)
            "LowPolyWorldbuilder.WorldManager.OnWorldLoaded",
            "LowPolyWorldbuilder.WorldManager.OnWorldUnloaded",
        };

        private static readonly Dictionary<string, string[]> s_Allowed = BuildAllowedTable();

        private static Dictionary<string, string[]> BuildAllowedTable()
        {
            string[] baseOnly = { "Core", "Data" };
            string[] content = { "Core", "Data", "Terrain", "Baking", "Streaming", "Settings", "Wind", "Zones" };
            string[] allRuntime = RuntimeModules;
            string[] allRuntimeAndRoot = RuntimeModules.Concat(new[] { Root }).ToArray();

            return new Dictionary<string, string[]>
            {
                ["Core"] = Array.Empty<string>(),
                ["Data"] = new[] { "Core" },
                ["Terrain"] = baseOnly,
                ["Baking"] = new[] { "Core", "Data", "Terrain" },
                ["Settings"] = baseOnly,
                ["Wind"] = baseOnly,
                ["Zones"] = baseOnly,
                ["Maps"] = baseOnly,
                ["Streaming"] = new[] { "Core", "Data", "Terrain", "Baking", "Settings" },
                ["Foliage"] = content,
                ["Objects"] = content,
                ["Dynamics"] = content,
                ["Elements"] = content,
                // Debugging tools (overlay, settings panel) read the loaded worlds through the root API; the root API
                // does not reference Debugging (DECISIONS.md T21-5).
                ["Debugging"] = allRuntimeAndRoot,
                [Root] = allRuntime.Where(m => m != "Debugging").ToArray(),
                [Editor] = allRuntimeAndRoot,
                [Tests] = allRuntimeAndRoot.Concat(new[] { Editor }).ToArray(),
                [Samples] = allRuntimeAndRoot,
                [SamplesEditor] = allRuntimeAndRoot.Concat(new[] { Editor }).ToArray(),
            };
        }

        /// <summary>True if code in module <paramref name="from"/> may reference module <paramref name="to"/>.</summary>
        public static bool IsAllowed(string from, string to)
        {
            if (from == to)
            {
                return true;
            }

            return s_Allowed.TryGetValue(from, out string[] allowed) && Array.IndexOf(allowed, to) >= 0;
        }

        /// <summary>Maps a namespace to its module (<c>LowPolyWorldbuilder.Terrain.Fields</c> to <c>Terrain</c>).</summary>
        /// <returns>The module, or null if the namespace is not part of the tool.</returns>
        public static string ModuleOfNamespace(string ns)
        {
            if (string.IsNullOrEmpty(ns))
            {
                return null;
            }

            if (ns == "LowPolyWorldbuilder")
            {
                return Root;
            }

            if (!ns.StartsWith("LowPolyWorldbuilder.", StringComparison.Ordinal))
            {
                return null;
            }

            string second = ns.Substring("LowPolyWorldbuilder.".Length).Split('.')[0];
            if (second == Editor || second == Tests || Array.IndexOf(RuntimeModules, second) >= 0)
            {
                return second;
            }

            // LowPolyWorldbuilder.SomeType: a type in the root namespace.
            return Root;
        }

        /// <summary>Module that owns a file, derived from its path relative to the tool root.</summary>
        /// <returns>The module, or null for files outside the scanned folders.</returns>
        public static string ModuleOfPath(string relativePath, string declaredNamespace)
        {
            string path = relativePath.Replace('\\', '/');
            if (path.StartsWith("Editor/", StringComparison.Ordinal))
            {
                return Editor;
            }

            if (path.StartsWith("Tests/", StringComparison.Ordinal))
            {
                return Tests;
            }

            if (path.StartsWith("Samples/", StringComparison.Ordinal))
            {
                return path.Contains("/Editor/") ? SamplesEditor : Samples;
            }

            if (path.StartsWith("Runtime/", StringComparison.Ordinal))
            {
                return ModuleOfNamespace(declaredNamespace);
            }

            return null;
        }

        /// <summary>Module the folder of a runtime file implies (<c>Runtime/Api</c> is the root API).</summary>
        public static string ExpectedRuntimeModule(string relativePath)
        {
            string[] parts = relativePath.Replace('\\', '/').Split('/');
            if (parts.Length < 3 || parts[0] != "Runtime")
            {
                return null;
            }

            return parts[1] == "Api" ? Root : parts[1];
        }

        private static readonly Regex s_CommentsAndStrings = new Regex(
            @"//[^\n]*|/\*[\s\S]*?\*/|@""(?:""""|[^""])*""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])+'",
            RegexOptions.Compiled);

        private static readonly Regex s_Namespace = new Regex(@"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_Using = new Regex(
            @"^\s*(?:global\s+)?using\s+(?:static\s+)?(?:\w+\s*=\s*)?(?:global::)?(LowPolyWorldbuilder(?:\.\w+)*)",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_Qualified = new Regex(@"(?<![\w.])(?:global::)?(LowPolyWorldbuilder(?:\.\w+)+)", RegexOptions.Compiled);

        /// <summary>Removes comments, string and character literals, keeping line structure intact.</summary>
        public static string StripCommentsAndStrings(string source)
        {
            return s_CommentsAndStrings.Replace(source, m =>
            {
                // Keep newlines so line-based preprocessor tracking still works.
                var sb = new StringBuilder(m.Length);
                foreach (char c in m.Value)
                {
                    sb.Append(c == '\n' ? '\n' : ' ');
                }

                return sb.ToString();
            });
        }

        /// <summary>
        /// Checks one source file: folder/namespace agreement, dependency direction of <c>using</c> directives and
        /// fully qualified references, and unguarded <c>UnityEditor</c> use in runtime code.
        /// </summary>
        /// <param name="relativePath">Path relative to the tool root, with forward slashes.</param>
        /// <param name="source">The file content.</param>
        /// <returns>Human-readable violations; empty when the file is clean.</returns>
        public static List<string> FindSourceViolations(string relativePath, string source)
        {
            var violations = new List<string>();
            string code = StripCommentsAndStrings(source);

            Match nsMatch = s_Namespace.Match(code);
            string declared = nsMatch.Success ? nsMatch.Groups[1].Value : null;
            string module = ModuleOfPath(relativePath, declared);
            if (module == null)
            {
                return violations;
            }

            bool isRuntime = relativePath.StartsWith("Runtime/", StringComparison.Ordinal);
            if (isRuntime && declared != null)
            {
                string expected = ExpectedRuntimeModule(relativePath);
                if (expected != null && expected != module)
                {
                    violations.Add($"{relativePath}: namespace '{declared}' does not match folder module '{expected}'.");
                }
            }

            // Ignore namespace declarations themselves when looking for references.
            string body = s_Namespace.Replace(code, string.Empty);
            var referenced = new HashSet<string>();
            foreach (Match m in s_Using.Matches(body))
            {
                referenced.Add(m.Groups[1].Value);
            }

            foreach (Match m in s_Qualified.Matches(body))
            {
                referenced.Add(m.Groups[1].Value);
            }

            foreach (string reference in referenced.OrderBy(r => r, StringComparer.Ordinal))
            {
                string target = ModuleOfNamespace(reference);
                if (target != null && !IsAllowed(module, target))
                {
                    violations.Add($"{relativePath}: module '{module}' must not reference '{reference}' (module '{target}').");
                }
            }

            if (isRuntime)
            {
                violations.AddRange(FindUnguardedEditorUse(relativePath, code));
            }

            return violations;
        }

        /// <summary>Finds <c>UnityEditor</c> references in runtime code that are not inside an <c>#if UNITY_EDITOR</c> block.</summary>
        public static IEnumerable<string> FindUnguardedEditorUse(string relativePath, string strippedCode)
        {
            var stack = new List<string>();
            string[] lines = strippedCode.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith("#if", StringComparison.Ordinal))
                {
                    stack.Add(line.Substring(3).Trim());
                    continue;
                }

                if (line.StartsWith("#elif", StringComparison.Ordinal) && stack.Count > 0)
                {
                    stack[stack.Count - 1] = line.Substring(5).Trim();
                    continue;
                }

                if (line.StartsWith("#else", StringComparison.Ordinal) && stack.Count > 0)
                {
                    stack[stack.Count - 1] = "!(" + stack[stack.Count - 1] + ")";
                    continue;
                }

                if (line.StartsWith("#endif", StringComparison.Ordinal) && stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                    continue;
                }

                if (Regex.IsMatch(line, @"\bUnityEditor\b") && !stack.Any(IsEditorCondition))
                {
                    yield return $"{relativePath}:{i + 1}: UnityEditor used in runtime code outside '#if UNITY_EDITOR'.";
                }
            }
        }

        private static bool IsEditorCondition(string condition)
        {
            return !condition.StartsWith("!(", StringComparison.Ordinal) && Regex.IsMatch(condition, @"(?<!!)\bUNITY_EDITOR\b");
        }

        /// <summary>
        /// Checks the compiled runtime assembly: every reference from a type in one module to a type in another
        /// module of the same assembly must follow the dependency direction. Catches references that need no
        /// <c>using</c> directive (parent-namespace lookup), which a source scan cannot see.
        /// </summary>
        /// <param name="assemblyPath">Path of the compiled assembly.</param>
        public static List<string> FindIlViolations(string assemblyPath)
        {
            var violations = new SortedSet<string>(StringComparer.Ordinal);
            using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(assemblyPath))
            {
                ModuleDefinition module = assembly.MainModule;
                foreach (TypeDefinition type in module.GetTypes())
                {
                    string from = ModuleOfNamespace(OuterNamespace(type));
                    if (from == null)
                    {
                        continue;
                    }

                    void Check(TypeReference reference)
                    {
                        foreach (TypeReference t in Flatten(reference))
                        {
                            // Only types defined in this assembly; external references have an assembly scope.
                            if (t.Scope is AssemblyNameReference)
                            {
                                continue;
                            }

                            string to = ModuleOfNamespace(OuterNamespace(t));
                            if (to != null && !IsAllowed(from, to))
                            {
                                violations.Add($"{type.FullName} ({from}) references {t.FullName} ({to}).");
                            }
                        }
                    }

                    Check(type.BaseType);
                    foreach (InterfaceImplementation i in type.Interfaces)
                    {
                        Check(i.InterfaceType);
                    }

                    foreach (CustomAttribute a in type.CustomAttributes)
                    {
                        Check(a.AttributeType);
                    }

                    foreach (FieldDefinition f in type.Fields)
                    {
                        Check(f.FieldType);
                    }

                    foreach (PropertyDefinition p in type.Properties)
                    {
                        Check(p.PropertyType);
                    }

                    foreach (EventDefinition e in type.Events)
                    {
                        Check(e.EventType);
                    }

                    foreach (MethodDefinition m in type.Methods)
                    {
                        Check(m.ReturnType);
                        foreach (ParameterDefinition p in m.Parameters)
                        {
                            Check(p.ParameterType);
                        }

                        if (!m.HasBody)
                        {
                            continue;
                        }

                        foreach (VariableDefinition v in m.Body.Variables)
                        {
                            Check(v.VariableType);
                        }

                        foreach (Instruction ins in m.Body.Instructions)
                        {
                            switch (ins.Operand)
                            {
                                case TypeReference tr:
                                    Check(tr);
                                    break;
                                case MethodReference mr:
                                    Check(mr.DeclaringType);
                                    Check(mr.ReturnType);
                                    if (mr is GenericInstanceMethod gim)
                                    {
                                        foreach (TypeReference ga in gim.GenericArguments)
                                        {
                                            Check(ga);
                                        }
                                    }

                                    break;
                                case FieldReference fr:
                                    Check(fr.DeclaringType);
                                    Check(fr.FieldType);
                                    break;
                            }
                        }
                    }
                }
            }

            return violations.ToList();
        }

        private static string OuterNamespace(TypeReference type)
        {
            TypeReference t = type;
            while (t.DeclaringType != null)
            {
                t = t.DeclaringType;
            }

            return t.Namespace;
        }

        private static IEnumerable<TypeReference> Flatten(TypeReference reference)
        {
            if (reference == null || reference.IsGenericParameter)
            {
                yield break;
            }

            switch (reference)
            {
                case GenericInstanceType git:
                    foreach (TypeReference t in Flatten(git.ElementType))
                    {
                        yield return t;
                    }

                    foreach (TypeReference arg in git.GenericArguments)
                    {
                        foreach (TypeReference t in Flatten(arg))
                        {
                            yield return t;
                        }
                    }

                    yield break;
                case TypeSpecification spec:
                    foreach (TypeReference t in Flatten(spec.ElementType))
                    {
                        yield return t;
                    }

                    yield break;
                default:
                    yield return reference;
                    yield break;
            }
        }

        private static readonly Type[] s_MutableCollections =
        {
            typeof(List<>), typeof(Dictionary<,>), typeof(HashSet<>), typeof(Queue<>), typeof(Stack<>),
            typeof(LinkedList<>), typeof(SortedDictionary<,>), typeof(SortedList<,>), typeof(SortedSet<>),
        };

        /// <summary>
        /// Finds static fields that hold mutable state: non-readonly statics, and readonly statics of mutable
        /// collection types. Constants and compiler-generated caches are ignored (PK-04).
        /// </summary>
        public static List<string> FindStaticMutableState(Assembly assembly)
        {
            var violations = new List<string>();
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (Type type in assembly.GetTypes())
            {
                if (IsCompilerGenerated(type) || ModuleOfNamespace(OuterNamespace(type)) == null)
                {
                    continue;
                }

                foreach (FieldInfo field in type.GetFields(flags))
                {
                    if (field.IsLiteral)
                    {
                        continue;
                    }

                    string id = type.FullName + "." + field.Name;
                    if (Array.IndexOf(AllowedStaticState, id) >= 0)
                    {
                        continue;
                    }

                    bool mutableCollection = field.FieldType.IsGenericType &&
                                             Array.IndexOf(s_MutableCollections, field.FieldType.GetGenericTypeDefinition()) >= 0;
                    if (!field.IsInitOnly || mutableCollection)
                    {
                        violations.Add(id + (field.IsInitOnly ? " (readonly mutable collection)" : " (non-readonly static)"));
                    }
                }
            }

            return violations;
        }

        private static string OuterNamespace(Type type)
        {
            Type t = type;
            while (t.DeclaringType != null)
            {
                t = t.DeclaringType;
            }

            return t.Namespace;
        }

        private static bool IsCompilerGenerated(Type type)
        {
            for (Type t = type; t != null; t = t.DeclaringType)
            {
                // '<' marks C# compiler types (lambdas, iterators); '$' marks types generated by Burst's IL
                // post-processor (direct-call function pointers).
                if (t.Name.StartsWith("<", StringComparison.Ordinal) || t.Name.Contains("$") ||
                    t.IsDefined(typeof(CompilerGeneratedAttribute), false))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
