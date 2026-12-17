using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Objects;
using LowPolyWorldbuilder.Editor.Zones;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>What lies on one extent tile: the data removing it deletes.</summary>
    public sealed class TileContents
    {
        /// <summary>The tile.</summary>
        public int2 Tile;

        /// <summary>Foliage instances on the tile.</summary>
        public int Foliage;

        /// <summary>Placed objects whose pivot lies on the tile.</summary>
        public readonly List<WorldObject> Objects = new List<WorldObject>();

        /// <summary>Zones whose shapes are all centred on the tile.</summary>
        public readonly List<string> Zones = new List<string>();
    }

    /// <summary>
    /// Growing and shrinking the world tile by tile from the editor (DECISIONS.md P-6, X-1). Adding a tile starts it flat at
    /// the base height, blended into its neighbours; removing one deletes its terrain, foliage, objects and zones. Each
    /// is one Unity undo step: terrain bricks, the asset's tile list, foliage, objects and zones undo together.
    /// </summary>
    public static class WorldExpansion
    {
        /// <summary>Free tiles that touch the extent (sides or corners): where the world can grow.</summary>
        public static List<int2> Candidates(WorldAsset asset)
        {
            var tiles = new HashSet<int2>();
            foreach (Vector2Int t in asset.Tiles)
            {
                tiles.Add(new int2(t.x, t.y));
            }

            var seen = new HashSet<int2>();
            var result = new List<int2>();
            foreach (int2 t in tiles)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int2 n = t + new int2(dx, dz);
                        if (!tiles.Contains(n) && seen.Add(n))
                        {
                            result.Add(n);
                        }
                    }
                }
            }

            return result;
        }

        /// <summary>The extent tile containing a world position (X, Z).</summary>
        public static int2 TileAt(WorldAsset asset, float3 position) => asset.WorldToTile(position);

        /// <summary>Collects what removing a tile would delete.</summary>
        public static TileContents Inspect(AuthoringContext context, int2 tile)
        {
            var contents = new TileContents { Tile = tile };
            FoliageTile foliage = context.Foliage.GetTile(tile);
            contents.Foliage = foliage != null ? foliage.Count : 0;
            foreach (WorldObject o in ObjectCollector.FindObjects(context.Asset))
            {
                if (o != null && math.all(TileAt(context.Asset, o.transform.position) == tile))
                {
                    contents.Objects.Add(o);
                }
            }

            foreach (ZoneDefinition z in context.Zones.Zones)
            {
                bool inside = z.Shapes.Count > 0;
                foreach (ZoneShape s in z.Shapes)
                {
                    inside &= math.all(TileAt(context.Asset, 0.5f * (s.BoundsMin + s.BoundsMax)) == tile);
                }

                if (inside)
                {
                    contents.Zones.Add(z.Id);
                }
            }

            return contents;
        }

        /// <summary>Adds a tile as one undo step. Returns false if it already exists or the world is busy.</summary>
        public static bool Add(AuthoringContext context, int2 tile, float blendMetres = TileOperations.DefaultBlendMetres)
        {
            if (context == null || context.IsBusy || context.Asset.ContainsTile(tile))
            {
                return false;
            }

            string name = $"Add World Tile ({tile.x}, {tile.y})";
            ExtentUndoSync.Of(context);
            int group = Undo.GetCurrentGroup();
            Undo.RecordObject(context.Asset, name);
            FieldUndoStack stack = FieldUndoStack.Of(context);
            stack.BeginRecording();
            bool added = context.AddTile(tile, blendMetres, stack);
            stack.EndRecording(name);
            Finish(context, group, name);
            return added;
        }

        /// <summary>
        /// Removes a tile and everything on it (<see cref="Inspect"/>) as one undo step, without asking. Returns false if
        /// the tile is not part of the extent, is the last one, or the world is busy.
        /// </summary>
        public static bool Remove(AuthoringContext context, int2 tile)
        {
            if (context == null || context.IsBusy || !context.Asset.ContainsTile(tile) || context.Asset.Tiles.Count <= 1)
            {
                return false;
            }

            TileContents contents = Inspect(context, tile);
            string name = $"Remove World Tile ({tile.x}, {tile.y})";
            ExtentUndoSync.Of(context);
            int group = Undo.GetCurrentGroup();
            Undo.RecordObject(context.Asset, name);
            FieldUndoStack stack = FieldUndoStack.Of(context);
            stack.BeginRecording();
            bool removed = context.RemoveTile(tile, stack);
            stack.EndRecording(name);
            if (contents.Foliage > 0)
            {
                FoliageUndoStack undo = FoliageUndoStack.Of(context);
                undo.BeginRecording();
                undo.BeforeTileWrite(context.Foliage, tile);
                context.Foliage.RemoveTile(tile);
                undo.EndRecording(name, true);
            }

            foreach (WorldObject o in contents.Objects)
            {
                if (o != null)
                {
                    Undo.DestroyObjectImmediate(o.gameObject);
                }
            }

            if (contents.Zones.Count > 0)
            {
                ZoneEditing.Delete(context, contents.Zones);
            }

            Finish(context, group, name);
            return removed;
        }

        /// <summary>
        /// Asks before removing a tile: the dialog lists the foliage, objects and zones that go with it. Returns true if the
        /// tile was removed.
        /// </summary>
        public static bool ConfirmAndRemove(AuthoringContext context, int2 tile)
        {
            if (context == null)
            {
                return false;
            }

            if (context.Asset.Tiles.Count <= 1)
            {
                EditorUtility.DisplayDialog("Remove World Tile", "The world needs at least one tile.", "OK");
                return false;
            }

            TileContents c = Inspect(context, tile);
            string message = $"Remove tile ({tile.x}, {tile.y}) of {context.Asset.TileWorldSize:F0} × {context.Asset.TileWorldSize:F0} m?\n\n"
                + "This deletes on the tile:\n"
                + "• all sculpted and painted terrain\n"
                + $"• {c.Foliage:N0} foliage instances\n"
                + $"• {c.Objects.Count:N0} placed objects\n"
                + $"• {c.Zones.Count:N0} zones\n\n"
                + "Undo (Ctrl+Z) brings it back while this world stays open; after saving, the tile's data files are deleted.";
            if (!EditorUtility.DisplayDialog("Remove World Tile", message, "Remove Tile", "Cancel"))
            {
                return false;
            }

            return Remove(context, tile);
        }

        private static void Finish(AuthoringContext context, int group, string name)
        {
            EditorUtility.SetDirty(context.Asset);
            Undo.CollapseUndoOperations(group);
            Undo.SetCurrentGroupName(name);
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            if (world != null && !EditorApplication.isPlaying)
            {
                EditorSceneManager.MarkSceneDirty(world.gameObject.scene);
            }

            SceneView.RepaintAll();
        }
    }
}
