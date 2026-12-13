using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>
    /// Lists the world's protection volumes (T-39): switch them on or off, rename, delete, add a box or sphere at the Scene
    /// view pivot. No tool changes terrain inside an enabled volume. Enabled volumes are drawn in the Scene view while open.
    /// </summary>
    public sealed class ProtectionWindow : EditorWindow
    {
        private Vector2 _scroll;
        private float _size = 10f;

        /// <summary>Opens the window.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Protection Volumes", false, 38)]
        public static void Open() => GetWindow<ProtectionWindow>("Protection");

        private void OnEnable() => SceneView.duringSceneGui += DrawVolumes;

        private void OnDisable() => SceneView.duringSceneGui -= DrawVolumes;

        private void OnGUI()
        {
            AuthoringContext context = WorldTool.FindContext();
            if (context == null)
            {
                EditorGUILayout.HelpBox("No world is loaded.", MessageType.Info);
                return;
            }

            ProtectionList list = context.Protection;
            _size = EditorGUILayout.FloatField("Size (m)", _size);
            Vector3 pivot = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.pivot : Vector3.zero;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Add box at pivot"))
            {
                list.Add("Box " + (list.Entries.Count + 1), ProtectionVolume.Box(pivot, quaternion.identity, new float3(_size)));
            }

            if (GUILayout.Button("Add sphere at pivot"))
            {
                list.Add("Sphere " + (list.Entries.Count + 1), ProtectionVolume.Sphere(pivot, _size));
            }

            GUILayout.EndHorizontal();
            _scroll = GUILayout.BeginScrollView(_scroll);
            for (int i = 0; i < list.Entries.Count; i++)
            {
                ProtectionList.Entry entry = list.Entries[i];
                GUILayout.BeginHorizontal();
                bool on = GUILayout.Toggle(entry.Enabled, GUIContent.none, GUILayout.Width(18));
                if (on != entry.Enabled)
                {
                    list.SetEnabled(i, on);
                }

                string name = EditorGUILayout.DelayedTextField(entry.Name);
                if (name != entry.Name)
                {
                    list.Rename(i, name);
                }

                if (GUILayout.Button("Delete", GUILayout.Width(60)))
                {
                    list.RemoveAt(i);
                    break;
                }

                GUILayout.EndHorizontal();
            }

            GUILayout.EndScrollView();
            EditorGUILayout.HelpBox("Volumes are saved with the world. Edit tools skip terrain inside an enabled volume.", MessageType.None);
        }

        private static void DrawVolumes(SceneView view)
        {
            AuthoringContext context = WorldTool.FindContext();
            if (context == null)
            {
                return;
            }

            foreach (ProtectionList.Entry entry in context.Protection.Entries)
            {
                Handles.color = entry.Enabled ? new Color(1f, 0.3f, 0.2f, 0.9f) : new Color(0.6f, 0.6f, 0.6f, 0.4f);
                ProtectionVolume v = entry.Volume;
                if (v.Shape == ProtectionShape.Sphere)
                {
                    Handles.DrawWireDisc(v.Center, Vector3.up, v.Extents.x);
                    Handles.DrawWireDisc(v.Center, Vector3.right, v.Extents.x);
                    Handles.DrawWireDisc(v.Center, Vector3.forward, v.Extents.x);
                }
                else if (v.Shape == ProtectionShape.Box)
                {
                    using (new Handles.DrawingScope(Matrix4x4.TRS(v.Center, v.Rotation, Vector3.one)))
                    {
                        Handles.DrawWireCube(Vector3.zero, v.Extents * 2f);
                    }
                }
            }
        }
    }
}
