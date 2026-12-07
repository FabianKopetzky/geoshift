using System;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// The <c>World</c> root of a world scene (WA-02). It only references the <see cref="WorldAsset"/>: terrain data is
    /// never serialised into the scene. In the editor, <c>Editor.Core.EditorWorldHost</c> loads the world into an
    /// <see cref="AuthoringContext"/> and shows it with hidden, non-saved renderers below this object.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Low Poly Worldbuilder/World Authoring")]
    public sealed class WorldAuthoring : MonoBehaviour
    {
        [SerializeField] private WorldAsset _asset;
        [SerializeField] private bool _showChunkGrid;
        [SerializeField] private bool _showBounds = true;

        /// <summary>The world this scene edits.</summary>
        public WorldAsset Asset { get => _asset; set => _asset = value; }

        /// <summary>Draw the chunk grid overlay (CH-06).</summary>
        public bool ShowChunkGrid { get => _showChunkGrid; set => _showChunkGrid = value; }

        /// <summary>Draw the world bounds (the tile extent).</summary>
        public bool ShowBounds { get => _showBounds; set => _showBounds = value; }

        /// <summary>The loaded world, or null while no host has loaded it (no asset, unsaved asset, or a player build).</summary>
        public AuthoringContext Context { get; private set; }

        /// <summary>Asset the current <see cref="Context"/> was created for.</summary>
        internal WorldAsset ContextAsset { get; private set; }

        /// <summary>Installs a context (editor host). Disposes the previous one.</summary>
        internal void SetContext(AuthoringContext context, WorldAsset forAsset)
        {
            ReleaseContext();
            Context = context;
            ContextAsset = forAsset;
        }

        /// <summary>Disposes the context; its renderers are destroyed.</summary>
        internal void ReleaseContext()
        {
            AuthoringContext context = Context;
            Context = null;
            ContextAsset = null;
            context?.Dispose();
        }

        private void OnDisable() => ReleaseContext();

        private void OnDrawGizmos()
        {
            if (_asset == null || (!_showBounds && !_showChunkGrid))
            {
                return;
            }

            float tile = _asset.TileWorldSize;
            float y = _asset.BaseHeight + 0.05f;
            if (_showBounds)
            {
                Gizmos.color = new Color(1f, 0.85f, 0.2f, 0.9f);
                foreach (Vector2Int t in _asset.Tiles)
                {
                    DrawTileSide(t, new Vector2Int(-1, 0), tile, y);
                    DrawTileSide(t, new Vector2Int(1, 0), tile, y);
                    DrawTileSide(t, new Vector2Int(0, -1), tile, y);
                    DrawTileSide(t, new Vector2Int(0, 1), tile, y);
                }
            }

            if (_showChunkGrid)
            {
                Gizmos.color = new Color(0.2f, 0.9f, 1f, 0.35f);
                float chunk = Math.Max(1, _asset.ChunkSize);
                int lines = Math.Max(1, (int)Math.Round(tile / chunk));
                float step = tile / lines;
                foreach (Vector2Int t in _asset.Tiles)
                {
                    float x0 = t.x * tile;
                    float z0 = t.y * tile;
                    for (int i = 0; i <= lines; i++)
                    {
                        Gizmos.DrawLine(new Vector3(x0 + i * step, y, z0), new Vector3(x0 + i * step, y, z0 + tile));
                        Gizmos.DrawLine(new Vector3(x0, y, z0 + i * step), new Vector3(x0 + tile, y, z0 + i * step));
                    }
                }
            }
        }

        // Draws a tile side only where the neighbour is outside the extent, which outlines the extent border.
        private void DrawTileSide(Vector2Int t, Vector2Int side, float tile, float y)
        {
            if (_asset.ContainsTile(new Unity.Mathematics.int2(t.x + side.x, t.y + side.y)))
            {
                return;
            }

            float x0 = t.x * tile;
            float z0 = t.y * tile;
            Vector3 a, b;
            if (side.x != 0)
            {
                float x = side.x < 0 ? x0 : x0 + tile;
                a = new Vector3(x, y, z0);
                b = new Vector3(x, y, z0 + tile);
            }
            else
            {
                float z = side.y < 0 ? z0 : z0 + tile;
                a = new Vector3(x0, y, z);
                b = new Vector3(x0 + tile, y, z);
            }

            Gizmos.DrawLine(a, b);
        }
    }
}
