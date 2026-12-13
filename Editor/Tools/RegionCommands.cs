using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Zones;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>What a region operation carries along with the terrain (T-39).</summary>
    [Serializable]
    public struct RegionInclude
    {
        /// <summary>Foliage instances inside the selection.</summary>
        public bool Foliage;

        /// <summary>Placed objects (<see cref="WorldObject"/>) inside the selection.</summary>
        public bool Objects;

        /// <summary>Zones with a shape centred inside the selection.</summary>
        public bool Zones;

        /// <summary>Everything.</summary>
        public static RegionInclude All => new RegionInclude { Foliage = true, Objects = true, Zones = true };

        /// <summary>Terrain only.</summary>
        public static RegionInclude TerrainOnly => default;
    }

    /// <summary>
    /// The region operations of T-39 (ST-14) on a world: copy to a placement (duplicate, mirror, rotate, scale), move,
    /// delete and fill. Each is one undo step for the terrain, joined by the foliage, objects and zones it carries. Writes go
    /// through the op runner, so protection volumes apply.
    /// </summary>
    public static class RegionCommands
    {
        /// <summary>Pastes a copy of the selection at <paramref name="placement"/>; the original stays.</summary>
        /// <returns>True if anything changed.</returns>
        public static bool Copy(AuthoringContext context, FieldOpRunner runner, NativeScope scope, in RegionSelection selection, in RegionPlacement placement,
            RegionInclude include, string undoName = "Copy Region")
        {
            int group = Undo.GetCurrentGroup();
            RegionContents contents = RegionTransfer.Capture(context, selection, include.Foliage, include.Objects, include.Zones);
            FieldUndoStack stack = FieldUndoStack.Of(context);
            bool changed;
            stack.BeginRecording();
            using (RegionClipboard clip = RegionClipboard.Capture(context.Field, selection, scope))
            {
                FieldOpResult r = runner.Apply(context.Field, RegionPasteOp.Create(clip, placement), context.Extent, FieldOpSettings.Default, stack);
                changed = r.BricksWritten > 0;
            }

            changed |= stack.EndRecording(undoName);
            changed |= PasteExtras(context, contents, placement, undoName);
            Finish(group, undoName);
            return changed;
        }

        /// <summary>Moves the selection to <paramref name="placement"/>: the source is deleted, the copy lands at the new place.</summary>
        /// <returns>True if anything changed.</returns>
        public static bool Move(AuthoringContext context, FieldOpRunner runner, NativeScope scope, in RegionSelection selection, in RegionPlacement placement,
            RegionInclude include, string undoName = "Move Region")
        {
            int group = Undo.GetCurrentGroup();
            RegionContents contents = RegionTransfer.Capture(context, selection, include.Foliage, include.Objects, include.Zones);
            FieldUndoStack stack = FieldUndoStack.Of(context);
            stack.BeginRecording();
            using (RegionClipboard clip = RegionClipboard.Capture(context.Field, selection, scope))
            {
                runner.Apply(context.Field, RegionFillOp.Create(selection, RegionFillMode.Delete, context.Field.VoxelSize), context.Extent, FieldOpSettings.Default, stack);
                runner.Apply(context.Field, RegionPasteOp.Create(clip, placement), context.Extent, FieldOpSettings.Default, stack);
            }

            bool changed = stack.EndRecording(undoName);
            if (include.Foliage)
            {
                FoliageUndoStack undo = FoliageUndoStack.Of(context);
                undo.BeginRecording();
                RegionTransfer.RemoveFoliage(context.Foliage, selection, undo);
                int added = RegionTransfer.PasteFoliage(context.Foliage, contents, placement, undo);
                changed |= undo.EndRecording(undoName, true) | added > 0;
            }

            if (include.Objects && contents.Objects.Count > 0)
            {
                RegionTransfer.MoveObjects(contents, placement);
                changed = true;
            }

            if (include.Zones && contents.Zones.Count > 0)
            {
                RegionSelection source = selection;
                RegionPlacement p = placement;
                var ids = new List<string>();
                foreach (ZoneDefinition z in contents.Zones)
                {
                    ids.Add(z.Id);
                }

                ZoneUndoStack.Of(context).Edit(undoName, set =>
                {
                    foreach (string id in ids)
                    {
                        ZoneDefinition z = set.Find(id);
                        if (z == null)
                        {
                            continue;
                        }

                        foreach (ZoneShape s in z.Shapes)
                        {
                            RegionTransfer.Transform(s, source, p);
                        }
                    }
                });
                changed = true;
            }

            Finish(group, undoName);
            return changed;
        }

        /// <summary>Deletes the terrain (and the foliage, objects and zones, if included) inside the selection.</summary>
        public static bool Delete(AuthoringContext context, FieldOpRunner runner, in RegionSelection selection, RegionInclude include, string undoName = "Delete Region")
        {
            int group = Undo.GetCurrentGroup();
            RegionContents contents = RegionTransfer.Capture(context, selection, false, include.Objects, include.Zones);
            FieldUndoStack stack = FieldUndoStack.Of(context);
            stack.BeginRecording();
            runner.Apply(context.Field, RegionFillOp.Create(selection, RegionFillMode.Delete, context.Field.VoxelSize), context.Extent, FieldOpSettings.Default, stack);
            bool changed = stack.EndRecording(undoName);
            if (include.Foliage)
            {
                FoliageUndoStack undo = FoliageUndoStack.Of(context);
                undo.BeginRecording();
                int removed = RegionTransfer.RemoveFoliage(context.Foliage, selection, undo);
                changed |= undo.EndRecording(undoName, true) | removed > 0;
            }

            foreach (WorldObject o in contents.Objects)
            {
                if (o != null)
                {
                    Undo.DestroyObjectImmediate(o.gameObject);
                    changed = true;
                }
            }

            if (contents.Zones.Count > 0)
            {
                var ids = new List<string>();
                foreach (ZoneDefinition z in contents.Zones)
                {
                    ids.Add(z.Id);
                }

                changed |= ZoneEditing.Delete(context, ids);
            }

            Finish(group, undoName);
            return changed;
        }

        /// <summary>Fills the selection with solid terrain of a palette material.</summary>
        public static bool Fill(AuthoringContext context, FieldOpRunner runner, in RegionSelection selection, int material, string undoName = "Fill Region")
        {
            int group = Undo.GetCurrentGroup();
            FieldUndoStack stack = FieldUndoStack.Of(context);
            stack.BeginRecording();
            FieldOpSettings settings = FieldOpSettings.Default;
            settings.MaterialOverride = material;
            runner.Apply(context.Field, RegionFillOp.Create(selection, RegionFillMode.Fill, context.Field.VoxelSize), context.Extent, settings, stack);
            bool changed = stack.EndRecording(undoName);
            Finish(group, undoName);
            return changed;
        }

        private static bool PasteExtras(AuthoringContext context, RegionContents contents, in RegionPlacement placement, string undoName)
        {
            bool changed = false;
            if (contents.Foliage.Count > 0)
            {
                FoliageUndoStack undo = FoliageUndoStack.Of(context);
                undo.BeginRecording();
                int added = RegionTransfer.PasteFoliage(context.Foliage, contents, placement, undo);
                changed |= undo.EndRecording(undoName, true) | added > 0;
            }

            if (contents.Objects.Count > 0)
            {
                changed |= RegionTransfer.PasteObjects(contents, placement).Count > 0;
            }

            if (contents.Zones.Count > 0)
            {
                changed |= RegionTransfer.PasteZones(context, contents, placement) > 0;
            }

            return changed;
        }

        private static void Finish(int group, string name)
        {
            Undo.CollapseUndoOperations(group);
            Undo.SetCurrentGroupName(name);
            MarkDirty();
        }

        private static void MarkDirty()
        {
            WorldAuthoring world = UnityEngine.Object.FindAnyObjectByType<WorldAuthoring>();
            if (world != null && !EditorApplication.isPlaying)
            {
                EditorSceneManager.MarkSceneDirty(world.gameObject.scene);
            }
        }
    }
}
