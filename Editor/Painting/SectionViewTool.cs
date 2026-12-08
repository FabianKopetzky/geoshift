using LowPolyWorldbuilder.Editor.Tools;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>Scene view handles for a yawed box: position, size (face handles) and rotation around up.</summary>
    public sealed class YawBoxHandle
    {
        private readonly BoxBoundsHandle _bounds = new BoxBoundsHandle();

        /// <summary>Draws the handles; returns true if the box changed (the caller records undo before applying).</summary>
        public bool Draw(ref Vector3 center, ref Vector3 size, ref float yaw, Color color)
        {
            bool changed = false;
            Quaternion rotation = Quaternion.Euler(0f, yaw, 0f);
            using (new Handles.DrawingScope(color, Matrix4x4.TRS(center, rotation, Vector3.one)))
            {
                _bounds.center = Vector3.zero;
                _bounds.size = size;
                _bounds.SetColor(color);
                EditorGUI.BeginChangeCheck();
                _bounds.DrawHandle();
                if (EditorGUI.EndChangeCheck())
                {
                    center += rotation * _bounds.center;
                    size = Vector3.Max(_bounds.size, Vector3.one);
                    changed = true;
                }
            }

            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.PositionHandle(center, rotation);
            if (EditorGUI.EndChangeCheck())
            {
                center = moved;
                changed = true;
            }

            float radius = HandleUtility.GetHandleSize(center) * 1.4f;
            EditorGUI.BeginChangeCheck();
            Quaternion turned = Handles.Disc(rotation, center, Vector3.up, radius, false, 5f);
            if (EditorGUI.EndChangeCheck())
            {
                yaw = Mathf.Repeat(turned.eulerAngles.y, 360f);
                changed = true;
            }

            return changed;
        }
    }

    /// <summary>
    /// Edit Cutaway (T-15, MP-20): moves the section plane (position and rotation handles) or box (position, face and
    /// yaw handles) of the <see cref="SectionViewController"/>. F flips the removed side.
    /// </summary>
    [EditorTool("Edit Cutaway")]
    public sealed class SectionViewTool : EditorTool
    {
        private readonly YawBoxHandle _box = new YawBoxHandle();

        /// <summary>Selects the tool (turning the cutaway on as a box around the scene view pivot if it is off).</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/View/Edit Cutaway", false, 60)]
        public static void Select()
        {
            SectionViewController section = SectionViewController.instance;
            if (section.Mode == SectionMode.Off)
            {
                SceneView view = SceneView.lastActiveSceneView;
                section.FrameBox(view != null ? view.pivot : Vector3.zero, SectionViewController.DefaultBoxSize);
                section.Mode = SectionMode.Box;
            }

            ToolManager.SetActiveTool<SectionViewTool>();
        }

        /// <summary>Toggles the x-ray view.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/View/Toggle X-Ray", false, 61)]
        public static void ToggleXRay() => SectionViewController.instance.XRay = !SectionViewController.instance.XRay;

        /// <inheritdoc/>
        public override void OnToolGUI(EditorWindow window)
        {
            if (!(window is SceneView view))
            {
                return;
            }

            SectionViewController section = SectionViewController.instance;
            Event e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.F && !e.control && !e.alt)
            {
                section.Flip();
                e.Use();
            }

            switch (section.Mode)
            {
                case SectionMode.Box:
                {
                    Vector3 center = section.BoxCenter;
                    Vector3 size = section.BoxSize;
                    float yaw = section.BoxYaw;
                    if (_box.Draw(ref center, ref size, ref yaw, new Color(1f, 0.6f, 0.1f)))
                    {
                        Undo.RecordObject(section, "Move Cutaway");
                        section.BoxCenter = center;
                        section.BoxSize = size;
                        section.BoxYaw = yaw;
                    }

                    break;
                }

                case SectionMode.Plane:
                {
                    EditorGUI.BeginChangeCheck();
                    Vector3 position = Handles.PositionHandle(section.PlanePosition, section.PlaneRotation);
                    Quaternion rotation = Handles.RotationHandle(section.PlaneRotation, section.PlanePosition);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(section, "Move Cutaway");
                        section.PlanePosition = position;
                        section.PlaneRotation = rotation;
                    }

                    break;
                }

                default:
                    Handles.BeginGUI();
                    GUI.Label(new Rect(10f, 10f, 360f, 20f), "Cutaway is off: choose Plane or Box in the View overlay.", EditorStyles.helpBox);
                    Handles.EndGUI();
                    break;
            }

            if (e.type == EventType.Repaint)
            {
                view.Repaint();
            }
        }
    }
}
