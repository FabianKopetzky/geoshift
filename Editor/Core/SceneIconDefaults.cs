using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Keeps the Geoshift script icon out of the Scene view. Unity draws a script's icon at every object with the component,
    /// which would cover a world with thousands of placed objects. Each component is switched off once per project; icons
    /// the user switches on in the Gizmos menu afterwards stay on.
    /// </summary>
    [InitializeOnLoad]
    internal static class SceneIconDefaults
    {
        private const string HandledFile = "Library/LPW/SceneIcons.txt"; // Unity keeps the gizmo settings in Library, too

        static SceneIconDefaults() => EditorApplication.delayCall += Apply;

        /// <summary>Switches off the Scene view icons of components not handled before.</summary>
        internal static void Apply()
        {
            var handled = new HashSet<string>(File.Exists(HandledFile) ? File.ReadAllLines(HandledFile) : Array.Empty<string>());
            int before = handled.Count;
            GizmoUtility.GetGizmoInfo(); // Unity fills its list here; without it no type is known after a start
            foreach (Type type in Components())
            {
                // Unknown to Unity until the script has been imported; tried again after the next reload.
                if (!handled.Contains(type.FullName) && GizmoUtility.TryGetGizmoInfo(type, out GizmoInfo info) && info.hasIcon)
                {
                    GizmoUtility.SetIconEnabled(type, false);
                    handled.Add(type.FullName);
                }
            }

            if (handled.Count != before)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(HandledFile));
                File.WriteAllLines(HandledFile, handled);
            }
        }

        /// <summary>The tool's component types.</summary>
        internal static IEnumerable<Type> Components()
        {
            foreach (Type type in TypeCache.GetTypesDerivedFrom<MonoBehaviour>())
            {
                if (!type.IsAbstract && type.Namespace != null && type.Namespace.StartsWith("LowPolyWorldbuilder", StringComparison.Ordinal))
                {
                    yield return type;
                }
            }
        }
    }
}
