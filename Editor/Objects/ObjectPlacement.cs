using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Objects
{
    /// <summary>How the placement tool places objects.</summary>
    public enum ObjectPlacementMode
    {
        /// <summary>One object per click, previewed as a ghost.</summary>
        Click,

        /// <summary>A brush stroke scatters objects with a density and a minimum spacing.</summary>
        Brush,
    }

    /// <summary>Where a placed object's position snaps to.</summary>
    public enum ObjectSnapMode
    {
        /// <summary>The surface point under the mouse.</summary>
        Surface,

        /// <summary>The surface below the nearest grid point (X and Z on the grid).</summary>
        Grid,

        /// <summary>The nearest mesh vertex of a placed object under the mouse, else the surface.</summary>
        Vertex,
    }

    /// <summary>Session settings of the object placement tool (T-31, PO-04): what to place and how.</summary>
    [FilePath("LowPolyWorldbuilder/ObjectPlacement.asset", FilePathAttribute.Location.PreferencesFolder)]
    public sealed class ObjectPlacementSettings : ScriptableSingleton<ObjectPlacementSettings>
    {
        /// <summary>The set to place from (weights and variation), or null to place <see cref="Prefab"/>.</summary>
        public ObjectSet Set;

        /// <summary>The prefab to place when no set is chosen.</summary>
        public GameObject Prefab;

        /// <summary>Variation of <see cref="Prefab"/> (a set brings its own).</summary>
        public TransformVariation Variation = TransformVariation.Default;

        /// <summary>Click or brush.</summary>
        public ObjectPlacementMode Mode = ObjectPlacementMode.Click;

        /// <summary>Snap target.</summary>
        public ObjectSnapMode Snap = ObjectSnapMode.Surface;

        /// <summary>Grid size in metres for <see cref="ObjectSnapMode.Grid"/>.</summary>
        [Min(0.01f)] public float GridSize = 1f;

        /// <summary>Brush mode: objects per 100 m² at full strength.</summary>
        [Min(0f)] public float Density = 2f;

        /// <summary>Brush mode: the smallest distance between placed objects, in metres.</summary>
        [Min(0f)] public float Spacing = 2f;

        /// <summary>Place on other placed objects too (their colliders), not only on the terrain.</summary>
        public bool OnObjects = true;

        /// <summary>Placed objects get the Grounded flag (PO-08).</summary>
        public bool Grounded = true;

        /// <summary>Placed objects clear the foliage under them (FO-15).</summary>
        public bool ClearFoliageUnder = true;

        /// <summary>Next placement seed (advances with every placed object).</summary>
        public uint Seed = 1;

        /// <summary>Extra scale of every placed object on top of the variation (Shift + mouse wheel in Click mode, T-42).</summary>
        [Range(0.05f, 20f)] public float ScaleMultiplier = 1f;

        /// <summary>The variation in effect: the set's, else <see cref="Variation"/>.</summary>
        public TransformVariation ActiveVariation => Set != null ? Set.Variation : Variation;

        /// <summary>The prefab for a draw <paramref name="u"/> in [0, 1).</summary>
        public GameObject PickPrefab(float u) => Set != null ? Set.Pick(u) : Prefab;

        /// <summary>Saves the settings to the preferences folder.</summary>
        public void Save() => Save(true);
    }

    /// <summary>A surface point found for placement.</summary>
    public struct PlacementHit
    {
        /// <summary>World position.</summary>
        public Vector3 Point;

        /// <summary>Surface normal.</summary>
        public Vector3 Normal;

        /// <summary>True if the point is on the terrain (not on another object).</summary>
        public bool OnTerrain;

        /// <summary>The object hit, if not the terrain.</summary>
        public Collider Collider;
    }

    /// <summary>
    /// Object placement (T-31, PO-01, PO-03, PO-04): surface search against the terrain field and placed objects, snapping,
    /// placing prefabs with <see cref="TransformVariation"/> (one undo step each), brush scatter with density and spacing,
    /// and Snap to ground. Used by <see cref="ObjectPlacementTool"/> and directly by tests.
    /// </summary>
    public static class ObjectPlacement
    {
        /// <summary>Undo name of placing objects.</summary>
        public const string UndoName = "Place Objects";

        /// <summary>Undo name of Snap to ground.</summary>
        public const string SnapUndoName = "Snap to Ground";

        /// <summary>Height above the highest point from which downward rays start.</summary>
        public const float RayHeadroom = 500f;

        /// <summary>
        /// The nearest surface along a ray: the terrain field and, if <paramref name="onObjects"/>, the colliders of placed
        /// objects (except <paramref name="ignore"/> and its children).
        /// </summary>
        public static bool Surface(AuthoringContext context, FieldRaycaster raycaster, Ray ray, bool onObjects, Transform ignore, out PlacementHit hit)
        {
            hit = default;
            float best = float.MaxValue;
            if (context != null && raycaster.Raycast(context.Field, ray.origin, ray.direction, 20000f, context.Extent, out FieldHit fh))
            {
                best = fh.Distance;
                hit = new PlacementHit { Point = fh.Position, Normal = fh.Normal, OnTerrain = true };
            }

            if (onObjects)
            {
                foreach (RaycastHit rh in Physics.RaycastAll(ray, math.min(best, 20000f), Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    if (rh.distance >= best || (ignore != null && rh.transform.IsChildOf(ignore)) || rh.collider.GetComponentInParent<WorldObject>() == null)
                    {
                        continue;
                    }

                    best = rh.distance;
                    hit = new PlacementHit { Point = rh.point, Normal = rh.normal, OnTerrain = false, Collider = rh.collider };
                }
            }

            return best < float.MaxValue;
        }

        /// <summary>The terrain surface below a point (a ray from high above straight down), ignoring objects.</summary>
        public static bool GroundBelow(AuthoringContext context, FieldRaycaster raycaster, Vector3 point, out PlacementHit hit)
        {
            float top = math.max(point.y, context.Field.WorldBounds.Max.y) + RayHeadroom;
            return Surface(context, raycaster, new Ray(new Vector3(point.x, top, point.z), Vector3.down), false, null, out hit);
        }

        /// <summary>Applies a snap mode to a hit: grid snapping re-searches the ground below the grid point.</summary>
        public static bool Snap(AuthoringContext context, FieldRaycaster raycaster, ObjectSnapMode mode, float gridSize, bool onObjects, ref PlacementHit hit)
        {
            switch (mode)
            {
                case ObjectSnapMode.Grid:
                    Vector3 p = hit.Point;
                    p.x = Mathf.Round(p.x / gridSize) * gridSize;
                    p.z = Mathf.Round(p.z / gridSize) * gridSize;
                    float top = math.max(p.y, context.Field.WorldBounds.Max.y) + RayHeadroom;
                    return Surface(context, raycaster, new Ray(new Vector3(p.x, top, p.z), Vector3.down), onObjects, null, out hit);
                case ObjectSnapMode.Vertex:
                    if (hit.Collider != null && NearestVertex(hit.Collider.GetComponentInParent<WorldObject>(), hit.Point, out Vector3 vertex))
                    {
                        hit.Point = vertex;
                    }

                    return true;
                default:
                    return true;
            }
        }

        /// <summary>
        /// Places one prefab at a surface hit with the variation drawn from <paramref name="seed"/>: an undoable prefab
        /// instance under the world's Objects root with a World Object (Grounded and Clear foliage under as configured;
        /// Grounded only on the terrain), its ground reference recorded.
        /// </summary>
        public static GameObject Place(AuthoringContext context, FieldRaycaster raycaster, WorldAuthoring world, GameObject prefab, in PlacementHit hit,
            in TransformVariation variation, uint seed, bool grounded, bool clearFoliageUnder, float scaleMultiplier = 1f)
        {
            if (prefab == null)
            {
                return null;
            }

            VariedTransform v = variation.Evaluate(seed, hit.Normal);
            var go = PrefabUtility.InstantiatePrefab(prefab) as GameObject ?? Object.Instantiate(prefab);
            Undo.RegisterCreatedObjectUndo(go, UndoName);
            Transform parent = ObjectAdoption.ObjectsRoot(world, true);
            if (parent != null)
            {
                go.transform.SetParent(parent, false);
            }

            go.transform.SetPositionAndRotation(hit.Point + (Vector3)v.Offset, v.Rotation);
            go.transform.localScale = v.Scale * scaleMultiplier;
            var obj = go.GetComponent<WorldObject>() ?? go.AddComponent<WorldObject>();
            obj.EnsureGuid();
            obj.Grounded = grounded && hit.OnTerrain;
            obj.ClearFoliageUnder = clearFoliageUnder;
            if (obj.Grounded)
            {
                obj.SetGroundReference(go.transform.position, hit.Point.y);
            }

            return go;
        }

        /// <summary>
        /// One brush dab of scatter mode: draws candidate points in the disc (count from the density and strength), finds the
        /// surface below each, skips points closer than the spacing to placed objects or earlier candidates, and places the
        /// rest. Returns the objects placed.
        /// </summary>
        public static int ScatterDab(AuthoringContext context, FieldRaycaster raycaster, WorldAuthoring world, ObjectPlacementSettings settings, Vector3 center,
            float radius, float strength, uint dabSeed, List<GameObject> placed)
        {
            float area = math.PI * radius * radius;
            float expected = settings.Density * area / 100f * math.saturate(strength);
            var rng = new Rng(dabSeed, 0x0B7EC7u);
            int count = (int)expected + (rng.NextFloat() < expected - (int)expected ? 1 : 0);
            var nearby = new List<Vector3>();
            CollectPositions(world, center, radius + settings.Spacing, nearby);
            int added = 0;
            TransformVariation variation = settings.ActiveVariation;
            for (int i = 0; i < count; i++)
            {
                float2 d;
                do
                {
                    d = rng.NextFloat2() * 2f - 1f;
                }
                while (math.lengthsq(d) > 1f);
                var p = new Vector3(center.x + d.x * radius, center.y, center.z + d.y * radius);
                if (TooClose(p, nearby, settings.Spacing))
                {
                    continue;
                }

                float top = math.max(p.y, context.Field.WorldBounds.Max.y) + RayHeadroom;
                if (!Surface(context, raycaster, new Ray(new Vector3(p.x, top, p.z), Vector3.down), settings.OnObjects, null, out PlacementHit hit) ||
                    TooClose(hit.Point, nearby, settings.Spacing))
                {
                    continue;
                }

                uint seed = settings.Seed++;
                GameObject go = Place(context, raycaster, world, settings.PickPrefab(new Rng(seed, 0x9E1Bu).NextFloat()), hit, variation, seed, settings.Grounded,
                    settings.ClearFoliageUnder, settings.ScaleMultiplier);
                if (go == null)
                {
                    continue;
                }

                nearby.Add(hit.Point);
                placed?.Add(go);
                added++;
            }

            if (added > 0)
            {
                Physics.SyncTransforms();
            }

            return added;
        }

        /// <summary>
        /// Snap to ground (PO-03): moves each object so its pivot sits on the terrain below it (rotation and scale kept) and
        /// records its ground reference. One undo step. Returns the objects moved.
        /// </summary>
        public static int SnapToGround(AuthoringContext context, FieldRaycaster raycaster, IEnumerable<GameObject> objects)
        {
            int moved = 0;
            foreach (GameObject go in objects)
            {
                if (go == null || !GroundBelow(context, raycaster, go.transform.position, out PlacementHit hit))
                {
                    continue;
                }

                Undo.RecordObject(go.transform, SnapUndoName);
                go.transform.position = new Vector3(go.transform.position.x, hit.Point.y, go.transform.position.z);
                var obj = go.GetComponent<WorldObject>();
                if (obj != null)
                {
                    Undo.RecordObject(obj, SnapUndoName);
                    obj.SetGroundReference(go.transform.position, hit.Point.y);
                }

                moved++;
            }

            return moved;
        }

        /// <summary>Clears the foliage under placed objects that ask for it, joining the current undo group.</summary>
        public static int ClearFoliageUnder(AuthoringContext context, IEnumerable<GameObject> objects)
        {
            var list = new List<WorldObject>();
            foreach (GameObject go in objects)
            {
                var obj = go != null ? go.GetComponent<WorldObject>() : null;
                if (obj != null && obj.ClearFoliageUnder)
                {
                    list.Add(obj);
                }
            }

            if (list.Count == 0 || context?.Foliage == null)
            {
                return 0;
            }

            using (var painter = new FoliagePainter())
            {
                return FoliageScatterCommands.ClearUnder(context, painter, list, true);
            }
        }

        private static bool NearestVertex(WorldObject obj, Vector3 point, out Vector3 vertex)
        {
            vertex = point;
            float best = float.MaxValue;
            if (obj == null)
            {
                return false;
            }

            foreach (MeshFilter f in obj.GetComponentsInChildren<MeshFilter>(false))
            {
                Mesh mesh = f.sharedMesh;
                if (mesh == null || !mesh.isReadable)
                {
                    continue;
                }

                Matrix4x4 m = f.transform.localToWorldMatrix;
                foreach (Vector3 v in mesh.vertices)
                {
                    Vector3 w = m.MultiplyPoint3x4(v);
                    float d = (w - point).sqrMagnitude;
                    if (d < best)
                    {
                        best = d;
                        vertex = w;
                    }
                }
            }

            return best < float.MaxValue;
        }

        private static void CollectPositions(WorldAuthoring world, Vector3 center, float radius, List<Vector3> into)
        {
            Transform root = ObjectAdoption.ObjectsRoot(world, false);
            if (root == null)
            {
                return;
            }

            float r2 = radius * radius;
            for (int i = 0; i < root.childCount; i++)
            {
                Vector3 p = root.GetChild(i).position;
                float dx = p.x - center.x, dz = p.z - center.z;
                if (dx * dx + dz * dz <= r2)
                {
                    into.Add(p);
                }
            }
        }

        private static bool TooClose(Vector3 p, List<Vector3> others, float spacing)
        {
            float s2 = spacing * spacing;
            foreach (Vector3 o in others)
            {
                float dx = p.x - o.x, dz = p.z - o.z;
                if (dx * dx + dz * dz < s2)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
