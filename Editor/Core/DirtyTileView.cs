using LowPolyWorldbuilder.Foliage;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Dirty-tile indicator (UX-02, T-42): outlines the terrain tiles (orange) and foliage tiles (green) with unsaved
    /// changes in the Scene view, and marks a world root with unsaved edits in the Hierarchy.
    /// </summary>
    [InitializeOnLoad]
    public static class DirtyTileView
    {
        private const string ShowKey = "LPW.ShowDirtyTiles";
        private static readonly Color s_Terrain = new Color(1f, 0.6f, 0.15f, 0.9f);
        private static readonly Color s_Foliage = new Color(0.4f, 0.9f, 0.4f, 0.9f);
        private static readonly Vector3[] s_Corners = new Vector3[5];

        static DirtyTileView()
        {
            SceneView.duringSceneGui += OnSceneGUI;
            EditorApplication.hierarchyWindowItemByEntityIdOnGUI += OnHierarchyItem;
        }

        /// <summary>Outlines on or off (per user, default on).</summary>
        public static bool Show
        {
            get => EditorPrefs.GetBool(ShowKey, true);
            set
            {
                EditorPrefs.SetBool(ShowKey, value);
                SceneView.RepaintAll();
            }
        }

        private static void OnSceneGUI(SceneView view)
        {
            if (!Show || Event.current.type != EventType.Repaint || Application.isPlaying)
            {
                return;
            }

            foreach (WorldAuthoring world in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Exclude))
            {
                AuthoringContext context = world.Context;
                if (context == null)
                {
                    continue;
                }

                context.Storage.CollectChanges();
                float y = context.Asset.BaseHeight;
                float size = context.Asset.TileWorldSize;
                foreach (int2 tile in context.Store.DirtyTiles)
                {
                    Outline(tile, size, y, 0f, s_Terrain);
                }

                FoliageGrid foliage = context.Foliage;
                foreach (int2 tile in foliage.DirtyTiles)
                {
                    Outline(tile, foliage.TileSize, y, foliage.TileSize * 0.01f, s_Foliage);
                }
            }
        }

        private static void Outline(int2 tile, float size, float y, float inset, Color color)
        {
            float x0 = tile.x * size + inset, z0 = tile.y * size + inset, x1 = (tile.x + 1) * size - inset, z1 = (tile.y + 1) * size - inset;
            s_Corners[0] = new Vector3(x0, y, z0);
            s_Corners[1] = new Vector3(x1, y, z0);
            s_Corners[2] = new Vector3(x1, y, z1);
            s_Corners[3] = new Vector3(x0, y, z1);
            s_Corners[4] = s_Corners[0];
            Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
            Handles.color = color;
            Handles.DrawAAPolyLine(3f, s_Corners);
        }

        private static void OnHierarchyItem(EntityId id, Rect rect)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            var go = EditorUtility.EntityIdToObject(id) as GameObject;
            if (go == null || !go.TryGetComponent(out WorldAuthoring world) || world.Context == null || !world.Context.HasUnsavedChanges)
            {
                return;
            }

            var badge = new Rect(rect.xMax - 58f, rect.y + 2f, 56f, rect.height - 4f);
            EditorGUI.DrawRect(badge, new Color(0.88f, 0.55f, 0.15f, 0.9f));
            GUI.Label(badge, "unsaved", EditorStyles.centeredGreyMiniLabel);
        }
    }
}
