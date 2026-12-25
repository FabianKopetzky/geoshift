using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// Project settings a player build with a world needs (T-45). They live in the user's project, not in the package, so
    /// <see cref="WorldBuildProcessor"/> applies them when a build contains a world.
    /// </summary>
    public static class BuildRequirements
    {
        private const string StrippingProperty = "m_BrgStripping";
        private const int KeepAll = 2;

        /// <summary>
        /// Sets <i>Project Settings &gt; Graphics &gt; BatchRendererGroup Variants</i> to <i>Keep All</i>. Foliage and
        /// instanced objects are drawn by a BatchRendererGroup, which no scene renderer refers to, so the default setting
        /// strips their shader variants. Unity has no public setter, hence the serialized property.
        /// </summary>
        /// <returns>True if the setting was changed.</returns>
        public static bool KeepInstancingVariants()
        {
            Object settings = GraphicsSettings.GetGraphicsSettings();
            using (var serialized = new SerializedObject(settings))
            {
                SerializedProperty stripping = serialized.FindProperty(StrippingProperty);
                if (stripping == null)
                {
                    Debug.LogWarning("[Geoshift] Could not check Project Settings > Graphics > BatchRendererGroup Variants. Set it to Keep All, or foliage is missing in builds.");
                    return false;
                }

                if (stripping.intValue == KeepAll)
                {
                    return false;
                }

                stripping.intValue = KeepAll;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            AssetDatabase.SaveAssetIfDirty(settings);
            return true;
        }
    }
}
