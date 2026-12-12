using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>Scene-view handles for <see cref="FoliageVolumeShape"/> polygons (T-28), with a field raycast for Shift+click.</summary>
    public sealed class FoliageVolumeHandles : IDisposable
    {
        private readonly NativeScope _scope = new NativeScope("FoliageVolumeHandles");
        private FieldRaycaster _raycaster;

        /// <summary>
        /// Draws the prism and a position handle per corner; Shift+click on the terrain adds a corner after the nearest
        /// edge's start, Ctrl+click on a corner removes it. Records <paramref name="owner"/> for undo.
        /// </summary>
        /// <returns>True if the shape changed.</returns>
        public bool PolygonHandles(UnityEngine.Object owner, FoliageVolumeShape shape, Matrix4x4 localToWorld, Color color, AuthoringContext context)
        {
            bool changed = false;
            Handles.color = color;
            using (new Handles.DrawingScope(color, localToWorld))
            {
                int n = shape.Points.Count;
                for (int i = 0; i < n; i++)
                {
                    Vector2 a = shape.Points[i], b = shape.Points[(i + 1) % n];
                    Handles.DrawLine(new Vector3(a.x, shape.MinY, a.y), new Vector3(b.x, shape.MinY, b.y));
                    Handles.DrawLine(new Vector3(a.x, shape.MaxY, a.y), new Vector3(b.x, shape.MaxY, b.y));
                    Handles.DrawDottedLine(new Vector3(a.x, shape.MinY, a.y), new Vector3(a.x, shape.MaxY, a.y), 4f);
                }

                float mid = 0.5f * (shape.MinY + shape.MaxY);
                Event e = Event.current;
                for (int i = 0; i < shape.Points.Count; i++)
                {
                    Vector2 p = shape.Points[i];
                    var pos = new Vector3(p.x, mid, p.y);
                    float size = HandleUtility.GetHandleSize(pos) * 0.08f;
                    if (e.control && e.type == EventType.MouseDown && e.button == 0 && HandleUtility.DistanceToCircle(pos, size) < 1f && shape.Points.Count > 3)
                    {
                        Undo.RecordObject(owner, "Remove Corner");
                        shape.Points.RemoveAt(i);
                        e.Use();
                        return true;
                    }

                    EditorGUI.BeginChangeCheck();
                    Vector3 moved = Handles.FreeMoveHandle(pos, size, Vector3.zero, Handles.SphereHandleCap);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(owner, "Move Corner");
                        shape.Points[i] = new Vector2(moved.x, moved.z);
                        changed = true;
                    }
                }
            }

            Event ev = Event.current;
            if (ev.shift && ev.type == EventType.MouseDown && ev.button == 0 && context != null)
            {
                Ray ray = HandleUtility.GUIPointToWorldRay(ev.mousePosition);
                _raycaster ??= new FieldRaycaster(_scope);
                if (_raycaster.Raycast(context.Field, ray.origin, ray.direction, 5000f, context.Extent, out FieldHit hit))
                {
                    Vector3 local = localToWorld.inverse.MultiplyPoint3x4(hit.Position);
                    Undo.RecordObject(owner, "Add Corner");
                    shape.Points.Insert(NearestEdge(shape, new Vector2(local.x, local.z)) + 1, new Vector2(local.x, local.z));
                    ev.Use();
                    changed = true;
                }
            }

            return changed;
        }

        // Index of the corner starting the edge nearest to p.
        private static int NearestEdge(FoliageVolumeShape shape, Vector2 p)
        {
            int best = shape.Points.Count - 1;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < shape.Points.Count; i++)
            {
                Vector2 a = shape.Points[i], b = shape.Points[(i + 1) % shape.Points.Count];
                Vector2 ab = b - a;
                float t = ab.sqrMagnitude > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                float d = (a + ab * t - p).sqrMagnitude;
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = i;
                }
            }

            return best;
        }

        /// <summary>Frees the raycaster.</summary>
        public void Dispose()
        {
            _raycaster?.Dispose();
            _raycaster = null;
            _scope.Dispose();
        }
    }

    /// <summary>
    /// Inspector of <see cref="FoliageExclusion"/> (FO-15, T-28): shape settings, box or polygon handles in the Scene view,
    /// and <i>Clear Foliage Inside</i> (one undo step).
    /// </summary>
    [CustomEditor(typeof(FoliageExclusion))]
    [CanEditMultipleObjects]
    public sealed class FoliageExclusionEditor : UnityEditor.Editor
    {
        private readonly BoxBoundsHandle _box = new BoxBoundsHandle();
        private FoliageVolumeHandles _handles;
        private FoliagePainter _painter;

        private void OnDisable()
        {
            _handles?.Dispose();
            _handles = null;
            _painter?.Dispose();
            _painter = null;
        }

        /// <inheritdoc/>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            SerializedProperty shape = serializedObject.FindProperty(nameof(FoliageExclusion.Shape));
            SerializedProperty kind = shape.FindPropertyRelative(nameof(FoliageVolumeShape.Kind));
            EditorGUILayout.PropertyField(kind, new GUIContent("Shape"));
            if (kind.enumValueIndex == (int)FoliageVolumeKind.Box)
            {
                EditorGUILayout.PropertyField(shape.FindPropertyRelative(nameof(FoliageVolumeShape.Center)));
                EditorGUILayout.PropertyField(shape.FindPropertyRelative(nameof(FoliageVolumeShape.Size)));
            }
            else
            {
                EditorGUILayout.PropertyField(shape.FindPropertyRelative(nameof(FoliageVolumeShape.Points)), new GUIContent("Corners (local XZ)"), true);
                EditorGUILayout.PropertyField(shape.FindPropertyRelative(nameof(FoliageVolumeShape.MinY)));
                EditorGUILayout.PropertyField(shape.FindPropertyRelative(nameof(FoliageVolumeShape.MaxY)));
                EditorGUILayout.HelpBox("Drag corners in the Scene view. Shift+click on the terrain adds a corner, Ctrl+click removes one.", MessageType.None);
            }

            serializedObject.ApplyModifiedProperties();
            EditorGUILayout.HelpBox("Foliage painting and scatter place nothing inside. Existing instances stay until cleared.", MessageType.None);
            AuthoringContext context = WorldTool.FindContext();
            using (new EditorGUI.DisabledScope(context == null || context.IsBusy))
            {
                if (GUILayout.Button("Clear Foliage Inside"))
                {
                    _painter ??= new FoliagePainter();
                    var exclusions = new System.Collections.Generic.List<FoliageExclusion>();
                    foreach (UnityEngine.Object t in targets)
                    {
                        exclusions.Add((FoliageExclusion)t);
                    }

                    int removed = FoliageScatterCommands.ClearInside(context, _painter, exclusions);
                    SceneView.lastActiveSceneView?.ShowNotification(new GUIContent($"Removed {removed:N0} foliage instances"), 1.5);
                }
            }
        }

        private void OnSceneGUI()
        {
            var exclusion = (FoliageExclusion)target;
            FoliageVolumeShape shape = exclusion.Shape;
            Matrix4x4 m = exclusion.transform.localToWorldMatrix;
            if (shape.Kind == FoliageVolumeKind.Box)
            {
                using (new Handles.DrawingScope(FoliageExclusion.GizmoColor, m))
                {
                    _box.center = shape.Center;
                    _box.size = shape.Size;
                    EditorGUI.BeginChangeCheck();
                    _box.DrawHandle();
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(exclusion, "Edit Foliage Exclusion");
                        shape.Center = _box.center;
                        shape.Size = _box.size;
                    }
                }

                return;
            }

            _handles ??= new FoliageVolumeHandles();
            _handles.PolygonHandles(exclusion, shape, m, FoliageExclusion.GizmoColor, WorldTool.FindContext());
        }
    }
}
