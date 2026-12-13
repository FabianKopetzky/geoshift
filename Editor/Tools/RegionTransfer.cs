using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Zones;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>Foliage, objects and zones inside a region selection, taken with <see cref="RegionTransfer.Capture"/> (T-39, ST-14).</summary>
    public sealed class RegionContents
    {
        /// <summary>The selection the contents were taken from.</summary>
        public RegionSelection Source;

        /// <summary>Foliage instances inside, with their world positions.</summary>
        public readonly List<(float3 Position, FoliageInstance Instance)> Foliage = new List<(float3, FoliageInstance)>();

        /// <summary>Placed objects of the open scenes inside (by their transform position).</summary>
        public readonly List<WorldObject> Objects = new List<WorldObject>();

        /// <summary>Zones with a shape centred inside.</summary>
        public readonly List<ZoneDefinition> Zones = new List<ZoneDefinition>();
    }

    /// <summary>
    /// Carries foliage, placed objects and zones along with a region operation (T-39). A copy creates new instances,
    /// objects and zones at the placement; <see cref="RemoveFoliage"/> clears a source region for a move.
    /// </summary>
    public static class RegionTransfer
    {
        /// <summary>Collects the foliage, objects and zones inside a selection.</summary>
        public static RegionContents Capture(AuthoringContext context, in RegionSelection selection, bool foliage, bool objects, bool zones)
        {
            var contents = new RegionContents { Source = selection };
            if (foliage)
            {
                var refs = new List<FoliageRef>();
                Aabb b = selection.Bounds;
                context.Foliage.QueryBox(b.Min, b.Max, refs);
                foreach (FoliageRef r in refs)
                {
                    float3 p = context.Foliage.GetPosition(r);
                    if (selection.Contains(p))
                    {
                        contents.Foliage.Add((p, context.Foliage.Get(r)));
                    }
                }
            }

            if (objects)
            {
                foreach (WorldObject o in UnityEngine.Object.FindObjectsByType<WorldObject>())
                {
                    if (o != null && o.gameObject.scene.IsValid() && selection.Contains(o.transform.position))
                    {
                        contents.Objects.Add(o);
                    }
                }
            }

            if (zones)
            {
                foreach (ZoneDefinition z in context.Zones.Zones)
                {
                    foreach (ZoneShape s in z.Shapes)
                    {
                        if (selection.Contains(0.5f * (s.BoundsMin + s.BoundsMax)))
                        {
                            contents.Zones.Add(z);
                            break;
                        }
                    }
                }
            }

            return contents;
        }

        /// <summary>Removes the captured foliage from the grid (the source of a move), recording into <paramref name="undo"/>.</summary>
        public static int RemoveFoliage(FoliageGrid grid, in RegionSelection selection, FoliageUndoStack undo)
        {
            var refs = new List<FoliageRef>();
            Aabb b = selection.Bounds;
            grid.QueryBox(b.Min, b.Max, refs);
            RegionSelection sel = selection;
            refs.RemoveAll(r => !sel.Contains(grid.GetPosition(r)));
            refs.Sort((a, c) => a.Tile.x != c.Tile.x ? a.Tile.x.CompareTo(c.Tile.x) : a.Tile.y != c.Tile.y ? a.Tile.y.CompareTo(c.Tile.y) : c.Index.CompareTo(a.Index));
            foreach (FoliageRef r in refs)
            {
                undo?.BeforeTileWrite(grid, r.Tile);
                grid.Remove(r);
            }

            return refs.Count;
        }

        /// <summary>
        /// Adds copies of the captured foliage at the placement. Positions and orientations are carried over; scale follows the
        /// placement's scale (mirroring does not flip the plants).
        /// </summary>
        /// <returns>Number of instances added.</returns>
        public static int PasteFoliage(FoliageGrid grid, RegionContents contents, in RegionPlacement placement, FoliageUndoStack undo)
        {
            int added = 0;
            quaternion turn = math.mul(placement.Rotation, math.conjugate(contents.Source.Rotation));
            float scale = math.cmax(math.abs(placement.Scale)) > 0f ? math.cmin(math.abs(placement.Scale)) : 1f;
            foreach ((float3 position, FoliageInstance instance) in contents.Foliage)
            {
                float3 p = placement.Map(contents.Source, position);
                undo?.BeforeTileWrite(grid, grid.WorldToTile(p));
                FoliageRef r = grid.Add(p, instance.TypeId, instance.Variant, math.mul(turn, instance.GetRotation()), instance.GetScale() * scale,
                    math.mul(turn, instance.GetNormal()), Hash.Hash32((int)instance.Seed, 0xC09Fu), instance.GroundMaterial);
                added += r.Index >= 0 ? 1 : 0;
            }

            return added;
        }

        /// <summary>Duplicates the captured objects at the placement, each with a new GUID, as undoable scene objects.</summary>
        /// <returns>The copies.</returns>
        public static List<WorldObject> PasteObjects(RegionContents contents, in RegionPlacement placement)
        {
            var copies = new List<WorldObject>();
            quaternion turn = math.mul(placement.Rotation, math.conjugate(contents.Source.Rotation));
            float scale = math.cmin(math.abs(placement.Scale));
            foreach (WorldObject source in contents.Objects)
            {
                if (source == null)
                {
                    continue;
                }

                GameObject clone = UnityEngine.Object.Instantiate(source.gameObject, source.transform.parent);
                clone.name = source.gameObject.name;
                Undo.RegisterCreatedObjectUndo(clone, "Paste Region");
                Transform t = clone.transform;
                t.position = placement.Map(contents.Source, source.transform.position);
                t.rotation = math.mul(turn, (quaternion)source.transform.rotation);
                t.localScale = source.transform.localScale * scale;
                foreach (WorldObject o in clone.GetComponentsInChildren<WorldObject>(true))
                {
                    o.RegenerateGuid();
                }

                copies.Add(clone.GetComponent<WorldObject>());
            }

            return copies;
        }

        /// <summary>Moves the captured objects to the placement (the objects themselves, as undoable edits).</summary>
        public static void MoveObjects(RegionContents contents, in RegionPlacement placement)
        {
            quaternion turn = math.mul(placement.Rotation, math.conjugate(contents.Source.Rotation));
            float scale = math.cmin(math.abs(placement.Scale));
            foreach (WorldObject source in contents.Objects)
            {
                if (source == null)
                {
                    continue;
                }

                Undo.RecordObject(source.transform, "Move Region");
                Transform t = source.transform;
                float3 position = placement.Map(contents.Source, t.position);
                quaternion rotation = math.mul(turn, (quaternion)t.rotation);
                t.SetPositionAndRotation(position, rotation);
                t.localScale *= scale;
            }
        }

        /// <summary>Copies the captured zones with the shapes placed at the placement (new ids, "Copy" names), as one zone undo step.</summary>
        /// <returns>Number of zones added.</returns>
        public static int PasteZones(AuthoringContext context, RegionContents contents, in RegionPlacement placement)
        {
            int added = 0;
            RegionSelection source = contents.Source;
            RegionPlacement p = placement;
            ZoneUndoStack.Of(context).Edit("Paste Region Zones", set =>
            {
                foreach (ZoneDefinition z in contents.Zones)
                {
                    ZoneDefinition copy = z.Clone();
                    copy.Id = Guid.NewGuid().ToString("N");
                    copy.Name = ZoneEditing.UniqueName(set, z.Name + " Copy");
                    foreach (ZoneShape s in copy.Shapes)
                    {
                        Transform(s, source, p);
                    }

                    set.Add(copy);
                    added++;
                }
            });
            return added;
        }

        /// <summary>Places a zone shape the way a region is placed (centres and points map, sizes scale, yaw follows the rotation).</summary>
        public static void Transform(ZoneShape shape, in RegionSelection source, in RegionPlacement placement)
        {
            float scale = math.cmin(math.abs(placement.Scale));
            float yaw = math.degrees(math.atan2(math.mul(placement.Rotation, new float3(0f, 0f, 1f)).x, math.mul(placement.Rotation, new float3(0f, 0f, 1f)).z)
                - math.atan2(math.mul(source.Rotation, new float3(0f, 0f, 1f)).x, math.mul(source.Rotation, new float3(0f, 0f, 1f)).z));
            switch (shape.Kind)
            {
                case ZoneShapeKind.Box:
                    shape.Center = placement.Map(source, shape.Center);
                    shape.Size *= scale;
                    shape.YawDegrees += yaw;
                    break;
                case ZoneShapeKind.Sphere:
                    shape.Center = placement.Map(source, shape.Center);
                    shape.Radius *= scale;
                    break;
                case ZoneShapeKind.Hull:
                    for (int i = 0; i < shape.HullPoints.Length; i++)
                    {
                        shape.HullPoints[i] = placement.Map(source, shape.HullPoints[i]);
                    }

                    break;
                default:
                    float mid = 0.5f * (math.clamp(shape.MinY, source.Center.y - 1000f, source.Center.y + 1000f) + math.clamp(shape.MaxY, source.Center.y - 1000f, source.Center.y + 1000f));
                    float3 centre = placement.Map(source, new float3(source.Center.x, mid, source.Center.z));
                    for (int i = 0; i < shape.Points.Length; i++)
                    {
                        shape.Points[i] = placement.Map(source, new float3(shape.Points[i].x, mid, shape.Points[i].y)).xz;
                    }

                    float shift = centre.y - mid;
                    shape.MinY = shape.MinY + shift;
                    shape.MaxY = shape.MaxY + shift;
                    break;
            }

            shape.Prepare();
        }
    }
}
