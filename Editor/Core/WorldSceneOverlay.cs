using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Scene view overlay (UX-02, UX-04 partial, CH-06): statistics of the loaded world, grid and bounds toggles, and
    /// saving changed tiles.
    /// </summary>
    [Overlay(typeof(SceneView), OverlayId, "Geoshift World", true)]
    public sealed class WorldSceneOverlay : IMGUIOverlay, ITransientOverlay
    {
        /// <summary>Overlay identifier.</summary>
        public const string OverlayId = "lpw-world-overlay";

        /// <inheritdoc/>
        public bool visible => !Windows.WorldWindow.IsOpen; // the World window replaces it (T-42)

        /// <inheritdoc/>
        public override void OnGUI()
        {
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            if (world == null)
            {
                GUILayout.Label(UiText.World.NoWorld);
                if (GUILayout.Button("New World..."))
                {
                    Windows.WorldSetupWizard.Open();
                }

                if (GUILayout.Button("Open World window"))
                {
                    Windows.WorldWindow.Open();
                }

                return;
            }

            AuthoringContext context = world.Context;
            if (context == null)
            {
                GUILayout.Label(world.Asset == null ? "World has no World Asset." : "Loading...");
                return;
            }

            GUILayout.Label($"{world.Asset.name}: {world.Asset.Tiles.Count} tiles of {world.Asset.TileWorldSize:F0} m, voxel {world.Asset.VoxelSize:0.##} m");
            GUILayout.Label($"Bricks {context.Field.BrickCount:N0} ({context.Field.DenseBrickCount:N0} dense)");
            if (context.IsLoading)
            {
                GUILayout.Label($"Loading terrain: {context.PendingTileCount:N0} tiles left");
            }
            GUILayout.Label($"Sections {context.MeshView.ActiveSectionCount:N0}, triangles {context.MeshView.TriangleCount:N0}, pending {context.MeshView.PendingCount}");
            if (context.Foliage.Count > 0)
            {
                Streaming.Instancing.InstanceBatchRenderer foliage = EditorWorldHost.FoliageViewOf(context).Renderer;
                GUILayout.Label($"Foliage {context.Foliage.Count:N0} ({foliage.InstanceCount:N0} loaded, {foliage.LastCameraVisible:N0} drawn, {foliage.LastCameraDrawCommands} draws)");
            }

            EditorGUI.BeginChangeCheck();
            bool grid = GUILayout.Toggle(world.ShowChunkGrid, "Chunk grid");
            bool bounds = GUILayout.Toggle(world.ShowBounds, "World bounds");
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(world, "Toggle World Overlay");
                world.ShowChunkGrid = grid;
                world.ShowBounds = bounds;
                SceneView.RepaintAll();
            }

            using (new EditorGUI.DisabledScope(!context.HasUnsavedChanges))
            {
                if (GUILayout.Button(UiText.World.Save))
                {
                    context.Save();
                    StrokeJournal.Discard(world.Asset);
                }
            }

            if (GUILayout.Button("Open World window"))
            {
                Windows.WorldWindow.Open();
            }
        }
    }
}
