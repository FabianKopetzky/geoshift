using LowPolyWorldbuilder.Editor.Brushes;
using UnityEditor;
using UnityEditor.ShortcutManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Brush shortcuts (BR-08) in the Shortcut Manager under <i>Low Poly Worldbuilder/Brush</i>, active only while a
    /// <see cref="WorldTool"/> is the active tool, and rebindable. Defaults: <c>[</c> and <c>]</c> size, Shift + <c>[</c>
    /// and <c>]</c> strength. Holding Ctrl (invert) and Shift (smooth) while painting are mouse modifiers that the
    /// Shortcut Manager cannot bind (it does not take a bare modifier key); "Toggle Invert" is the rebindable form.
    /// </summary>
    public static class BrushShortcuts
    {
        /// <summary>Size change per key press (factor).</summary>
        public const float SizeStep = 1.15f;

        /// <summary>Strength change per key press.</summary>
        public const float StrengthStep = 0.05f;

        /// <summary>Shortcut id prefix.</summary>
        public const string Prefix = "Low Poly Worldbuilder/Brush/";

        [Shortcut(Prefix + "Decrease Size", typeof(WorldToolShortcutContext), KeyCode.LeftBracket)]
        private static void DecreaseSize() => Change(s => s.ScaleSize(1f / SizeStep));

        [Shortcut(Prefix + "Increase Size", typeof(WorldToolShortcutContext), KeyCode.RightBracket)]
        private static void IncreaseSize() => Change(s => s.ScaleSize(SizeStep));

        [Shortcut(Prefix + "Decrease Strength", typeof(WorldToolShortcutContext), KeyCode.LeftBracket, ShortcutModifiers.Shift)]
        private static void DecreaseStrength() => Change(s => s.AddStrength(-StrengthStep));

        [Shortcut(Prefix + "Increase Strength", typeof(WorldToolShortcutContext), KeyCode.RightBracket, ShortcutModifiers.Shift)]
        private static void IncreaseStrength() => Change(s => s.AddStrength(StrengthStep));

        [Shortcut(Prefix + "Toggle Invert", typeof(WorldToolShortcutContext))]
        private static void ToggleInvert() => Change(s => s.Invert = !s.Invert);

        private static void Change(System.Action<BrushState> change)
        {
            change(BrushSession.instance.State);
            BrushSession.instance.NotifyChanged();
            SceneView.RepaintAll();
        }
    }
}
