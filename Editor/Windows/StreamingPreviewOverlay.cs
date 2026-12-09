using LowPolyWorldbuilder.Debugging;
using LowPolyWorldbuilder.Editor.Core;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>
    /// Scene view overlay for the Streaming Preview (UX-05, T-22) and the debug view of loaded worlds (RT-53, CH-06):
    /// start or stop the preview of a world around the Scene camera or a transform, set the editor view distance, and see
    /// a map of the chunks coloured by state with loaded counts, triangles, draw calls, memory and queue lengths. In Play
    /// Mode it shows the first loaded world.
    /// </summary>
    [Overlay(typeof(SceneView), Id, "LPW Streaming Preview")]
    public sealed class StreamingPreviewOverlay : Overlay
    {
        /// <summary>Overlay id.</summary>
        public const string Id = "lpw-streaming-preview";

        private ObjectField _world;
        private ObjectField _target;
        private Button _toggle;
        private Image _mapImage;
        private Label _stats;
        private ChunkStateMap _map;
        private readonly WorldDebugStats _gathered = new WorldDebugStats();
        private IVisualElementScheduledItem _refresh;

        /// <summary>Shows the overlay in the last active Scene view.</summary>
        [MenuItem("Window/Low Poly Worldbuilder/Streaming Preview", priority = 2002)]
        public static void Show()
        {
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null && view.TryGetOverlay(Id, out Overlay overlay))
            {
                overlay.displayed = true;
                overlay.collapsed = false;
            }
        }

        /// <inheritdoc/>
        public override VisualElement CreatePanelContent()
        {
            var root = new VisualElement { style = { width = 330 } };
            _world = new ObjectField("World") { objectType = typeof(WorldAsset), allowSceneObjects = false, value = DefaultWorld() };
            _target = new ObjectField("Follow") { objectType = typeof(Transform), allowSceneObjects = true, tooltip = "Stream around this transform; empty follows the Scene camera." };
            _target.RegisterValueChangedCallback(e => StreamingPreview.instance.Target = e.newValue as Transform);
            var distance = new Slider("View distance", 0.1f, 2f) { value = WorldEditorSettings.instance.PreviewViewDistanceScale, showInputField = true,
                tooltip = "Scales the world's view radius, LOD distances and far distance in the preview." };
            distance.RegisterValueChangedCallback(e =>
            {
                WorldEditorSettings.instance.PreviewViewDistanceScale = e.newValue;
                StreamingPreview.instance.ApplyViewDistance();
            });
            _toggle = new Button(Toggle);
            _mapImage = new Image { scaleMode = ScaleMode.StretchToFill, style = { width = 195, height = 195, alignSelf = Align.Center, marginTop = 4 } };
            _stats = new Label { style = { whiteSpace = WhiteSpace.Normal, fontSize = 11, marginTop = 4 } };
            root.Add(_world);
            root.Add(_target);
            root.Add(distance);
            root.Add(_toggle);
            root.Add(_mapImage);
            root.Add(_stats);
            _map = new ChunkStateMap(65);
            _mapImage.image = _map.Texture;
            _refresh = root.schedule.Execute(Refresh).Every(250);
            Refresh();
            return root;
        }

        /// <inheritdoc/>
        public override void OnWillBeDestroyed()
        {
            _refresh?.Pause();
            _map?.Dispose();
            _map = null;
            base.OnWillBeDestroyed();
        }

        private void Toggle()
        {
            StreamingPreview preview = StreamingPreview.instance;
            if (preview.IsRunning)
            {
                preview.StopPreview();
            }
            else if (_world.value is WorldAsset asset)
            {
                preview.StartPreview(asset, _target.value as Transform);
            }

            Refresh();
        }

        private void Refresh()
        {
            if (_toggle == null)
            {
                return;
            }

            StreamingPreview preview = StreamingPreview.instance;
            _toggle.text = preview.IsRunning ? "Stop Preview" : "Start Preview";
            _toggle.SetEnabled(!Application.isPlaying);
            WorldInstance world = preview.IsRunning ? preview.World : (Application.isPlaying && WorldManager.Instances.Count > 0 ? WorldManager.Instances[0] : null);
            if (world == null || !_gathered.Gather(world))
            {
                _stats.text = Application.isPlaying ? "No world loaded." : "Preview stopped. Start it to stream the baked world around the Scene camera.";
                _map?.Update(null, float3.zero);
                return;
            }

            float3 center = world.Interests.Count > 0 ? world.Interests[0].Position : float3.zero;
            _map?.Update(world, center);
            _stats.text = WorldDebugOverlay.Format(world, _gathered, -1).Replace("<b>", "").Replace("</b>", "");
        }

        private static WorldAsset DefaultWorld()
        {
            foreach (WorldAuthoring a in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Exclude))
            {
                if (a.Asset != null)
                {
                    return a.Asset;
                }
            }

            return null;
        }
    }
}
