using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Brushes;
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

            // Shortcuts change the state outside the overlay: pull it back regularly.
            root.schedule.Execute(Refresh).Every(150);
            return root;
        }

        private void Refresh()
        {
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
