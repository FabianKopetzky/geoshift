using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Scene view overlay (UI Toolkit) with the shared brush settings, shown while a <see cref="WorldTool"/> is active:
    /// brush preset, size, strength, invert, and a hint line for the shortcuts.
    /// </summary>
    [Overlay(typeof(SceneView), OverlayId, "Brush", true)]
    public sealed class BrushSettingsOverlay : Overlay, ITransientOverlay
    {
        /// <summary>Overlay identifier.</summary>
        public const string OverlayId = "lpw-brush-overlay";

        /// <summary>Largest radius offered by the slider (larger values can be typed).</summary>
        public const float SliderMaxSize = 64f;

        private PopupField<BrushDefinition> _brush;
        private Slider _size;
        private Slider _strength;
        private Toggle _invert;
        private VisualElement _sculpt;
        private Label _timing;

        /// <inheritdoc/>
        public bool visible => ToolManager.activeToolType != null && typeof(WorldTool).IsAssignableFrom(ToolManager.activeToolType);

        /// <inheritdoc/>
        public override VisualElement CreatePanelContent()
        {
            var root = new VisualElement { style = { minWidth = 260 } };
            BrushState state = BrushSession.instance.State;

            List<BrushDefinition> brushes = BrushLibrary.FindAll();
            if (brushes.Count == 0)
            {
                root.Add(new HelpBox("No brush assets found. Run Window > Low Poly Worldbuilder > Development > Rebuild Default Brushes.", HelpBoxMessageType.Warning));
            }
            else
            {
                if (state.Brush == null || !brushes.Contains(state.Brush))
                {
                    state.Brush = brushes[0];
                }

                _brush = new PopupField<BrushDefinition>("Brush", brushes, state.Brush, b => b != null ? b.name : "None", b => b != null ? b.name : "None");
                _brush.RegisterValueChangedCallback(e => Apply(s => s.Brush = e.newValue));
                root.Add(_brush);
            }

            _size = new Slider("Size (m)", BrushState.MinSize, SliderMaxSize) { showInputField = true, value = state.Size };
            _size.RegisterValueChangedCallback(e => Apply(s => s.Size = e.newValue));
            root.Add(_size);

            _strength = new Slider("Strength", 0f, 1f) { showInputField = true, value = state.Strength };
            _strength.RegisterValueChangedCallback(e => Apply(s => s.Strength = e.newValue));
            root.Add(_strength);

            _invert = new Toggle("Invert") { value = state.Invert };
            _invert.RegisterValueChangedCallback(e => Apply(s => s.Invert = e.newValue));
            root.Add(_invert);

            root.Add(new Label("[ ] size · Shift+[ ] strength · hold Ctrl invert · hold Shift smooth")
            {
                style = { opacity = 0.7f, whiteSpace = WhiteSpace.Normal, marginTop = 4 },
            });

            root.Add(CreateSculptSection());
            ToolManager.activeToolChanged -= UpdateSections;
            ToolManager.activeToolChanged += UpdateSections;
            UpdateSections();

            // Shortcuts change the state outside the overlay: pull it back regularly.
            root.schedule.Execute(Refresh).Every(150);
            return root;
        }

        /// <inheritdoc/>
        public override void OnWillBeDestroyed()
        {
            ToolManager.activeToolChanged -= UpdateSections;
            base.OnWillBeDestroyed();
        }

        private VisualElement CreateSculptSection()
        {
            SculptSettings sculpt = BrushSession.instance.Sculpt;
            _sculpt = new VisualElement { style = { marginTop = 6 } };
            _sculpt.Add(new Label("Sculpt") { style = { unityFontStyleAndWeight = UnityEngine.FontStyle.Bold } });

            var direction = new EnumField("Push direction", sculpt.Direction) { tooltip = "Raise and Lower push along the averaged surface normal (also on walls) or world up." };
            direction.RegisterValueChangedCallback(e => Apply(_ => BrushSession.instance.Sculpt.Direction = (PushDirection)e.newValue));
            _sculpt.Add(direction);

            var blend = new Slider("Blend", 0f, 1f) { showInputField = true, value = sculpt.Blend, tooltip = "How softly added or removed terrain blends into the existing surface." };
            blend.RegisterValueChangedCallback(e => Apply(_ => BrushSession.instance.Sculpt.Blend = e.newValue));
            _sculpt.Add(blend);

            var preserve = new Toggle("Preserve volume") { value = sculpt.PreserveVolume, tooltip = "Smooth keeps the enclosed volume instead of shrinking bumps." };
            preserve.RegisterValueChangedCallback(e => Apply(_ => BrushSession.instance.Sculpt.PreserveVolume = e.newValue));
            _sculpt.Add(preserve);

            _timing = new Label { style = { opacity = 0.7f, whiteSpace = WhiteSpace.Normal } };
            _sculpt.Add(_timing);
            return _sculpt;
        }

        private void UpdateSections()
        {
            if (_sculpt != null)
            {
                bool sculpting = ToolManager.activeToolType != null && typeof(SculptTool).IsAssignableFrom(ToolManager.activeToolType);
                _sculpt.style.display = sculpting ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        private void Refresh()
        {
            if (_timing != null)
            {
                SculptTimings t = BrushSession.instance.Timings;
                _timing.text = t.StrokeDabs == 0 && t.LastOpMs == 0.0
                    ? "Dab timing appears after the first stroke."
                    : $"Last dab: op {t.LastOpMs:F1} ms, visible after {t.LastVisibleMs:F1} ms (stroke max {t.StrokeMaxVisibleMs:F1} ms), {t.LastBricksWritten} bricks";
            }

            BrushState state = BrushSession.instance.State;
            _size?.SetValueWithoutNotify(state.Size);
            _strength?.SetValueWithoutNotify(state.Strength);
            _invert?.SetValueWithoutNotify(state.Invert);
            if (_brush != null && state.Brush != null && _brush.value != state.Brush && _brush.choices.Contains(state.Brush))
            {
                _brush.SetValueWithoutNotify(state.Brush);
            }
        }

        private static void Apply(System.Action<BrushState> change)
        {
            change(BrushSession.instance.State);
            BrushSession.instance.NotifyChanged();
            SceneView.RepaintAll();
        }
    }
}
