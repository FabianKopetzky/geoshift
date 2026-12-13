using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// Undoable scatter-by-rules and exclusion commands on a world (T-28, FO-14, FO-15), shared by the
    /// <see cref="FoliageScatterWindow"/>, the <see cref="FoliageExclusion"/> inspector and tests.
    /// </summary>
    public static class FoliageScatterCommands
    {
        /// <summary>Undo name of a scatter.</summary>
        public const string ScatterUndoName = "Scatter Foliage";

        /// <summary>Undo name of clearing foliage under placed objects (T-31).</summary>
        public const string ClearUnderUndoName = "Clear Foliage Under Object";

        /// <summary>Undo name of clearing exclusion volumes.</summary>
        public const string ClearUndoName = "Clear Foliage Inside";

        /// <summary>The world's bounds: its tiles in XZ, unbounded in Y.</summary>
        public static Aabb WorldBounds(AuthoringContext context)
        {
            Aabb bounds = Aabb.Empty;
            float size = context.Asset.TileWorldSize;
            foreach (Vector2Int t in context.Asset.Tiles)
            {
                bounds = bounds.Encapsulate(new float3(t.x * size, -1e6f, t.y * size));
                bounds = bounds.Encapsulate(new float3((t.x + 1) * size, 1e6f, (t.y + 1) * size));
            }

            return bounds;
        }

        /// <summary>Fills <paramref name="buffer"/> with the enabled <see cref="FoliageExclusion"/> volumes of the open scenes.</summary>
        public static void CollectExclusions(FoliageVolumeBuffer buffer)
        {
            buffer.Clear();
            foreach (FoliageExclusion e in Object.FindObjectsByType<FoliageExclusion>(FindObjectsInactive.Exclude))
            {
                if (e.isActiveAndEnabled)
                {
                    buffer.Add(e.Shape, e.transform.localToWorldMatrix);
                }
            }

            // Placed objects with Clear foliage under (T-31, FO-15): their footprint is an exclusion volume.
            foreach (WorldObject o in Object.FindObjectsByType<WorldObject>(FindObjectsInactive.Exclude))
            {
                if (o.isActiveAndEnabled && o.ClearFoliageUnder && FootprintOf(o) is FoliageVolumeShape shape)
                {
                    buffer.Add(shape, o.transform.localToWorldMatrix);
                }
            }
        }

        /// <summary>
        /// The footprint of a placed object as a box in its local space (T-31, FO-15): the bounds of its meshes (its colliders
        /// if it has none), reaching half a metre below and above them. Null if the object has neither.
        /// </summary>
        public static FoliageVolumeShape FootprintOf(WorldObject obj)
        {
            Transform root = obj.transform;
            Matrix4x4 toRoot = root.worldToLocalMatrix;
            bool any = false;
            Bounds local = default;
            void Add(Bounds b, Matrix4x4 toWorld)
            {
                Vector3 min = b.min, max = b.max;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = new Vector3((i & 1) != 0 ? max.x : min.x, (i & 2) != 0 ? max.y : min.y, (i & 4) != 0 ? max.z : min.z);
                    Vector3 p = toRoot.MultiplyPoint3x4(toWorld.MultiplyPoint3x4(corner));
                    if (any)
                    {
                        local.Encapsulate(p);
                    }
                    else
                    {
                        local = new Bounds(p, Vector3.zero);
                        any = true;
                    }
                }
            }

            foreach (MeshFilter f in obj.GetComponentsInChildren<MeshFilter>(false))
            {
                if (f.sharedMesh != null)
                {
                    Add(f.sharedMesh.bounds, f.transform.localToWorldMatrix);
                }
            }

            if (!any)
            {
                foreach (BoxCollider c in obj.GetComponentsInChildren<BoxCollider>(false))
                {
                    Add(new Bounds(c.center, c.size), c.transform.localToWorldMatrix);
                }
            }

            if (!any || local.size.x <= 0f || local.size.z <= 0f)
            {
                return null;
            }

            local.Expand(new Vector3(0f, 1f, 0f));
            return new FoliageVolumeShape { Kind = FoliageVolumeKind.Box, Center = local.center, Size = local.size };
        }

        /// <summary>
        /// Removes the foliage under the footprints of placed objects (T-31, FO-15). Joins Unity's current undo group when
        /// <paramref name="joinGroup"/> is set, so placing or moving an object and the cleared foliage undo together.
        /// </summary>
        /// <returns>Instances removed.</returns>
        public static int ClearUnder(AuthoringContext context, FoliagePainter painter, IEnumerable<WorldObject> objects, bool joinGroup)
        {
            painter.Exclusions.Clear();
            foreach (WorldObject o in objects)
            {
                if (o != null && FootprintOf(o) is FoliageVolumeShape shape)
                {
                    painter.Exclusions.Add(shape, o.transform.localToWorldMatrix);
                }
            }

            return RemoveInExclusions(context, painter, ClearUnderUndoName, joinGroup);
        }

        /// <summary>
        /// The brush types of a scatter target: a type at its own density, or each type of a set at its density × its share
        /// of the set (FO-03), registered in the world on first use.
        /// </summary>
        public static List<FoliageBrushType> TypesFor(AuthoringContext context, FoliageType type, FoliageSet set)
        {
            var result = new List<FoliageBrushType>();
            if (set != null)
            {
                var seen = new HashSet<FoliageType>();
                foreach (FoliageSetEntry e in set.Entries)
                {
                    if (e?.Type == null || e.Ratio <= 0f || !seen.Add(e.Type))
                    {
                        continue;
                    }

                    FoliageBrushType bt = FoliageBrushType.Of(e.Type, FoliageTool.IdOf(context, e.Type));
                    bt.Density *= set.ShareOf(e.Type);
                    result.Add(bt);
                }
            }
            else if (type != null)
            {
                result.Add(FoliageBrushType.Of(type, FoliageTool.IdOf(context, type)));
            }

            return result;
        }

        /// <summary>
        /// Scatters <paramref name="type"/> or <paramref name="set"/> over a region (null: the whole world) as one undo
        /// step, honouring the scene's exclusion volumes. Replaces the target's instances inside the region.
        /// </summary>
        /// <returns>Instances added.</returns>
        public static int Scatter(AuthoringContext context, FoliagePainter painter, FoliageType type, FoliageSet set, FoliageVolumeShape region,
            Matrix4x4 regionToWorld, FoliageScatterRules rules)
        {
            List<FoliageBrushType> types = TypesFor(context, type, set);
            if (types.Count == 0)
            {
                return 0;
            }

            FoliageUndoStack undo = FoliageUndoStack.Of(context);
            undo.BeginRecording();
            painter.Recorder = undo;
            painter.WorldSeed = FoliagePainter.SeedOf(context.Asset);
            CollectExclusions(painter.Exclusions);
            int added;
            try
            {
                added = painter.ScatterRegion(context.Field, context.Foliage, region, regionToWorld, WorldBounds(context), context.Extent, types, rules);
            }
            finally
            {
                painter.Recorder = null;
                undo.EndRecording(ScatterUndoName);
            }

            Refresh(context);
            return added;
        }

        /// <summary>Removes every foliage instance inside the exclusion volumes, as one undo step.</summary>
        /// <returns>Instances removed.</returns>
        public static int ClearInside(AuthoringContext context, FoliagePainter painter, IEnumerable<FoliageExclusion> exclusions)
        {
            painter.Exclusions.Clear();
            foreach (FoliageExclusion e in exclusions)
            {
                if (e != null)
                {
                    painter.Exclusions.Add(e.Shape, e.transform.localToWorldMatrix);
                }
            }

            return RemoveInExclusions(context, painter, ClearUndoName, false);
        }

        private static int RemoveInExclusions(AuthoringContext context, FoliagePainter painter, string undoName, bool joinGroup)
        {
            Aabb bounds = Aabb.Empty;
            for (int i = 0; i < painter.Exclusions.Count; i++)
            {
                bounds = bounds.Encapsulate(painter.Exclusions[i].WorldBounds);
            }

            if (painter.Exclusions.Count == 0)
            {
                return 0;
            }

            FoliageUndoStack undo = FoliageUndoStack.Of(context);
            undo.BeginRecording();
            painter.Recorder = undo;
            int removed;
            try
            {
                removed = painter.RemoveInside(context.Foliage, painter.Exclusions.AsSet(), -1, bounds, null);
            }
            finally
            {
                painter.Recorder = null;
                undo.EndRecording(undoName, joinGroup);
                painter.Exclusions.Clear();
            }

            if (removed > 0)
            {
                Refresh(context);
            }

            return removed;
        }

        private static void Refresh(AuthoringContext context)
        {
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null && view.camera != null)
            {
                EditorWorldHost.FoliageViewOf(context).Update(view.camera.transform.position);
            }

            SceneView.RepaintAll();
        }
    }
}
