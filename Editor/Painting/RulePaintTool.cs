using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Materials;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// Rule Paint (T-40, MP-13): a brush that applies the active <see cref="MaterialRuleSet"/> under the cursor, the brush
    /// strength scaling every rule. While the tool is active the visible region shows a preview of the rule set coloured
    /// by palette material. Each stroke is one undo step.
    /// </summary>
    [EditorTool("Rule Paint")]
    public sealed class RulePaintTool : SculptTool
    {
        private RulePaintRunner _rules;

        /// <inheritdoc/>
        protected override string UndoName => "Rule Paint";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Paint/Rule Paint", false, 47)]
        public static void Select() => ToolManager.SetActiveTool<RulePaintTool>();

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            MaterialRuleSet set = BrushSession.instance.Paint.RuleSet;
            if (set == null || strength <= 0f)
            {
                return;
            }

            MaterialRuleData[] rules = set.ToData();
            for (int i = 0; i < rules.Length; i++)
            {
                rules[i].Opacity *= strength;
            }

            _rules ??= new RulePaintRunner(Scope);
            _rules.Apply(context.Field, rules, RuleArea.InBrush(shape), set.Settings, context.Extent, null, StrokeUndo);
            RulePreview.Instance.MarkDirty();
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            if (e.type == EventType.Repaint && context != null && BrushSession.instance.Paint.RulePreview)
            {
                RulePreview.Instance.Draw(context, view);
            }
        }

        /// <inheritdoc/>
        public override void OnWillBeDeactivated()
        {
            base.OnWillBeDeactivated();
            RulePreview.Instance.Clear();
        }

        /// <inheritdoc/>
        protected override void OnDisable()
        {
            base.OnDisable();
            _rules?.Dispose();
            _rules = null;
        }
    }

    /// <summary>
    /// Preview of a material rule set in the visible region (T-40): copies the bricks around the Scene view pivot, applies
    /// the rules to the copy and draws it coloured by palette material over the terrain. Rebuilt at most twice a second,
    /// when the view moved, the rules changed or the terrain was edited.
    /// </summary>
    public sealed class RulePreview : IDisposable
    {
        /// <summary>Half size of the previewed region in metres (horizontal).</summary>
        public const float HalfWidth = 64f;

        /// <summary>Half height of the previewed region in metres.</summary>
        public const float HalfHeight = 40f;

        private static RulePreview s_Instance;
        private readonly FieldPreviewLayer _layer = new FieldPreviewLayer();
        private readonly NativeScope _scope = new NativeScope("RulePreview");
        private readonly RulePaintRunner _runner;
        private readonly Color[] _colors = new Color[MaterialPalette.MaxEntries];
        private float3 _center = new float3(float.MaxValue);
        private int _hash;
        private double _lastUpdate;
        private bool _dirty = true;

        private RulePreview()
        {
            _runner = new RulePaintRunner(_scope);
            AssemblyReloadEvents.beforeAssemblyReload += Dispose;
        }

        /// <summary>The shared preview.</summary>
        public static RulePreview Instance => s_Instance ??= new RulePreview();

        /// <summary>True when a preview is shown.</summary>
        public bool HasPreview => _layer.HasPreview;

        /// <summary>Bounds of the last previewed region.</summary>
        public Aabb Region { get; private set; }

        /// <summary>Time of the last rebuild in milliseconds.</summary>
        public double LastUpdateMs => _layer.LastUpdateMs;

        /// <summary>Requests a rebuild (terrain or rules changed).</summary>
        public void MarkDirty() => _dirty = true;

        /// <summary>Removes the preview.</summary>
        public void Clear()
        {
            _layer.Clear();
            _dirty = true;
        }

        /// <summary>Rebuilds the preview for a region now with the given rules (also used by tests).</summary>
        public void Rebuild(AuthoringContext context, MaterialRuleData[] rules, in RulePaintSettings settings, Aabb region)
        {
            Region = region;
            RulePaintRunner runner = _runner;
            RulePaintSettings s = settings;
            _layer.UpdateRegion(context.Field, region, copy => runner.Apply(copy, rules, RuleArea.InBox(region), s));
            _dirty = false;
        }

        /// <summary>Draws the preview of the active rule set around the view's pivot, rebuilding it when needed.</summary>
        public void Draw(AuthoringContext context, SceneView view)
        {
            MaterialRuleSet set = BrushSession.instance.Paint.RuleSet;
            if (set == null || context == null)
            {
                return;
            }

            MaterialRuleData[] rules = set.ToData();
            int hash = HashOf(rules, set);
            float3 pivot = view.pivot;
            bool moved = math.distance(pivot, _center) > HalfWidth * 0.25f;
            double now = EditorApplication.timeSinceStartup;
            if ((moved || hash != _hash || _dirty) && now - _lastUpdate > 0.5 && !context.IsBusy)
            {
                _center = pivot;
                _hash = hash;
                _lastUpdate = now;
                try
                {
                    Rebuild(context, rules, set.Settings, Aabb.FromCenterExtents(pivot, new float3(HalfWidth, HalfHeight, HalfWidth)));
                }
                catch (ArgumentException)
                {
                    _layer.Clear();
                }
            }

            FillColors(context.Asset != null ? context.Asset.Palette : null, _colors);
            _layer.DrawMaterials(_colors, 0.85f);
        }

        /// <summary>One colour per palette index (the side surface tint), magenta for missing entries.</summary>
        public static void FillColors(MaterialPalette palette, Color[] colors)
        {
            for (int i = 0; i < colors.Length; i++)
            {
                colors[i] = palette != null && i < palette.Count && palette[i] != null ? palette[i].Side.Tint : new Color(1f, 0f, 1f);
            }
        }

        private static int HashOf(MaterialRuleData[] rules, MaterialRuleSet set)
        {
            int hash = rules.Length * 397 ^ set.EnclosureRays ^ set.EnclosureDistance.GetHashCode();
            foreach (MaterialRuleData r in rules)
            {
                hash = hash * 31 + JsonUtility.ToJson(r).GetHashCode();
            }

            return hash;
        }

        /// <summary>Frees the preview.</summary>
        public void Dispose()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
            _layer.Dispose();
            _runner.Dispose();
            _scope.Dispose();
            if (s_Instance == this)
            {
                s_Instance = null;
            }
        }
    }
}
