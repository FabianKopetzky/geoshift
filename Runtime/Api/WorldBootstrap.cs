using System;
using System.Threading;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// Zero-code world loading (T-17): loads the baked world when the component starts, streams it around a transform
    /// (the main camera by default) and unloads it when the component is destroyed.
    /// </summary>
    [AddComponentMenu("Low Poly Worldbuilder/World Bootstrap")]
    public sealed class WorldBootstrap : MonoBehaviour
    {
        [SerializeField] private WorldAsset _world;
        [SerializeField, Tooltip("Streams around this transform; empty uses the main camera.")] private Transform _interest;
        [SerializeField, Min(0f), Tooltip("Metres around the interest that must be loaded before the world counts as loaded.")]
        private float _readyRadius = 128f;
        [SerializeField] private WorldContainerMode _container = WorldContainerMode.AdditiveScene;
        [SerializeField, Tooltip("Runtime settings (radii, LOD, far distance, presets); empty uses the world's, else the project's (Project Settings > Low Poly Worldbuilder).")]
        private WorldSettings _settings;
        [SerializeField, Tooltip("Restores settings saved with WorldSettingsPrefs under this PlayerPrefs key (empty: none).")]
        private string _playerPrefsKey = "";
        [SerializeField, Tooltip("What must be loaded around the interest before the world counts as loaded.")]
        private ReadyFlags _readyFlags = ReadyFlags.All;
        [SerializeField, LayerField, Tooltip("GameObject layer of the terrain colliders.")] private int _collisionLayer;
        [SerializeField, TagField, Tooltip("Tag of the terrain colliders.")] private string _collisionTag = "Untagged";
        [SerializeField, Range(0, 2), Tooltip("Terrain LOD the colliders are built from (0 matches the visible surface).")] private int _collisionLod;

        private CancellationTokenSource _cancel;

        /// <summary>The world to load.</summary>
        public WorldAsset World { get => _world; set => _world = value; }

        /// <summary>Settings asset overriding the world's and the project's (null: none). Read when loading starts.</summary>
        public WorldSettings Settings { get => _settings; set => _settings = value; }

        /// <summary>PlayerPrefs key to restore saved settings from (empty: none). Read when loading starts.</summary>
        public string PlayerPrefsKey { get => _playerPrefsKey; set => _playerPrefsKey = value; }

        /// <summary>The transform streamed around (null: the main camera at start).</summary>
        public Transform Interest { get => _interest; set => _interest = value; }

        /// <summary>The loaded world, or null while loading or after a failure.</summary>
        public WorldInstance Instance { get; private set; }

        /// <summary>Load progress from 0 to 1.</summary>
        public float Progress { get; private set; }

        /// <summary>True once the area around the interest is loaded.</summary>
        public bool IsReady => Instance != null;

        /// <summary>Raised when the world finished loading.</summary>
        public event Action<WorldInstance> Loaded;

        private async void Start()
        {
            if (_world == null)
            {
                Debug.LogWarning("World Bootstrap has no world asset.", this);
                return;
            }

            Transform interest = _interest != null ? _interest : (Camera.main != null ? Camera.main.transform : transform);
            _cancel = new CancellationTokenSource();
            var options = new WorldLoadOptions
            {
                InterestTransform = interest,
                ReadyRadius = _readyRadius,
                ContainerMode = _container,
                SettingsAsset = _settings,
                PlayerPrefsKey = _playerPrefsKey,
                ReadyFlags = _readyFlags,
                CollisionLayer = _collisionLayer,
                CollisionTag = _collisionTag,
                CollisionLod = _collisionLod,
                Progress = new Progress<float>(p => Progress = p),
            };

            try
            {
                Instance = await WorldManager.LoadAsync(_world, options, _cancel.Token);
                Progress = 1f;
                Loaded?.Invoke(Instance);
            }
            catch (OperationCanceledException)
            {
                // Destroyed while loading.
            }
            catch (Exception e)
            {
                Debug.LogException(e, this);
            }
        }

        private void OnDestroy()
        {
            _cancel?.Cancel();
            _cancel?.Dispose();
            _cancel = null;
            WorldManager.Unload(Instance);
            Instance = null;
        }
    }
}
