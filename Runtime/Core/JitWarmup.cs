using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Compiles the methods of the given types ahead of their first call. Under the editor's Mono JIT, the first call of a
    /// rarely used path (for example the first chunk unload) otherwise costs a few milliseconds in some later frame.
    /// Players built with IL2CPP compile ahead of time, where this does nothing measurable. Call at load time.
    /// </summary>
    public static class JitWarmup
    {
        /// <summary>Prepares every method and constructor declared by the types (and their nested types).</summary>
        public static void Prepare(params Type[] types)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static |
                                       BindingFlags.DeclaredOnly;
            foreach (Type type in types)
            {
                if (type == null || type.ContainsGenericParameters)
                {
                    continue;
                }

                RuntimeTypeHandle[] instantiation = null;
                if (type.IsGenericType)
                {
                    Type[] args = type.GetGenericArguments();
                    instantiation = new RuntimeTypeHandle[args.Length];
                    for (int i = 0; i < args.Length; i++)
                    {
                        instantiation[i] = args[i].TypeHandle;
                    }
                }

                foreach (MethodInfo method in type.GetMethods(flags))
                {
                    if (!method.IsAbstract && !method.ContainsGenericParameters)
                    {
                        Prepare(method, instantiation);
                    }
                }

                foreach (ConstructorInfo constructor in type.GetConstructors(flags))
                {
                    Prepare(constructor, instantiation);
                }

                foreach (Type nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!nested.ContainsGenericParameters)
                    {
                        Prepare(nested);
                    }
                }
            }
        }

        private static void Prepare(MethodBase method, RuntimeTypeHandle[] instantiation)
        {
            try
            {
                if (instantiation != null)
                {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle, instantiation);
                }
                else
                {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                }
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is TypeLoadException ||
                                      e is BadImageFormatException || e is MissingMethodException)
            {
                // Some methods (externs, runtime-implemented) cannot be prepared; they need no JIT anyway.
            }
        }
    }
}
