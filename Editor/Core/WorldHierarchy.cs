using System.Collections.Generic;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Objects;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Tidy hierarchy (UX-09, T-42): placed objects go under the world's <c>Objects</c> child (optionally one child per
    /// source prefab), map markers under <c>Markers</c>. System objects (sections, colliders, merged batches) are created
    /// hidden already. One undo step.
    /// </summary>
    public static class WorldHierarchy
    {
        /// <summary>Name of the markers child.</summary>
        public const string MarkersName = "Markers";

        private const string UndoName = "Tidy World Hierarchy";

        /// <summary>Tidies the scene of a world.</summary>
        /// <param name="world">The world root.</param>
        /// <param name="groupByPrefab">Sort placed objects into one child per source prefab.</param>
        /// <returns>Number of objects moved.</returns>
        public static int Tidy(WorldAuthoring world, bool groupByPrefab)
        {
            if (world == null)
            {
                return 0;
            }

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            int moved = 0;
            Transform objects = null;
            Transform markers = null;
            foreach (GameObject root in world.gameObject.scene.GetRootGameObjects())
            {
                if (root == world.gameObject || root.hideFlags != HideFlags.None)
                {
                    continue;
                }

                if (root.GetComponent<WorldObject>() != null)
                {
                    objects = objects != null ? objects : Objects.ObjectAdoption.ObjectsRoot(world, true);
                    Undo.SetTransformParent(root.transform, objects, true, UndoName);
                    moved++;
                }
                else if (root.GetComponent<MapMarker>() != null)
                {
                    markers = markers != null ? markers : Child(world.transform, MarkersName);
                    Undo.SetTransformParent(root.transform, markers, true, UndoName);
                    moved++;
                }
            }

            if (groupByPrefab)
            {
                objects = objects != null ? objects : Objects.ObjectAdoption.ObjectsRoot(world, false);
                if (objects != null)
                {
                    moved += GroupByPrefab(objects);
                }
            }

            Undo.CollapseUndoOperations(group);
            Undo.SetCurrentGroupName(UndoName);
            return moved;
        }

        private static int GroupByPrefab(Transform objects)
        {
            var placed = new List<WorldObject>(objects.GetComponentsInChildren<WorldObject>(true));
            int moved = 0;
            foreach (WorldObject o in placed)
            {
                GameObject source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(o.gameObject);
                string name = source != null ? source.name : "Other";
                Transform group = Child(objects, name);
                if (o.transform.parent != group)
                {
                    Undo.SetTransformParent(o.transform, group, true, UndoName);
                    moved++;
                }
            }

            // Drop groups emptied by the move (from an earlier grouping).
            for (int i = objects.childCount - 1; i >= 0; i--)
            {
                Transform c = objects.GetChild(i);
                if (c.childCount == 0 && c.GetComponents<Component>().Length == 1)
                {
                    Undo.DestroyObjectImmediate(c.gameObject);
                }
            }

            return moved;
        }

        private static Transform Child(Transform parent, string name)
        {
            Transform child = parent.Find(name);
            if (child != null)
            {
                return child;
            }

            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, UndoName);
            Undo.SetTransformParent(go.transform, parent, false, UndoName);
            return go.transform;
        }
    }
}
