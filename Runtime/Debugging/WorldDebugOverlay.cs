using LowPolyWorldbuilder.Streaming;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace LowPolyWorldbuilder.Debugging
{
    /// <summary>
    /// In-game debug overlay (RT-53, T-22): a top-down map of the chunks around the camera coloured by state, and the
    /// loaded counts, triangles per LOD, draw calls, memory, queue lengths and streaming time of a loaded world. Toggle it
    /// with <see cref="ToggleKey"/>. Works in Play Mode and in players.
    /// </summary>
    /// <remarks>
    /// A development tool: the text is drawn with IMGUI, which allocates a little per frame while shown. Hidden, it does
    /// nothing. Draw calls come from the "Draw Calls Count" profiler counter where available (editor, development
    /// players), else an estimate (renderers in use). No input package is needed (keys come from IMGUI events).
    /// </remarks>
    [AddComponentMenu("Low Poly Worldbuilder/World Debug Overlay")]
    public sealed class WorldDebugOverlay : MonoBehaviour
    {
        [SerializeField, Tooltip("World to show; empty uses the first World Bootstrap's world, else the first loaded world.")]
        private WorldBootstrap _bootstrap;
        [SerializeField, Tooltip("Key that shows and hides the overlay.")] private KeyCode _toggleKey = KeyCode.F3;
        [SerializeField] private bool _visible = true;
        [SerializeField, Range(1, 8), Tooltip("Screen pixels per chunk on the map.")] private int _mapScale = 3;
        [SerializeField, Tooltip("Map edge in chunks.")] private int _mapChunks = 65;

        private readonly WorldDebugStats _stats = new WorldDebugStats();
        private ChunkStateMap _map;
        private ProfilerRecorder _drawCalls;
        private GUIStyle _style;
        private string _text = "";
        private int _lastUpdateFrame = -100;

        /// <summary>Key that shows and hides the overlay (default F3).</summary>
        public KeyCode ToggleKey { get => _toggleKey; set => _toggleKey = value; }

        /// <summary>True while the overlay is shown.</summary>
        public bool Visible { get => _visible; set => _visible = value; }

        /// <summary>The statistics shown (refreshed a few times per second while visible).</summary>
        public WorldDebugStats Stats => _stats;

        /// <summary>The world shown right now, or null.</summary>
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

            _map = new ChunkStateMap(_mapChunks);
            _drawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
        }

        private void OnDisable()
        {
            _map?.Dispose();
            _map = null;
            _drawCalls.Dispose();
        }

        private void Update()
        {
            if (!_visible || Time.frameCount - _lastUpdateFrame < 10)
            {
                return;
            }

            _lastUpdateFrame = Time.frameCount;
            WorldInstance world = World;
            float3 center = Center(world);
            _map?.Update(world, center);
            _text = _stats.Gather(world) ? Format(world, _stats, _drawCalls.Valid ? (int)_drawCalls.LastValue : -1) : "No world loaded.";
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

            _style ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, richText = true, fontSize = 12, wordWrap = false };
            float mapSize = _map != null ? _map.Size * _mapScale : 0f;
            var rect = new Rect(Screen.width - 330f - mapSize, 10f, 320f, 300f);
            GUI.Box(rect, _text, _style);
            if (_map != null && _map.Texture != null)
            {
                GUI.DrawTexture(new Rect(Screen.width - mapSize - 6f, 10f, mapSize, mapSize), _map.Texture, ScaleMode.StretchToFill, false);
            }
        }

        private static float3 Center(WorldInstance world)
        {
            if (world != null && world.Interests.Count > 0)
            {
                return world.Interests[0].Position;
            }

            Camera cam = Camera.main;
            return cam != null ? (float3)cam.transform.position : float3.zero;
        }

        /// <summary>The overlay text for a world's statistics (also used by the editor's preview overlay).</summary>
        public static string Format(WorldInstance world, WorldDebugStats s, int drawCalls)
        {
            var sb = new System.Text.StringBuilder(512);
            sb.Append("<b>").Append(world.Name).Append("</b>  (").Append(world.Settings.ActivePreset).Append(")\n");
            Append(sb, "Terrain", s.Terrain);
            Append(sb, "Collision", s.Collision);
            if (world.FoliageLayer != null)
            {
                Append(sb, "Foliage", s.Foliage);
                sb.Append("Foliage instances ").Append(s.FoliageVisible).Append(" drawn / ").Append(s.FoliageResident).Append(" loaded, ")
                  .Append(s.FoliageDrawCommands).Append(" draws, shadows ").Append(s.FoliageShadowVisible).Append(", GPU ")
                  .Append((s.FoliageGpuBytes / 1048576f).ToString("0.0")).Append(" MB\n");
            }

            sb.Append("Triangles ").Append((s.Triangles / 1000f).ToString("0.0")).Append("k  (far ").Append((s.FarTriangles / 1000f).ToString("0.0")).Append("k)\n");
            sb.Append("  per LOD:");
            for (int lod = 0; lod < s.LodTriangles.Length; lod++)
            {
                if (s.LodChunks[lod] > 0)
                {
                    sb.Append(" L").Append(lod).Append(' ').Append(s.LodChunks[lod]).Append("c/").Append((s.LodTriangles[lod] / 1000f).ToString("0")).Append('k');
                }
            }

            sb.Append('\n');
            sb.Append("Draw calls ").Append(drawCalls >= 0 ? drawCalls.ToString() : "n/a").Append("  (terrain ~").Append(s.EstimatedDrawCalls).Append(", far ").Append(s.FarGroups).Append(")\n");
            sb.Append("Memory: meshes ").Append((s.MeshBytes / 1048576f).ToString("0.0")).Append(" MB, native ")
              .Append((s.NativeBytes / 1048576f).ToString("0.0")).Append(" MB, colliders ").Append(s.Colliders).Append('\n');
            sb.Append("Streaming ").Append(s.TickMilliseconds.ToString("0.00")).Append(" ms (budget ")
              .Append(world.Settings.Streaming.FrameBudgetMilliseconds.ToString("0.0")).Append(")");
            return sb.ToString();
        }

        private static void Append(System.Text.StringBuilder sb, string name, in LayerDebugCounts c)
        {
            sb.Append(name).Append(": ").Append(c.Active).Append(" active, ").Append(c.Ready).Append(" ready, ")
              .Append(c.Loading).Append(" loading, ").Append(c.Queued).Append(" queued");
            if (c.PendingRelease > 0)
            {
                sb.Append(", ").Append(c.PendingRelease).Append(" leaving");
            }

            sb.Append('\n');
        }
    }
}
