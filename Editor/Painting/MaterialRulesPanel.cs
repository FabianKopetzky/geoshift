using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Materials;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// UI of the material rules (T-40): pick or create a <see cref="MaterialRuleSet"/>, edit its rules, switch the preview
    /// and apply the set to the whole world or the Region tool's selection. Hosted by the World window's Materials tab.
    /// </summary>
    public sealed class MaterialRulesPanel : VisualElement
    {
        private readonly ObjectField _set;
        private readonly VisualElement _inspector;
        private readonly Label _status;
        private readonly ProgressBar _progress;
        private readonly Button _applyWorld;
        private readonly Button _applySelection;

        /// <summary>Creates the panel.</summary>
        public MaterialRulesPanel()
        {
            PaintSettings paint = BrushSession.instance.Paint;
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            _set = new ObjectField("Rule set") { objectType = typeof(MaterialRuleSet), allowSceneObjects = false, value = paint.RuleSet };
            _set.style.flexGrow = 1f;
            _set.RegisterValueChangedCallback(e =>
            {
                BrushSession.instance.Paint.RuleSet = e.newValue as MaterialRuleSet;
                RulePreview.Instance.MarkDirty();
                Rebuild();
            });
            row.Add(_set);
            row.Add(new Button(CreateSet) { text = "New", tooltip = "Create a rule set with the mountain preset (grass, rock, snow, cave)." });
            Add(row);

            var preview = new Toggle("Preview in Scene view") { value = paint.RulePreview, tooltip = "Colours the region around the Scene view pivot with the rule result while Rule Paint is active." };
            preview.RegisterValueChangedCallback(e =>
            {
                BrushSession.instance.Paint.RulePreview = e.newValue;
                SceneView.RepaintAll();
            });
            Add(preview);

            _inspector = new VisualElement();
            Add(_inspector);

            var buttons = new VisualElement();
            buttons.style.flexDirection = FlexDirection.Row;
            buttons.style.marginTop = 4;
            _applyWorld = new Button(() => Apply(false)) { text = "Apply to World", tooltip = "Paints the whole world with the rule set (asynchronous, one undo step)." };
            _applySelection = new Button(() => Apply(true)) { text = "Apply to Selection", tooltip = "Paints inside the Region tool's selection." };
            var brush = new Button(RulePaintTool.Select) { text = "Rule Brush", tooltip = "Paint the rules with a brush." };
            foreach (Button b in new[] { _applyWorld, _applySelection, brush })
            {
                b.style.flexGrow = 1f;
                buttons.Add(b);
            }

            Add(buttons);
            _progress = new ProgressBar { lowValue = 0f, highValue = 1f };
            _progress.style.display = DisplayStyle.None;
            Add(_progress);
            _status = new Label();
            _status.style.whiteSpace = WhiteSpace.Normal;
            _status.style.opacity = 0.8f;
            Add(_status);
            Rebuild();
            schedule.Execute(Refresh).Every(200);
        }

        private void Rebuild()
        {
            _inspector.Clear();
            if (_set.value is MaterialRuleSet set)
            {
                var element = new InspectorElement(set);
                element.RegisterCallback<SerializedPropertyChangeEvent>(_ => RulePreview.Instance.MarkDirty());
                _inspector.Add(element);
            }
        }

        private void CreateSet()
        {
            string path = EditorUtility.SaveFilePanelInProject("New Material Rule Set", "MaterialRuleSet", "asset", "Where to save the rule set?");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            var set = ScriptableObject.CreateInstance<MaterialRuleSet>();
            set.ResetToMountainPreset(1, 3, 4, 6, 80f);
            AssetDatabase.CreateAsset(set, path);
            AssetDatabase.SaveAssets();
            _set.value = set;
        }

        private void Apply(bool selection)
        {
            AuthoringContext context = WorldTool.FindContext();
            if (context == null || !(_set.value is MaterialRuleSet set))
            {
                _status.text = context == null ? "No world loaded in the open scenes." : "Pick a rule set first.";
                return;
            }

            RuleArea area = RuleArea.World;
            if (selection)
            {
                RegionTool region = null;
                foreach (RegionTool tool in Resources.FindObjectsOfTypeAll<RegionTool>())
                {
                    region = tool;
                }

                if (region == null || !region.TryGetSelection(out RegionSelection selected))
                {
                    _status.text = "Place a selection with the Region tool first.";
                    return;
                }

                area = RuleArea.InBox(selected.Bounds);
            }

            RulePaintTask task = RulePaintTask.Of(context);
            if (!task.Start(set, area, selection ? "Apply Material Rules (Selection)" : "Apply Material Rules"))
            {
                _status.text = task.Status;
            }
        }

        private void Refresh()
        {
            AuthoringContext context = WorldTool.FindContext();
            RulePaintTask task = context != null ? RulePaintTask.Of(context) : null;
            bool running = task != null && task.IsRunning;
            _progress.style.display = running ? DisplayStyle.Flex : DisplayStyle.None;
            _applyWorld.SetEnabled(!running && context != null);
            _applySelection.SetEnabled(!running && context != null);
            if (task != null)
            {
                _progress.value = task.Progress01;
                _progress.title = running ? $"Applying rules… {task.Progress01:P0}" : "";
                _status.text = task.Status;
            }
        }
    }
}
