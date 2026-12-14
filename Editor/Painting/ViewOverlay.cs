using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Tools;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// Scene view overlay for looking into caves (T-15): cutaway mode, flip, edit and frame; x-ray; layer toggles and the
    /// isolation presets. Shown while a Low Poly Worldbuilder tool is active or any of these views is on.
    /// </summary>
    [Overlay(typeof(SceneView), OverlayId, "LPW View", true)]
    public sealed class ViewOverlay : Overlay, ITransientOverlay
    {
        /// <summary>Overlay identifier.</summary>
        public const string OverlayId = "lpw-view-overlay";

        private EnumField _mode;
        private Toggle _xray;
        private VisualElement _layers;
        private readonly List<(string Id, Toggle Toggle)> _layerToggles = new List<(string, Toggle)>();

        /// <inheritdoc/>
        public bool visible
        {
            get
            {
                if (Windows.WorldWindow.IsOpen)
                {
                    return false; // the World window hosts the view settings (T-42)
                }

                System.Type active = ToolManager.activeToolType;
                if (active != null && (typeof(WorldTool).IsAssignableFrom(active) || active == typeof(SectionViewTool)))
                {
                    return true;
                }

                SectionViewController section = SectionViewController.instance;
                return section.Mode != SectionMode.Off || section.XRay || EditorLayerRegistry.instance.AnyHidden;
            }
        }

        /// <inheritdoc/>
        public override VisualElement CreatePanelContent()
        {
            SectionViewController section = SectionViewController.instance;
            var root = new VisualElement { style = { minWidth = 230 } };

            _mode = new EnumField("Cutaway", section.Mode) { tooltip = "Clip the terrain in the scene view with a plane or a section box (editor only)." };
            _mode.RegisterValueChangedCallback(e =>
            {
                SectionViewController s = SectionViewController.instance;
                if ((SectionMode)e.newValue != SectionMode.Off && s.Mode == SectionMode.Off && SceneView.lastActiveSceneView != null &&
                    s.BoxCenter == Vector3.zero && s.PlanePosition == Vector3.zero)
                {
                    s.FrameBox(SceneView.lastActiveSceneView.pivot, s.BoxSize);
                }

                s.Mode = (SectionMode)e.newValue;
            });
            root.Add(_mode);

            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            row.Add(new Button(() => SectionViewController.instance.Flip()) { text = "Flip", tooltip = "Swap the removed side (F in Edit Cutaway)." });
            row.Add(new Button(SectionViewTool.Select) { text = "Edit", tooltip = "Move the plane or box with handles." });
            row.Add(new Button(Frame) { text = "Frame", tooltip = "Centre the plane and box on the scene view pivot." });
            root.Add(row);

            _xray = new Toggle("X-ray") { value = section.XRay, tooltip = "Draw the terrain see-through with interior surfaces; paint reaches all surfaces." };
            _xray.RegisterValueChangedCallback(e => SectionViewController.instance.XRay = e.newValue);
            root.Add(_xray);

            root.Add(new Label("Layers") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 4 } });
            _layers = new VisualElement();
            root.Add(_layers);
            BuildLayers();

            var presets = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 2 } };
            presets.Add(new Button(() => IsolationPresets.InteriorOnly(Pivot())) { text = "Interior Only", tooltip = "Cutaway box on, tint and clutter hidden." });
            presets.Add(new Button(IsolationPresets.ShowAll) { text = "Show All", tooltip = "Everything visible, cutaway and x-ray off." });
            root.Add(presets);

            root.schedule.Execute(Refresh).Every(200);
            return root;
        }

        private static Vector3 Pivot() => SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.pivot : Vector3.zero;

        private static void Frame()
        {
            SectionViewController s = SectionViewController.instance;
            s.FrameBox(Pivot(), s.BoxSize);
        }

        private void BuildLayers()
        {
            _layers.Clear();
            _layerToggles.Clear();
            foreach (IEditorLayerToggle layer in EditorLayerRegistry.instance.Layers)
            {
                string id = layer.Id;
                var toggle = new Toggle(layer.DisplayName) { value = EditorLayerRegistry.instance.IsVisible(id) };
                toggle.RegisterValueChangedCallback(e => EditorLayerRegistry.instance.SetVisible(id, e.newValue));
                _layers.Add(toggle);
                _layerToggles.Add((id, toggle));
            }
        }

        private void Refresh()
        {
            SectionViewController section = SectionViewController.instance;
            _mode?.SetValueWithoutNotify(section.Mode);
            _xray?.SetValueWithoutNotify(section.XRay);
            if (_layerToggles.Count != EditorLayerRegistry.instance.Layers.Count)
            {
                BuildLayers();
            }

            foreach ((string id, Toggle toggle) in _layerToggles)
            {
                toggle.SetValueWithoutNotify(EditorLayerRegistry.instance.IsVisible(id));
            }
        }
    }
}
