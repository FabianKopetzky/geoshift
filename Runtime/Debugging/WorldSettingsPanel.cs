using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using UnityEngine;

namespace LowPolyWorldbuilder.Debugging
{
    /// <summary>
    /// Drop-in runtime panel for a loaded world's settings (T-21): quality preset buttons, view distance scale, terrain
    /// and collision radii, far distance and frame budget, with save, load and reset through PlayerPrefs. Changes go to
    /// <c>world.Settings</c> and apply at once. Toggle it with <see cref="ToggleKey"/>.
    /// </summary>
    /// <remarks>
    /// A development tool, not a game options menu: it draws with IMGUI, which allocates a little per frame while it is
    /// shown. Hidden, it draws nothing. It needs no input package (keys are read from IMGUI events).
    /// </remarks>
    [AddComponentMenu("Low Poly Worldbuilder/World Settings Panel")]
    public sealed class WorldSettingsPanel : MonoBehaviour
    {
        [SerializeField, Tooltip("World to edit; empty uses the first World Bootstrap's world, else the first loaded world.")]
        private WorldBootstrap _bootstrap;
        [SerializeField, Tooltip("Key that shows and hides the panel.")] private KeyCode _toggleKey = KeyCode.F2;
        [SerializeField] private bool _visible = true;
        [SerializeField] private Rect _area = new Rect(10f, 10f, 300f, 540f);
        [SerializeField, Tooltip("PlayerPrefs key for Save and Load.")] private string _playerPrefsKey = WorldSettingsPrefs.DefaultKey;

        private GUIStyle _label;

        /// <summary>Key that shows and hides the panel (default F2).</summary>
        public KeyCode ToggleKey { get => _toggleKey; set => _toggleKey = value; }

        /// <summary>True while the panel is shown.</summary>
        public bool Visible { get => _visible; set => _visible = value; }

        /// <summary>The world the panel edits right now, or null.</summary>
        public WorldInstance World
        {
            get
            {
                if (_bootstrap != null && _bootstrap.Instance != null)
                {
                    return _bootstrap.Instance;
                }

                return WorldManager.Instances.Count > 0 ? WorldManager.Instances[0] : null;
            }
        }

        private void OnEnable()
        {
            if (_bootstrap == null)
            {
                _bootstrap = FindAnyObjectByType<WorldBootstrap>();
            }
        }

        private void OnGUI()
        {
            Event e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode == _toggleKey)
            {
                _visible = !_visible;
                e.Use();
            }

            if (!_visible)
            {
                return;
            }

            WorldInstance world = World;
            GUILayout.BeginArea(_area, GUI.skin.box);
            _label ??= new GUIStyle(GUI.skin.label) { richText = true };
            GUILayout.Label("<b>World Settings</b>  (" + _toggleKey + " hides)", _label);
            if (world == null || world.IsDisposed)
            {
                GUILayout.Label("No world loaded.");
                GUILayout.EndArea();
                return;
            }

            WorldRuntimeSettings s = world.Settings;
            GUILayout.Label("Preset: " + s.ActivePreset);
            GUILayout.BeginHorizontal();
            for (int i = 0; i < s.Presets.Count; i++)
            {
                if (GUILayout.Button(s.Presets[i].name))
                {
                    s.ApplyPreset(s.Presets[i]);
                }
            }

            GUILayout.EndHorizontal();

            WorldSettingsValues v = s.Values;
            bool changed = false;
            changed |= Slider("View distance scale", ref v.ViewDistanceScale, 0.25f, 2f, "0.00");
            changed |= Slider("Terrain radius (m)", ref v.Radii.TerrainVisual, 100f, 4000f, "0");
            changed |= Slider("Collision radius (m)", ref v.Radii.TerrainCollision, 0f, 500f, "0");
            changed |= Slider("Far distance (m)", ref v.FarDistance, 0f, 8000f, "0");
            changed |= Slider("LOD bias", ref v.Lod.Bias, 0.25f, 3f, "0.00");
            changed |= Slider("Frame budget (ms)", ref v.Streaming.FrameBudgetMilliseconds, 0.5f, 8f, "0.0");
            float loads = v.Streaming.MaxConcurrentLoads;
            if (Slider("Concurrent loads", ref loads, 1f, 32f, "0"))
            {
                v.Streaming.MaxConcurrentLoads = Mathf.RoundToInt(loads);
                changed = true;
            }

            if (GUILayout.Button("Wind quality: " + v.Wind.Quality))
            {
                v.Wind.Quality = (WindQuality)(((int)v.Wind.Quality + 1) % 4);
                changed = true;
            }

            changed |= Slider("Wind strength", ref v.Wind.Strength, 0f, 4f, "0.00");
            changed |= Slider("Wind direction (deg)", ref v.Wind.Direction, 0f, 360f, "0");

            if (changed)
            {
                s.NotifyChanged();
            }

            if (world.Streamer != null)
            {
                int layer = world.TerrainLayerIndex;
                GUILayout.Label("Terrain chunks: " + world.Streamer.CountInState(layer, ChunkState.Active) + " active, " +
                                world.Streamer.CountInState(layer, ChunkState.Loading) + " loading");
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Save"))
            {
                WorldSettingsPrefs.Save(s, _playerPrefsKey);
            }

            GUI.enabled = WorldSettingsPrefs.Has(_playerPrefsKey);
            if (GUILayout.Button("Load"))
            {
                WorldSettingsPrefs.Load(s, _playerPrefsKey);
            }

            GUI.enabled = true;
            if (GUILayout.Button("Reset"))
            {
                s.ResetToDefaults();
            }

            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private static bool Slider(string label, ref float value, float min, float max, string format)
        {
            GUILayout.Label(label + ": " + value.ToString(format));
            float next = GUILayout.HorizontalSlider(value, min, max);
            if (Mathf.Approximately(next, value))
            {
                return false;
            }

            value = next;
            return true;
        }
    }
}
