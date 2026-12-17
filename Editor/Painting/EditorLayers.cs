using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Tools;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// A layer of the editor view that can be hidden to keep painting readable (T-15, MP-22). Implementations with a
    /// parameterless constructor are found automatically by <see cref="EditorLayerRegistry"/>; others call
    /// <see cref="EditorLayerRegistry.Register"/>. Terrain registers now; foliage, objects and zones in their tickets.
    /// </summary>
    public interface IEditorLayerToggle
    {
        /// <summary>Stable identifier (stored with the hidden state).</summary>
        string Id { get; }

        /// <summary>Name shown in the View overlay.</summary>
        string DisplayName { get; }

        /// <summary>Sort order in the overlay (smaller first).</summary>
        int Order { get; }

        /// <summary>True if the <i>Interior Only</i> preset hides this layer.</summary>
        bool HiddenByInteriorPreset { get; }

        /// <summary>Shows or hides the layer. Called often (every editor update); must be cheap when nothing changes.</summary>
        void Apply(bool visible);
    }

    /// <summary>
    /// Registry of <see cref="IEditorLayerToggle"/>s and their visibility (editor session state). Applies the state every
    /// editor update, so layers created later (a reopened world) follow it; in Play mode every layer is shown.
    /// </summary>
    public sealed class EditorLayerRegistry : ScriptableSingleton<EditorLayerRegistry>
    {
        [SerializeField] private List<string> _hidden = new List<string>();
        [NonSerialized] private List<IEditorLayerToggle> _layers;
        [NonSerialized] private bool _subscribed;

        /// <summary>Raised when a layer's visibility changes.</summary>
        public event Action Changed;

        /// <summary>The registered layers, sorted by <see cref="IEditorLayerToggle.Order"/>.</summary>
        public IReadOnlyList<IEditorLayerToggle> Layers
        {
            get
            {
                EnsureLayers();
                return _layers;
            }
        }

        /// <summary>True if any layer is hidden.</summary>
        public bool AnyHidden => _hidden.Count > 0;

        /// <summary>Adds a layer (ignored if one with the same id exists).</summary>
        public void Register(IEditorLayerToggle layer)
        {
            if (layer == null)
            {
                throw new ArgumentNullException(nameof(layer));
            }

            EnsureLayers();
            if (Find(layer.Id) != null)
            {
                return;
            }

            _layers.Add(layer);
            _layers.Sort((a, b) => a.Order.CompareTo(b.Order));
            layer.Apply(IsVisible(layer.Id) || EditorApplication.isPlayingOrWillChangePlaymode);
            Changed?.Invoke();
        }

        /// <summary>Removes a layer (shown first). Returns false if no layer has the id.</summary>
        public bool Unregister(string id)
        {
            IEditorLayerToggle layer = Find(id);
            if (layer == null)
            {
                return false;
            }

            layer.Apply(true);
            _hidden.Remove(id);
            _layers.Remove(layer);
            Changed?.Invoke();
            return true;
        }

        /// <summary>The layer with an id, or null.</summary>
        public IEditorLayerToggle Find(string id)
        {
            EnsureLayers();
            foreach (IEditorLayerToggle layer in _layers)
            {
                if (layer.Id == id)
                {
                    return layer;
                }
            }

            return null;
        }

        /// <summary>True unless the layer was hidden.</summary>
        public bool IsVisible(string id) => !_hidden.Contains(id);

        /// <summary>Shows or hides a layer.</summary>
        public void SetVisible(string id, bool visible)
        {
            bool changed = visible ? _hidden.Remove(id) : !_hidden.Contains(id);
            if (!visible && changed)
            {
                _hidden.Add(id);
            }

            if (!changed)
            {
                return;
            }

            Find(id)?.Apply(visible);
            SceneView.RepaintAll();
            Changed?.Invoke();
        }

        /// <summary>Shows every layer.</summary>
        public void ShowAll()
        {
            foreach (IEditorLayerToggle layer in Layers)
            {
                SetVisible(layer.Id, true);
            }

            _hidden.Clear();
        }

        /// <summary>Hides the layers of the <i>Interior Only</i> preset and shows the others.</summary>
        public void ApplyInteriorPreset()
        {
            foreach (IEditorLayerToggle layer in Layers)
            {
                SetVisible(layer.Id, !layer.HiddenByInteriorPreset);
            }
        }

        /// <summary>Applies the stored state to every layer (all visible in Play mode).</summary>
        public void ApplyAll()
        {
            bool playing = EditorApplication.isPlayingOrWillChangePlaymode;
            foreach (IEditorLayerToggle layer in Layers)
            {
                layer.Apply(playing || IsVisible(layer.Id));
            }
        }

        private void OnEnable()
        {
            if (!_subscribed)
            {
                _subscribed = true;
                EditorApplication.update += ApplyAll;
            }
        }

        private void OnDisable()
        {
            EditorApplication.update -= ApplyAll;
            _subscribed = false;
        }

        private void EnsureLayers()
        {
            if (_layers != null)
            {
                return;
            }

            _layers = new List<IEditorLayerToggle>();
            foreach (Type type in TypeCache.GetTypesDerivedFrom<IEditorLayerToggle>())
            {
                if (type.IsAbstract || type.IsInterface || type.GetConstructor(Type.EmptyTypes) == null)
                {
                    continue;
                }

                _layers.Add((IEditorLayerToggle)Activator.CreateInstance(type));
            }

            _layers.Sort((a, b) => a.Order.CompareTo(b.Order));
        }
    }

    /// <summary>The terrain of the open world (hides the section renderers; meshes are kept).</summary>
    public sealed class TerrainLayerToggle : IEditorLayerToggle
    {
        /// <summary>Layer id.</summary>
        public const string LayerId = "lpw.terrain";

        /// <inheritdoc/>
        public string Id => LayerId;

        /// <inheritdoc/>
        public string DisplayName => "Terrain";

        /// <inheritdoc/>
        public int Order => 0;

        /// <inheritdoc/>
        public bool HiddenByInteriorPreset => false;

        /// <inheritdoc/>
        public void Apply(bool visible)
        {
            AuthoringContext context = WorldTool.FindContext();
            if (context != null)
            {
                // While the Streaming Preview shows this world's bake, the authoring view stays hidden (T-22).
                context.MeshView.Visible = visible && !Core.StreamingPreview.IsPreviewing(context.Asset);
            }
        }
    }

    /// <summary>The terrain tint (hidden: materials are shown untinted, global <c>_LPW_HideTint</c>).</summary>
    public sealed class TerrainTintLayerToggle : IEditorLayerToggle
    {
        /// <summary>Layer id.</summary>
        public const string LayerId = "lpw.terrain.tint";

        private static readonly int HideTintId = Shader.PropertyToID("_LPW_HideTint");

        /// <inheritdoc/>
        public string Id => LayerId;

        /// <inheritdoc/>
        public string DisplayName => "Terrain Tint";

        /// <inheritdoc/>
        public int Order => 1;

        /// <inheritdoc/>
        public bool HiddenByInteriorPreset => true;

        /// <inheritdoc/>
        public void Apply(bool visible) => Shader.SetGlobalFloat(HideTintId, visible ? 0f : 1f);
    }

    /// <summary>The painted foliage of the open worlds (editor only; the foliage data is untouched).</summary>
    public sealed class FoliageLayerToggle : IEditorLayerToggle
    {
        /// <summary>Layer id.</summary>
        public const string LayerId = "lpw.foliage";

        /// <inheritdoc/>
        public string Id => LayerId;

        /// <inheritdoc/>
        public string DisplayName => "Foliage";

        /// <inheritdoc/>
        public int Order => 10;

        /// <inheritdoc/>
        public bool HiddenByInteriorPreset => true;

        /// <inheritdoc/>
        public void Apply(bool visible)
        {
            AuthoringContext context = WorldTool.FindContext();
            if (context != null)
            {
                Core.EditorWorldHost.FoliageViewOf(context).LayerVisible = visible;
            }
        }
    }

    /// <summary>One-click isolation presets (MP-22).</summary>
    public static class IsolationPresets
    {
        /// <summary>
        /// <i>Interior Only</i>: turns the cutaway on (a box around <paramref name="pivot"/> if it was off) and hides the
        /// layers that clutter interiors (the terrain tint now; foliage, objects and zones once they exist).
        /// </summary>
        public static void InteriorOnly(Vector3 pivot)
        {
            SectionViewController section = SectionViewController.instance;
            if (section.Mode == SectionMode.Off)
            {
                section.FrameBox(pivot, SectionViewController.DefaultBoxSize);
                section.Mode = SectionMode.Box;
            }

            EditorLayerRegistry.instance.ApplyInteriorPreset();
        }

        /// <summary><i>Show All</i>: every layer visible, cutaway and x-ray off.</summary>
        public static void ShowAll()
        {
            EditorLayerRegistry.instance.ShowAll();
            SectionViewController section = SectionViewController.instance;
            section.Mode = SectionMode.Off;
            section.XRay = false;
        }
    }
}
