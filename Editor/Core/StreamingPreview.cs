using System;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Streaming Preview (UX-05, T-22): in Edit Mode, loads a world's bake through the runtime path (the same
    /// <see cref="WorldInstance"/>, streamer, LODs, collision and distant terrain as a player) and streams it around the
    /// Scene view camera or a chosen transform. The authoring view of that world is hidden meanwhile. Nothing it creates
    /// is saved with the scene.
    /// </summary>
    /// <remarks>
    /// Starting it bakes changed chunks first. It stops before Play Mode, script reloads and when the scene closes. The view
    /// distance is the world's settings times <see cref="WorldEditorSettings.PreviewViewDistanceScale"/>.
    /// </remarks>
    public sealed class StreamingPreview : ScriptableSingleton<StreamingPreview>
    {
        [NonSerialized] private WorldInstance _world;
        [NonSerialized] private PointInterestSource _source;
        [NonSerialized] private Transform _target;
        [NonSerialized] private int _repaintVersion = -1;

        /// <summary>True while a preview runs.</summary>
        public bool IsRunning => _world != null && !_world.IsDisposed;

        /// <summary>The previewed world instance, or null.</summary>
        public WorldInstance World => IsRunning ? _world : null;

        /// <summary>The previewed world asset, or null.</summary>
        public WorldAsset Asset => IsRunning ? _world.Asset : null;

        /// <summary>Transform streamed around; null follows the Scene view camera.</summary>
        public Transform Target { get => _target; set => _target = value; }

        /// <summary>Raised when a preview starts or stops.</summary>
        public event Action Changed;

        /// <summary>True if <paramref name="asset"/> is being previewed (its authoring view is hidden).</summary>
        public static bool IsPreviewing(WorldAsset asset) => asset != null && instance.IsRunning && instance._world.Asset == asset;

        /// <summary>
        /// Starts previewing <paramref name="asset"/> (stopping a running preview). Bakes changed chunks first, with a
        /// cancellable progress bar unless <paramref name="showProgress"/> is false. Returns false if cancelled or unavailable.
        /// </summary>
        public bool StartPreview(WorldAsset asset, Transform target = null, bool showProgress = true)
        {
            StopPreview();
            if (asset == null || Application.isPlaying)
            {
                return false;
            }

            if (!WorldPlayModeBridge.BakeChanged(new[] { asset }, showProgress, out _))
            {
                return false;
            }

            ChunkArchive archive = ChunkArchive.Open(ArchivePaths.EditorArchive(asset.Guid));
            _target = target;
            float3 position = ViewerPosition(out _);
            var options = new WorldLoadOptions
            {
                InitialPosition = position,
                ContainerMode = WorldContainerMode.ActiveScene,
                HideFlags = HideFlags.DontSave,
                Prewarm = false,
            };

            _world = new WorldInstance(asset, archive, options);
            _world.Runner.enabled = false;
            WorldRuntimeSettings settings = _world.Settings;
            settings.Values.ViewDistanceScale *= WorldEditorSettings.instance.PreviewViewDistanceScale;
            settings.Values.Lod.CrossFadeSeconds = 0f; // editor time does not advance like Play Mode time
            settings.CaptureDefaults();
            settings.NotifyChanged();
            _source = _world.AddInterest(position);
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            Changed?.Invoke();
            SceneView.RepaintAll();
            return true;
        }

        /// <summary>Stops the preview and removes everything it created.</summary>
        public void StopPreview()
        {
            EditorApplication.update -= Tick;
            if (_world != null)
            {
                _world.Dispose();
                _world = null;
                _source = null;
                Changed?.Invoke();
                SceneView.RepaintAll();
            }
        }

        /// <summary>Applies <see cref="WorldEditorSettings.PreviewViewDistanceScale"/> to a running preview.</summary>
        public void ApplyViewDistance()
        {
            if (!IsRunning)
            {
                return;
            }

            WorldSettings source = _world.Settings.Source;
            float baseScale = source != null && source.Values != null ? source.Values.ViewDistanceScale : 1f;
            _world.Settings.ViewDistanceScale = baseScale * WorldEditorSettings.instance.PreviewViewDistanceScale;
        }

        /// <summary>Advances the preview by one step (called every editor update while it runs).</summary>
        public void Tick()
        {
            if (!IsRunning)
            {
                EditorApplication.update -= Tick;
                return;
            }

            _source.Position = ViewerPosition(out float3 forward);
            _source.Forward = forward;
            _world.Tick();
            int version = _world.Streamer.StateVersion;
            if (version != _repaintVersion || _world.Streamer.CountInState(_world.TerrainLayerIndex, ChunkState.Loading) > 0)
            {
                _repaintVersion = version;
                SceneView.RepaintAll();
            }
        }

        private float3 ViewerPosition(out float3 forward)
        {
            if (_target != null)
            {
                forward = _target.forward;
                return _target.position;
            }

            SceneView view = SceneView.lastActiveSceneView;
            if (view != null && view.camera != null)
            {
                forward = view.camera.transform.forward;
                return view.camera.transform.position;
            }

            forward = new float3(0f, 0f, 1f);
            return float3.zero;
        }

        [InitializeOnLoadMethod]
        private static void Hook()
        {
            AssemblyReloadEvents.beforeAssemblyReload += () => instance.StopPreview();
            EditorApplication.playModeStateChanged += change =>
            {
                if (change == PlayModeStateChange.ExitingEditMode)
                {
                    instance.StopPreview();
                }
            };
            EditorSceneManager.sceneClosing += (scene, removing) =>
            {
                if (instance.IsRunning && instance._world.Root != null && instance._world.Root.scene == scene)
                {
                    instance.StopPreview();
                }
            };
            EditorApplication.quitting += () => instance.StopPreview();
        }

        private void OnDisable() => StopPreview();
    }
}
