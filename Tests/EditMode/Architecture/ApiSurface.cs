using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Mono.Cecil;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// Lists everything a project that uses the package can depend on (T-45): public types and members, enum values and
    /// serialized fields. The release script compares the list with the previous release's; a missing line means an update
    /// could break a project.
    /// </summary>
    /// <remarks>
    /// Line format: <c>assembly|kind|signature</c>. Kinds: T type, M method, F field, I member an implementer must provide
    /// (interface or abstract; adding one breaks too), E enum value, S serialized field (a rename with
    /// <c>FormerlySerializedAs</c> also lists the old name, so it does not count as removed).
    /// </remarks>
    public static class ApiSurface
    {
        /// <summary>The sorted lines of the given assembly files.</summary>
        public static List<string> Read(params string[] assemblyPaths)
        {
            List<ModuleDefinition> modules = assemblyPaths.Select(p => ModuleDefinition.ReadModule(p)).ToList();
            try
            {
                var types = new Dictionary<string, TypeDefinition>();
                foreach (TypeDefinition type in modules.SelectMany(m => m.GetTypes()))
                {
                    types[type.FullName] = type;
                }

                var lines = new SortedSet<string>(StringComparer.Ordinal);
                foreach (ModuleDefinition module in modules)
                {
                    foreach (TypeDefinition type in module.GetTypes())
                    {
                        if (!type.FullName.Contains("<"))
                        {
                            AddType(lines, module.Assembly.Name.Name, type, types);
                        }
                    }
                }

                return lines.ToList();
            }
            finally
            {
                modules.ForEach(m => m.Dispose());
            }
        }

        private static void AddType(SortedSet<string> lines, string assembly, TypeDefinition type, Dictionary<string, TypeDefinition> types)
        {
            bool visible = IsVisible(type);
            if (visible)
            {
                lines.Add(assembly + "|T|" + type.FullName);
                foreach (InterfaceImplementation i in type.Interfaces)
                {
                    TypeDefinition definition = Find(i.InterfaceType, types);
                    if (definition == null || IsVisible(definition))
                    {
                        lines.Add(assembly + "|T|" + type.FullName + " : " + i.InterfaceType.FullName);
                    }
                }

                if (type.BaseType != null)
                {
                    lines.Add(assembly + "|T|" + type.FullName + " : " + type.BaseType.FullName);
                }
            }

            if (type.IsEnum)
            {
                // Values are listed for hidden enums too: serialized data stores the numbers.
                foreach (FieldDefinition f in type.Fields.Where(f => f.IsStatic))
                {
                    lines.Add(assembly + "|E|" + type.FullName + "." + f.Name + "=" + f.Constant);
                }

                return;
            }

            if (visible)
            {
                foreach (MethodDefinition m in type.Methods.Where(m => m.IsPublic || ((m.IsFamily || m.IsFamilyOrAssembly) && !type.IsSealed)))
                {
                    lines.Add(assembly + (m.IsAbstract ? "|I|" : "|M|") + Signature(m));
                }

                foreach (FieldDefinition f in type.Fields.Where(f => f.IsPublic || ((f.IsFamily || f.IsFamilyOrAssembly) && !type.IsSealed)))
                {
                    lines.Add(assembly + "|F|" + type.FullName + "." + f.Name + " : " + f.FieldType.FullName);
                }
            }

            if (type.IsSerializable || IsUnityObject(type, types))
            {
                foreach (FieldDefinition f in type.Fields.Where(IsSerialized))
                {
                    lines.Add(assembly + "|S|" + type.FullName + "." + f.Name + " : " + f.FieldType.FullName);
                    foreach (CustomAttribute a in f.CustomAttributes.Where(a => a.AttributeType.Name == "FormerlySerializedAsAttribute"))
                    {
                        lines.Add(assembly + "|S|" + type.FullName + "." + a.ConstructorArguments[0].Value + " : " + f.FieldType.FullName);
                    }
                }
            }
        }

        private static string Signature(MethodDefinition m)
        {
            var sb = new StringBuilder(m.DeclaringType.FullName).Append('.').Append(m.Name);
            if (m.HasGenericParameters)
            {
                sb.Append('`').Append(m.GenericParameters.Count);
            }

            return sb.Append('(').Append(string.Join(", ", m.Parameters.Select(p => p.ParameterType.FullName + " " + p.Name + (p.IsOptional ? "?" : ""))))
                .Append(") : ").Append(m.ReturnType.FullName).ToString();
        }

        private static bool IsVisible(TypeDefinition type) =>
            type.IsPublic || ((type.IsNestedPublic || type.IsNestedFamily || type.IsNestedFamilyOrAssembly) && IsVisible(type.DeclaringType));

        private static bool IsSerialized(FieldDefinition f) =>
            !f.IsStatic && !f.IsInitOnly && !f.IsNotSerialized && !f.Name.Contains("<") &&
            (f.IsPublic || f.CustomAttributes.Any(a => a.AttributeType.Name == "SerializeField" || a.AttributeType.Name == "SerializeReference"));

        private static bool IsUnityObject(TypeDefinition type, Dictionary<string, TypeDefinition> types)
        {
            for (TypeReference b = type.BaseType; b != null; b = Find(b, types)?.BaseType)
            {
                if (b.Namespace.StartsWith("UnityEngine", StringComparison.Ordinal) || b.Namespace.StartsWith("UnityEditor", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static TypeDefinition Find(TypeReference reference, Dictionary<string, TypeDefinition> types) =>
            types.TryGetValue(reference.GetElementType().FullName, out TypeDefinition d) ? d : null;
    }
}
