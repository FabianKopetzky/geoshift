using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Objects
{
    /// <summary>A grounded object that a terrain edit left floating or buried (PO-08).</summary>
    public struct GroundingIssue
    {
        /// <summary>The object.</summary>
        public WorldObject Object;

        /// <summary>How far the ground moved under it, in metres: negative means it now floats, positive that it is buried.</summary>
        public float Delta;

        /// <summary>True if the object now floats above the ground.</summary>
        public bool Floating => Delta < 0f;
    }

    /// <summary>
    /// The Grounded flag workflow (T-31, PO-08, decision T31-0): when a terrain stroke ends
    /// (<see cref="FieldUndoStack.StrokeRecorded"/>), the grounded objects in the changed area compare the terrain height
    /// under them with the height recorded when they were placed, snapped or moved. Changes beyond
    /// <see cref="Tolerance"/> are listed in <see cref="Issues"/> and announced in the Scene view; the
    /// <see cref="GroundingWindow"/> offers Snap to ground. Objects are never moved silently.
    /// </summary>
    public sealed class GroundingService : IDisposable
    {
        /// <summary>Ground changes below this many metres are ignored.</summary>
        public const float Tolerance = 0.05f;

        /// <summary>The ground reference is re-measured when an object moved this far horizontally.</summary>
        public const float ProbeTolerance = 0.01f;

        private readonly AuthoringContext _context;
        private readonly NativeScope _scope = new NativeScope("Grounding");
        private readonly FieldRaycaster _raycaster;
        private readonly List<GroundingIssue> _issues = new List<GroundingIssue>();
        private FieldUndoStack _stack;

        private GroundingService(AuthoringContext context)
        {
            _context = context;
            _raycaster = new FieldRaycaster(_scope);
        }

        /// <summary>Raised after a check changed <see cref="Issues"/>.</summary>
        public event Action Changed;

        /// <summary>The world's service (created on first use, disposed with the context).</summary>
        public static GroundingService Of(AuthoringContext context) => context.GetOrCreateService(c => new GroundingService(c));

        /// <summary>Objects currently floating or buried.</summary>
        public IReadOnlyList<GroundingIssue> Issues => _issues;

        /// <summary>The raycaster of this service (also used for Snap to ground).</summary>
        public FieldRaycaster Raycaster => _raycaster;

        /// <summary>Follows the strokes of the world's terrain undo stack.</summary>
        public void Attach(FieldUndoStack stack)
        {
            if (_stack != null)
            {
                _stack.StrokeRecorded -= OnStroke;
            }

            _stack = stack;
            _stack.StrokeRecorded += OnStroke;
        }

        /// <summary>
        /// Checks the grounded objects whose position lies in <paramref name="bounds"/> (XZ, with a margin). Objects without a
        /// valid ground reference get one and are not reported. Returns the number of new issues.
        /// </summary>
        public int Check(Aabb bounds)
        {
            int found = 0;
            _issues.RemoveAll(i => i.Object == null);
            foreach (WorldObject obj in UnityEngine.Object.FindObjectsByType<WorldObject>(FindObjectsInactive.Exclude))
            {
                Vector3 p = obj.transform.position;
                if (!obj.Grounded || p.x < bounds.Min.x - 1f || p.x > bounds.Max.x + 1f || p.z < bounds.Min.z - 1f || p.z > bounds.Max.z + 1f)
                {
                    continue;
                }

                if (!ObjectPlacement.GroundBelow(_context, _raycaster, p, out PlacementHit hit))
                {
                    continue;
                }

                if (!HasReference(obj, out float height))
                {
                    obj.SetGroundReference(p, hit.Point.y);
                    continue;
                }

                float delta = hit.Point.y - height;
                int existing = _issues.FindIndex(i => i.Object == obj);
                if (Mathf.Abs(delta) <= Tolerance)
                {
                    if (existing >= 0)
                    {
                        _issues.RemoveAt(existing); // the ground came back (undo)
                    }

                    continue;
                }

                var issue = new GroundingIssue { Object = obj, Delta = delta };
                if (existing >= 0)
                {
                    _issues[existing] = issue;
                }
                else
                {
                    _issues.Add(issue);
                    found++;
                }
            }

            Changed?.Invoke();
            return found;
        }

        /// <summary>Records the current ground under objects as their reference (after a placement or a move).</summary>
        public void Rebaseline(IEnumerable<WorldObject> objects)
        {
            foreach (WorldObject obj in objects)
            {
                if (obj != null && obj.Grounded && ObjectPlacement.GroundBelow(_context, _raycaster, obj.transform.position, out PlacementHit hit))
                {
                    obj.SetGroundReference(obj.transform.position, hit.Point.y);
                    _issues.RemoveAll(i => i.Object == obj);
                }
            }

            Changed?.Invoke();
        }

        /// <summary>
        /// Fixes issues: moves each object by the ground change so it rests as it did before (sink depth kept), one undo step.
        /// </summary>
        public int Fix(IEnumerable<WorldObject> objects)
        {
            int moved = 0;
            var targets = new HashSet<WorldObject>(objects);
            for (int i = _issues.Count - 1; i >= 0; i--)
            {
                GroundingIssue issue = _issues[i];
                if (issue.Object == null || !targets.Contains(issue.Object))
                {
                    continue;
                }

                Transform t = issue.Object.transform;
                Undo.RecordObject(t, ObjectPlacement.SnapUndoName);
                Undo.RecordObject(issue.Object, ObjectPlacement.SnapUndoName);
                t.position += new Vector3(0f, issue.Delta, 0f);
                issue.Object.TryGetGroundReference(out _, out float height);
                issue.Object.SetGroundReference(t.position, height + issue.Delta);
                _issues.RemoveAt(i);
                moved++;
            }

            Changed?.Invoke();
            return moved;
        }

        /// <summary>Accepts the objects where they are: their reference becomes the current ground.</summary>
        public void Ignore(IEnumerable<WorldObject> objects) => Rebaseline(objects);

        /// <summary>Stops following strokes.</summary>
        public void Dispose()
        {
            if (_stack != null)
            {
                _stack.StrokeRecorded -= OnStroke;
                _stack = null;
            }

            _raycaster.Dispose();
            _scope.Dispose();
        }

        private static bool HasReference(WorldObject obj, out float height)
        {
            if (!obj.TryGetGroundReference(out Vector3 probe, out height))
            {
                return false;
            }

            Vector3 p = obj.transform.position;
            return Mathf.Abs(p.x - probe.x) <= ProbeTolerance && Mathf.Abs(p.z - probe.z) <= ProbeTolerance;
        }

        private void OnStroke(Aabb bounds, string name)
        {
            int found = Check(bounds);
            if (found == 0 || Application.isBatchMode)
            {
                return;
            }

            string notice = found == 1 ? "1 grounded object is now floating or buried." : found + " grounded objects are now floating or buried.";
            Debug.Log("[LPW] " + notice + " See Tools > Low Poly Worldbuilder > Objects > Grounding.");
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null)
            {
                view.ShowNotification(new GUIContent(notice), 2.5);
            }

            GroundingWindow.ShowFor(this);
        }
    }

    /// <summary>Lists floating and buried grounded objects with one-click fixes (T-31, PO-08).</summary>
    public sealed class GroundingWindow : EditorWindow
    {
        private Vector2 _scroll;

        /// <summary>Opens the window.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Objects/Grounding", priority = 220)]
        public static void Open() => GetWindow<GroundingWindow>(false, "Grounding", true);

        /// <summary>Shows the window without taking focus (after a stroke found issues).</summary>
        public static void ShowFor(GroundingService service)
        {
            GroundingWindow window = GetWindow<GroundingWindow>(false, "Grounding", false);
            window.Repaint();
        }

        private void OnGUI()
        {
            AuthoringContext context = Tools.WorldTool.FindContext();
            if (context == null)
            {
                EditorGUILayout.HelpBox("Open a World Scene.", MessageType.Info);
                return;
            }

            GroundingService service = GroundingService.Of(context);
            IReadOnlyList<GroundingIssue> issues = service.Issues;
            if (issues.Count == 0)
            {
                EditorGUILayout.HelpBox("No grounded object is floating or buried. Objects are checked when a terrain stroke ends.", MessageType.Info);
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Snap all to ground"))
                {
                    var all = new List<WorldObject>();
                    foreach (GroundingIssue i in issues)
                    {
                        all.Add(i.Object);
                    }

                    service.Fix(all);
                }

                if (GUILayout.Button("Ignore all"))
                {
                    var all = new List<WorldObject>();
                    foreach (GroundingIssue i in issues)
                    {
                        all.Add(i.Object);
                    }

                    service.Ignore(all);
                }
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            for (int n = 0; n < issues.Count; n++)
            {
                GroundingIssue issue = issues[n];
                if (issue.Object == null)
                {
                    continue;
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(issue.Object.name, EditorStyles.linkLabel))
                    {
                        Selection.activeGameObject = issue.Object.gameObject;
                        SceneView.lastActiveSceneView?.FrameSelected();
                    }

                    GUILayout.Label((issue.Floating ? "floating " : "buried ") + Mathf.Abs(issue.Delta).ToString("0.00") + " m", GUILayout.Width(110));
                    if (GUILayout.Button("Snap", GUILayout.Width(50)))
                    {
                        service.Fix(new[] { issue.Object });
                        GUIUtility.ExitGUI();
                    }

                    if (GUILayout.Button("Ignore", GUILayout.Width(55)))
                    {
                        service.Ignore(new[] { issue.Object });
                        GUIUtility.ExitGUI();
                    }
                }
            }

            EditorGUILayout.EndScrollView();
        }
    }
}
