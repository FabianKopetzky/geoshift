using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>Stand-alone window around <see cref="MaterialRulesPanel"/> (T-40).</summary>
    public sealed class MaterialRulesWindow : EditorWindow
    {
        /// <summary>Opens the window.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Paint/Material Rules…", false, 48)]
        public static void Open() => GetWindow<MaterialRulesWindow>("Material Rules");

        private void CreateGUI()
        {
            minSize = new Vector2(320f, 240f);
            var scroll = new UnityEngine.UIElements.ScrollView();
            scroll.style.paddingLeft = 6;
            scroll.style.paddingRight = 6;
            scroll.style.paddingTop = 6;
            scroll.Add(new MaterialRulesPanel());
            rootVisualElement.Add(scroll);
        }
    }
}
