using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Wind;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Wind preview in the Scene view (T-27, WI-08): while on (and not in Play Mode), an editor-owned <see cref="WindSystem"/>
    /// animates every wind-capable material with the scene's <see cref="WorldWindZone"/> components and the global wind of
    /// the first <see cref="WorldAuthoring"/>'s settings. While off, wind-capable materials draw unmoved in Edit Mode.
    /// Toggle: <i>Tools > Low Poly Worldbuilder > Wind > Preview Wind in Scene View</i>.
    /// </summary>
    public sealed class WindPreview : ScriptableSingleton<WindPreview>
    {
        /// <summary>Menu path of the toggle.</summary>
        public const string MenuPath = "Tools/Low Poly Worldbuilder/Wind/Preview Wind in Scene View";

        private const string PrefKey = "LowPolyWorldbuilder.WindPreview";
        private const double ScanInterval = 0.5;

        private readonly List<IWindZoneSource> _found = new List<IWindZoneSource>();
        private WindSystem _system;
        private double _lastTime;
        private double _lastScan = double.NegativeInfinity;
        private bool _running;

        /// <summary>True while the preview is switched on (remembered across sessions).</summary>
        public bool Enabled
        {
            get => EditorPrefs.GetBool(PrefKey, false);
            set
            {
                EditorPrefs.SetBool(PrefKey, value);
                Refresh();
            }
        }

        /// <summary>The preview's wind (null while the preview does not run).</summary>
        public WindSystem System => _running ? _system : null;

        /// <summary>Starts or stops the preview to match <see cref="Enabled"/> and the play state.</summary>
        public void Refresh()
        {
            bool run = Enabled && !EditorApplication.isPlayingOrWillChangePlaymode;
            if (run == _running)
            {
                if (!run && !EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    // Back in Edit Mode: drop the wind a world left in the shader globals.
                    WindSystem.ClearShaderGlobals();
                }

                return;
            }

            _running = run;
            if (run)
            {
                _system ??= new WindSystem();
                _lastTime = EditorApplication.timeSinceStartup;
                _lastScan = double.NegativeInfinity;
                EditorApplication.update += Step;
            }
            else
            {
                EditorApplication.update -= Step;
                if (!EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    WindSystem.ClearShaderGlobals();
                }

                SceneView.RepaintAll();
            }
        }

        private void Step()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - _lastScan >= ScanInterval)
            {
                _lastScan = now;
                Scan();
            }

            _system.Tick((float)math.min(now - _lastTime, 0.1));
            _lastTime = now;
            _system.Upload();
            SceneView.RepaintAll();
        }

        private void Scan()
        {
            _found.Clear();
            foreach (WorldWindZone zone in Object.FindObjectsByType<WorldWindZone>(FindObjectsInactive.Exclude))
            {
                _found.Add(zone);
                _system.AddZone(zone);
            }

            for (int i = _system.Sources.Count - 1; i >= 0; i--)
            {
                IWindZoneSource source = _system.Sources[i];
                if (!_found.Contains(source))
                {
                    _system.RemoveZone(source);
                }
            }

            WindSettings wind = WindSettings.Default;
            foreach (WorldAuthoring authoring in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Exclude))
            {
                WorldSettings settings = authoring.Asset != null ? authoring.Asset.SettingsOverride : null;
                if (settings != null)
                {
                    wind = settings.Values.Wind;
                    break;
                }
            }

            if (wind.Equals(WindSettings.Default))
            {
                WorldSettings project = WorldSettings.LoadProjectSettings();
                if (project != null)
                {
                    wind = project.Values.Wind;
                }
            }

            float angle = math.radians(wind.Direction);
            _system.Global = new WindParameters
            {
                Direction = new float3(math.sin(angle), 0f, math.cos(angle)), Strength = wind.Strength, Speed = wind.Speed, Turbulence = wind.Turbulence,
                Gust = wind.Gust, GustFrequency = wind.GustFrequency, NoiseScale = wind.NoiseScale,
            };
            _system.Quality = wind.Quality == WindQuality.Off ? WindQuality.High : wind.Quality;
            _system.SimplifyDistance = wind.SimplifyDistance;
            _system.ZoneLimit = wind.ZoneLimit;
        }

        private void OnDisable()
        {
            EditorApplication.update -= Step;
            _running = false;
            _system?.Dispose();
            _system = null;
        }

        [InitializeOnLoadMethod]
        private static void Hook()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredEditMode || state == PlayModeStateChange.ExitingEditMode)
                {
                    instance.Refresh();
                }
            };
            EditorApplication.delayCall += () => instance.Refresh();
        }

        [MenuItem(MenuPath, false, 90)]
        private static void Toggle() => instance.Enabled = !instance.Enabled;

        [MenuItem(MenuPath, true)]
        private static bool Validate()
        {
            Menu.SetChecked(MenuPath, instance.Enabled);
            return true;
        }
    }
}
