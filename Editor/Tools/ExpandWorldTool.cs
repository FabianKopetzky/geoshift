using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Shared part of the world extent tools (X-1): ghost tiles around the extent, hover picking by tile and the drawing
    /// of tile outlines. <see cref="ExpandWorldTool"/> adds tiles, <see cref="ShrinkWorldTool"/> removes them.
    /// </summary>
    public abstract class WorldExtentTool : WorldTool
    {
        private static readonly Color GhostFill = new Color(0.35f, 0.75f, 1f, 0.06f);
        private static readonly Color GhostLine = new Color(0.35f, 0.75f, 1f, 0.55f);
        private static readonly Color AddFill = new Color(0.35f, 1f, 0.55f, 0.22f);
        private static readonly Color AddLine = new Color(0.45f, 1f, 0.6f, 1f);
        private static readonly Color RemoveFill = new Color(1f, 0.3f, 0.25f, 0.22f);
        private static readonly Color RemoveLine = new Color(1f, 0.4f, 0.3f, 1f);

        private readonly List<(int2 Tile, float Height)> _ghosts = new List<(int2, float)>();
        private readonly Vector3[] _quad = new Vector3[4];
        private long _ghostKey = long.MinValue;
        private bool _hasHover;
        private int2 _hover;
        private float _hoverHeight;

        /// <inheritdoc/>
        public override bool ShowsBrushSettings => false;

        /// <inheritdoc/>
        public override bool HasSettingsGUI => true;

        /// <inheritdoc/>
        protected override bool UsesDabs => false;

        /// <inheritdoc/>
        protected override bool DrawsBrushCursor => false;

        /// <summary>True for the tool that removes tiles (hovering picks existing tiles instead of ghosts).</summary>
        protected abstract bool Removes { get; }

        /// <summary>The tile under the mouse, if any.</summary>
        public bool TryGetHover(out int2 tile)
        {
            tile = _hover;
            return _hasHover;
        }

        /// <summary>The free tiles around the extent with the height their ghost is drawn at.</summary>
        public IReadOnlyList<(int2 Tile, float Height)> Ghosts => _ghosts;

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
        }

        /// <summary>Applies the tool to a tile (click).</summary>
        protected abstract void Click(AuthoringContext context, int2 tile);

        /// <inheritdoc/>
        protected override void ShiftScroll(AuthoringContext context, float steps)
        {
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            if (context == null || context.Asset == null)
            {
                return;
            }

            RefreshGhosts(context);
            if (e.type == EventType.MouseMove || e.type == EventType.MouseDrag || e.type == EventType.Repaint || e.type == EventType.MouseDown)
            {
                UpdateHover(context, HandleUtility.GUIPointToWorldRay(e.mousePosition));
            }

            if (e.type == EventType.MouseMove)
            {
                view.Repaint();
            }

            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt)
            {
                e.Use();
                if (_hasHover)
                {
                    int2 tile = _hover;
                    _hasHover = false;
                    Click(context, tile);
                    _ghostKey = long.MinValue;
                }

                return;
            }

            if (e.type == EventType.Repaint)
            {
                Draw(context);
            }
        }

        private void RefreshGhosts(AuthoringContext context)
        {
            WorldAsset asset = context.Asset;
            long key = context.Field.Dirty.Revision * 1000003L;
            foreach (Vector2Int t in asset.Tiles)
            {
                key = key * 31 + Hash.Hash32(new int2(t.x, t.y), 0x5EEDu);
            }

            if (key == _ghostKey)
            {
                return;
            }

            _ghostKey = key;
            _ghosts.Clear();
            foreach (int2 tile in WorldExpansion.Candidates(asset))
            {
                _ghosts.Add((tile, GhostHeight(context, tile)));
            }
        }

        /// <summary>
        /// Height to draw a ghost at: the mean surface height in the middle of the edges (or the corner) it shares with
        /// the extent, so ghosts sit where the new tile will join; the base height if no surface is found.
        /// </summary>
        private static float GhostHeight(AuthoringContext context, int2 tile)
        {
            WorldAsset asset = context.Asset;
            TerrainField field = context.Field;
            Aabb bounds = field.WorldBounds;
            if (!bounds.IsValid)
            {
                return asset.BaseHeight;
            }

            int tileVoxels = asset.TileSizeBricks * field.BrickSize;
            int2 min = tile * tileVoxels;
            int half = tileVoxels / 2;
            float top = bounds.Max.y + field.VoxelSize;
            int search = (int)math.ceil((bounds.Max.y - bounds.Min.y) / field.VoxelSize) + 4;
            float sum = 0f;
            int count = 0;
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if ((dx == 0 && dz == 0) || !asset.ContainsTile(tile + new int2(dx, dz)))
                    {
                        continue;
                    }

                    // The neighbour's column just across the shared edge (or corner).
                    int2 column = new int2(
                        dx < 0 ? min.x - 1 : dx > 0 ? min.x + tileVoxels : min.x + half,
                        dz < 0 ? min.y - 1 : dz > 0 ? min.y + tileVoxels : min.y + half);
                    if (TileOperations.TrySurfaceHeight(field, column, top, search, out float h))
                    {
                        sum += h;
                        count++;
                    }
                }
            }

            return count > 0 ? sum / count : asset.BaseHeight;
        }

        private void UpdateHover(AuthoringContext context, Ray ray)
        {
            _hasHover = false;
            float size = context.Asset.TileWorldSize;
            if (Removes)
            {
                // An existing tile: where the mouse hits the terrain, otherwise where it crosses the base height.
                float3 at;
                if (Pick(context, ray, out FieldHit hit))
                {
                    at = hit.Position;
                }
                else if (!PlaneHit(ray, context.Asset.BaseHeight, out at))
                {
                    return;
                }

                int2 tile = context.Asset.WorldToTile(at);
                if (context.Asset.ContainsTile(tile))
                {
                    _hasHover = true;
                    _hover = tile;
                    _hoverHeight = at.y;
                }

                return;
            }

            float best = float.MaxValue;
            foreach ((int2 tile, float height) in _ghosts)
            {
                if (!PlaneHit(ray, height, out float3 p))
                {
                    continue;
                }

                float2 local = p.xz - (float2)tile * size;
                float distance = math.distance(p, (float3)ray.origin);
                if (local.x >= 0f && local.y >= 0f && local.x < size && local.y < size && distance < best)
                {
                    best = distance;
                    _hasHover = true;
                    _hover = tile;
                    _hoverHeight = height;
                }
            }
        }

        private static bool PlaneHit(Ray ray, float height, out float3 point)
        {
            var plane = new Plane(Vector3.up, new Vector3(0f, height, 0f));
            if (plane.Raycast(ray, out float enter) && enter > 0f)
            {
                point = ray.GetPoint(enter);
                return true;
            }

            point = default;
            return false;
        }

        private void Draw(AuthoringContext context)
        {
            float size = context.Asset.TileWorldSize;
            using (new Handles.DrawingScope())
            {
                Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
                if (!Removes)
                {
                    foreach ((int2 tile, float height) in _ghosts)
                    {
                        bool hot = _hasHover && math.all(tile == _hover);
                        Quad(tile, size, height, 0.06f);
                        Handles.DrawSolidRectangleWithOutline(_quad, hot ? AddFill : GhostFill, hot ? AddLine : GhostLine);
                        Plus(tile, size, height, hot ? AddLine : GhostLine);
                    }

                    if (_hasHover)
                    {
                        Label(_hover, size, _hoverHeight, $"Add tile ({_hover.x}, {_hover.y})");
                    }
                }
                else if (_hasHover)
                {
                    Quad(_hover, size, _hoverHeight, 0f);
                    Handles.DrawSolidRectangleWithOutline(_quad, RemoveFill, RemoveLine);
                    Label(_hover, size, _hoverHeight, context.Asset.Tiles.Count > 1
                        ? $"Remove tile ({_hover.x}, {_hover.y})"
                        : "The last tile cannot be removed");
                }
            }
        }

        private void Quad(int2 tile, float size, float height, float inset)
        {
            float2 min = (float2)tile * size + size * inset;
            float2 max = (float2)(tile + 1) * size - size * inset;
            _quad[0] = new Vector3(min.x, height, min.y);
            _quad[1] = new Vector3(min.x, height, max.y);
            _quad[2] = new Vector3(max.x, height, max.y);
            _quad[3] = new Vector3(max.x, height, min.y);
        }

        private static void Plus(int2 tile, float size, float height, Color color)
        {
            Handles.color = color;
            float2 c = ((float2)tile + 0.5f) * size;
            float arm = size * 0.12f;
            Handles.DrawLine(new Vector3(c.x - arm, height, c.y), new Vector3(c.x + arm, height, c.y), 3f);
            Handles.DrawLine(new Vector3(c.x, height, c.y - arm), new Vector3(c.x, height, c.y + arm), 3f);
        }

        private static void Label(int2 tile, float size, float height, string text)
        {
            float2 c = ((float2)tile + 0.5f) * size;
            Handles.Label(new Vector3(c.x, height + size * 0.05f, c.y), text, EditorStyles.whiteLargeLabel);
        }
    }

    /// <summary>
    /// Expand World tool (X-1): shows ghost tiles next to the world's extent; clicking one adds it. The new tile starts flat
    /// at the base height and blends into its neighbours over the blend width. One undo step per tile.
    /// </summary>
    public sealed class ExpandWorldTool : WorldExtentTool
    {
        [SerializeField] private float _blendMetres = TileOperations.DefaultBlendMetres;

        /// <summary>Width in metres over which a new tile blends from its neighbours' edge heights to the base height.</summary>
        public float BlendMetres { get => _blendMetres; set => _blendMetres = math.max(0f, value); }

        /// <inheritdoc/>
        protected override bool Removes => false;

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Geoshift/World Extent/Expand World", false, 60)]
        public static void Select() => ToolManager.SetActiveTool<ExpandWorldTool>();

        /// <inheritdoc/>
        protected override void Click(AuthoringContext context, int2 tile) => WorldExpansion.Add(context, tile, _blendMetres);

        /// <inheritdoc/>
        public override void SettingsGUI()
        {
            AuthoringContext context = FindContext();
            float max = context != null ? context.Asset.TileWorldSize * 0.5f : 128f;
            _blendMetres = EditorGUILayout.Slider(new GUIContent("Blend width (m)", "How far into the new tile the height fades from the neighbours' edge to the base height."), _blendMetres, 0f, max);
            if (context != null)
            {
                EditorGUILayout.LabelField("Base height", context.Asset.BaseHeight.ToString("0.##") + " m");
                EditorGUILayout.LabelField("Tiles", $"{context.Asset.Tiles.Count} of {context.Asset.TileWorldSize:F0} m");
            }

            EditorGUILayout.HelpBox("Click a ghost tile in the Scene view to add it. Ghosts sit at the height of the terrain they join. Ctrl+Z removes the tile again.", MessageType.None);
        }
    }

    /// <summary>
    /// Shrink World tool (X-1): hovering highlights an existing tile; clicking asks for confirmation, then removes the tile
    /// with its terrain, foliage, placed objects and zones (one undo step). The last tile cannot be removed.
    /// </summary>
    public sealed class ShrinkWorldTool : WorldExtentTool
    {
        /// <inheritdoc/>
        protected override bool Removes => true;

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Geoshift/World Extent/Remove Tiles", false, 61)]
        public static void Select() => ToolManager.SetActiveTool<ShrinkWorldTool>();

        /// <inheritdoc/>
        protected override void Click(AuthoringContext context, int2 tile) => WorldExpansion.ConfirmAndRemove(context, tile);

        /// <inheritdoc/>
        public override void SettingsGUI()
        {
            AuthoringContext context = FindContext();
            if (context != null)
            {
                EditorGUILayout.LabelField("Tiles", $"{context.Asset.Tiles.Count} of {context.Asset.TileWorldSize:F0} m");
            }

            EditorGUILayout.HelpBox("Click a tile in the Scene view to remove it. A dialog lists what is deleted with it (terrain, foliage, placed objects, zones). Ctrl+Z restores it.", MessageType.Warning);
        }
    }
}
