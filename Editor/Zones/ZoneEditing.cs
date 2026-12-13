using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Zones
{
    /// <summary>
    /// The editing operations of zones (T-34): create, add and remove shapes, duplicate, delete, nest. Every method is one
    /// undo step through <see cref="ZoneUndoStack"/>; the Zone tool and the zone window call them, and so do tests.
    /// </summary>
    public static class ZoneEditing
    {
        /// <summary>Creates a zone from a first shape (one undo step).</summary>
        /// <returns>The new zone.</returns>
        public static ZoneDefinition AddZone(AuthoringContext context, ZoneShape shape, string name = null)
        {
            ZoneDefinition created = null;
            ZoneUndoStack.Of(context).Edit("Add Zone", set =>
            {
                created = new ZoneDefinition
                {
                    Name = UniqueName(set, string.IsNullOrEmpty(name) ? "Zone" : name),
                    Color = ColorFor(set.Zones.Count),
                };
                created.Shapes.Add(shape);
                set.Add(created);
            });
            return created;
        }

        /// <summary>Adds a shape to a zone (one undo step).</summary>
        public static bool AddShape(AuthoringContext context, ZoneDefinition zone, ZoneShape shape)
        {
            return ZoneUndoStack.Of(context).Edit("Add Zone Shape", set =>
            {
                Resolve(set, zone)?.Shapes.Add(shape);
            });
        }

        /// <summary>Removes a shape from a zone (one undo step).</summary>
        public static bool RemoveShape(AuthoringContext context, ZoneDefinition zone, int shapeIndex)
        {
            return ZoneUndoStack.Of(context).Edit("Remove Zone Shape", set =>
            {
                ZoneDefinition z = Resolve(set, zone);
                if (z != null && shapeIndex >= 0 && shapeIndex < z.Shapes.Count)
                {
                    z.Shapes.RemoveAt(shapeIndex);
                }
            });
        }

        /// <summary>Deletes zones by id (one undo step); children lose their parent.</summary>
        public static bool Delete(AuthoringContext context, IEnumerable<string> ids)
        {
            var list = new List<string>(ids);
            return ZoneUndoStack.Of(context).Edit(list.Count == 1 ? "Delete Zone" : "Delete Zones", set =>
            {
                foreach (string id in list)
                {
                    ZoneDefinition z = set.Find(id);
                    if (z != null)
                    {
                        set.Remove(z);
                    }
                }
            });
        }

        /// <summary>Duplicates zones next to themselves with new ids and "Copy" names (one undo step).</summary>
        /// <returns>The ids of the copies.</returns>
        public static List<string> Duplicate(AuthoringContext context, IEnumerable<string> ids)
        {
            var copies = new List<string>();
            var list = new List<string>(ids);
            ZoneUndoStack.Of(context).Edit(list.Count == 1 ? "Duplicate Zone" : "Duplicate Zones", set =>
            {
                foreach (string id in list)
                {
                    ZoneDefinition z = set.Find(id);
                    if (z == null)
                    {
                        continue;
                    }

                    ZoneDefinition copy = z.Clone();
                    copy.Id = Guid.NewGuid().ToString("N");
                    copy.Name = UniqueName(set, z.Name + " Copy");
                    set.Add(copy);
                    copies.Add(copy.Id);
                }
            });
            return copies;
        }

        /// <summary>
        /// Changes properties of zones in one undo step (the action runs once per id found). Edits with the same
        /// <paramref name="mergeKey"/> in quick succession (typing in a field) share one step.
        /// </summary>
        public static bool Modify(AuthoringContext context, string undoName, IEnumerable<string> ids, Action<ZoneDefinition> change, string mergeKey = null)
        {
            var list = new List<string>(ids);
            return ZoneUndoStack.Of(context).Edit(undoName, mergeKey, set =>
            {
                foreach (string id in list)
                {
                    ZoneDefinition z = set.Find(id);
                    if (z != null)
                    {
                        change(z);
                    }
                }
            });
        }

        /// <summary>
        /// Sets the parent of a zone (nesting). Returns false, changing nothing, when the parent would create a loop.
        /// </summary>
        public static bool SetParent(AuthoringContext context, string zoneId, string parentId)
        {
            ZoneSet set = context.Zones;
            if (!string.IsNullOrEmpty(parentId))
            {
                for (ZoneDefinition up = set.Find(parentId); up != null; up = set.Find(up.ParentId))
                {
                    if (up.Id == zoneId)
                    {
                        return false;
                    }

                    if (string.IsNullOrEmpty(up.ParentId))
                    {
                        break;
                    }
                }
            }

            return Modify(context, "Set Zone Parent", new[] { zoneId }, z => z.ParentId = parentId ?? "");
        }

        /// <summary>Sets or clears (unset: inherit) a property value on zones (one undo step).</summary>
        public static bool SetValue(AuthoringContext context, IEnumerable<string> ids, string key, ZoneValue? value)
        {
            return Modify(context, "Edit Zone Property", ids, z =>
            {
                if (value.HasValue)
                {
                    z.Values[key] = value.Value;
                }
                else
                {
                    z.Values.Remove(key);
                }
            });
        }

        /// <summary>The terrain height at a horizontal position (raycast from above), or null if there is no terrain there.</summary>
        public static float? SurfaceHeight(AuthoringContext context, FieldRaycaster raycaster, float x, float z)
        {
            if (context == null || raycaster == null)
            {
                return null;
            }

            const float Top = 4000f;
            if (raycaster.Raycast(context.Field, new float3(x, Top, z), new float3(0f, -1f, 0f), 2f * Top, context.Extent, out FieldHit hit))
            {
                return hit.Position.y;
            }

            return null;
        }

        /// <summary>
        /// A polygon zone shape from clicked points: the Y range spans the points' heights widened by <paramref name="below"/>
        /// and <paramref name="above"/> metres.
        /// </summary>
        public static ZoneShape CreatePolygon(IReadOnlyList<float3> points, float below, float above)
        {
            var flat = new float2[points.Count];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < points.Count; i++)
            {
                flat[i] = points[i].xz;
                lo = math.min(lo, points[i].y);
                hi = math.max(hi, points[i].y);
            }

            return ZoneShape.CreatePolygon(flat, lo - below, hi + above);
        }

        /// <summary>The bounds of a zone's shapes, or false for a zone without shapes.</summary>
        public static bool TryGetBounds(ZoneDefinition zone, out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            foreach (ZoneShape s in zone.Shapes)
            {
                s.Prepare();
                var b = new Bounds((Vector3)((s.BoundsMin + s.BoundsMax) * 0.5f), (Vector3)(s.BoundsMax - s.BoundsMin));
                if (!any)
                {
                    bounds = b;
                    any = true;
                }
                else
                {
                    bounds.Encapsulate(b);
                }
            }

            return any;
        }

        /// <summary>A unique zone name: <paramref name="baseName"/>, then "baseName 2", "baseName 3" and so on.</summary>
        public static string UniqueName(ZoneSet set, string baseName)
        {
            string name = baseName;
            for (int n = 2; Exists(set, name); n++)
            {
                name = baseName + " " + n;
            }

            return name;
        }

        /// <summary>A distinct colour for the n-th zone (golden-angle hues).</summary>
        public static Color ColorFor(int n) => Color.HSVToRGB(Mathf.Repeat(n * 0.61803398f, 1f), 0.55f, 0.95f);

        private static bool Exists(ZoneSet set, string name)
        {
            foreach (ZoneDefinition z in set.Zones)
            {
                if (z.Name == name)
                {
                    return true;
                }
            }

            return false;
        }

        // Undo can replace the definitions; operations given a stale object find the live one by id.
        private static ZoneDefinition Resolve(ZoneSet set, ZoneDefinition zone) => zone == null ? null : set.Find(zone.Id);
    }
}
