using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Objects;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Objects
{
    /// <summary>
    /// Follows edits of placed objects' transforms in the editor (T-31): when a move ends, grounded objects record the
    /// ground under their new position (PO-08) and objects with Clear foliage under remove the foliage below their new
    /// footprint in the same undo group (FO-15). Undo and redo are left alone.
    /// </summary>
    [InitializeOnLoad]
    public static class ObjectMoveWatcher
    {
        private static readonly HashSet<WorldObject> s_Pending = new HashSet<WorldObject>();
        private static bool s_Scheduled;

        static ObjectMoveWatcher()
        {
            Undo.postprocessModifications -= OnModifications;
            Undo.postprocessModifications += OnModifications;
        }

        /// <summary>Processes the given objects now (tests; the watcher calls it when a drag ends).</summary>
        public static void Process(IEnumerable<WorldObject> objects)
        {
            AuthoringContext context = WorldTool.FindContext();
            if (context == null)
            {
                return;
            }

            var grounded = new List<WorldObject>();
            var clear = new List<GameObject>();
            foreach (WorldObject o in objects)
            {
                if (o == null)
                {
                    continue;
                }

                if (o.Grounded)
                {
                    grounded.Add(o);
                }

                if (o.ClearFoliageUnder)
                {
                    clear.Add(o.gameObject);
                }
            }

            if (grounded.Count > 0)
            {
                GroundingService.Of(context).Rebaseline(grounded);
            }

            if (clear.Count > 0)
            {
                ObjectPlacement.ClearFoliageUnder(context, clear);
            }
        }

        private static UndoPropertyModification[] OnModifications(UndoPropertyModification[] modifications)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return modifications;
            }

            foreach (UndoPropertyModification m in modifications)
            {
                if (m.currentValue?.target is Transform t && t.GetComponent<WorldObject>() is WorldObject o && (o.Grounded || o.ClearFoliageUnder))
                {
                    s_Pending.Add(o);
                }
            }

            if (s_Pending.Count > 0 && !s_Scheduled)
            {
                s_Scheduled = true;
                EditorApplication.update += Flush;
            }

            return modifications;
        }

        private static void Flush()
        {
            if (GUIUtility.hotControl != 0)
            {
                return; // still dragging: wait for the drag to end
            }

            EditorApplication.update -= Flush;
            s_Scheduled = false;
            var objects = new List<WorldObject>(s_Pending);
            s_Pending.Clear();
            Process(objects);
        }
    }
}
