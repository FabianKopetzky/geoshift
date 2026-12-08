using System.Collections.Generic;
using UnityEditor.Build;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// Removes every shader variant with the editor cutaway keyword (<see cref="SectionViewController.ClipKeyword"/>)
    /// from player and asset bundle builds (T-15): the clip code path has no runtime cost and no variants ship.
    /// </summary>
    public sealed class ClipVariantStripper : IPreprocessShaders
    {
        /// <inheritdoc/>
        public int callbackOrder => 0;

        /// <summary>True if a variant with these keywords must not ship.</summary>
        public static bool ShouldStrip(IEnumerable<string> keywords)
        {
            foreach (string keyword in keywords)
            {
                if (keyword == SectionViewController.ClipKeyword)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Removes the clip variants from a compile list; returns how many were removed.</summary>
        public static int Strip(IList<ShaderCompilerData> data)
        {
            int removed = 0;
            var names = new List<string>(8);
            for (int i = data.Count - 1; i >= 0; i--)
            {
                names.Clear();
                foreach (ShaderKeyword keyword in data[i].shaderKeywordSet.GetShaderKeywords())
                {
                    names.Add(keyword.name);
                }

                if (ShouldStrip(names))
                {
                    data.RemoveAt(i);
                    removed++;
                }
            }

            return removed;
        }

        /// <inheritdoc/>
        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data) => Strip(data);
    }
}
