using LowPolyWorldbuilder.Objects;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Objects
{
    /// <summary>
    /// The Objects palette (T-31, PO-04, decision T31-0), shown while the Object Placement tool is active: the Object Set
    /// (or a single prefab) to place, the set's prefabs with their weights (drag prefabs onto the list to add them), the
    /// mode, snapping, brush density and spacing, the Grounded and Clear foliage under defaults, and the random rotation and
    /// scale with the same controls as foliage.
    /// </summary>
    [Overlay(typeof(SceneView), OverlayId, "Objects", true)]
    public sealed class ObjectPaletteOverlay : Overlay, ITransientOverlay
    {
        /// <summary>Overlay identifier.</summary>
        public const string OverlayId = "lpw-object-palette";

        private SerializedObject _settings;
        private SerializedObject _set;
        private Vector2 _scroll;

        /// <inheritdoc/>
        public bool visible => !Windows.WorldWindow.IsOpen && ToolManager.activeToolType == typeof(ObjectPlacementTool);

        /// <inheritdoc/>
        public override VisualElement CreatePanelContent()
        {
            var root = new VisualElement { style = { minWidth = 300, maxWidth = 360 } };
            root.Add(new IMGUIContainer(DrawGUI));
            return root;
        }

        private void DrawGUI()
        {
            ObjectPlacementSettings settings = ObjectPlacementSettings.instance;
            settings.hideFlags &= ~HideFlags.NotEditable;
            _settings ??= new SerializedObject(settings);
            _settings.Update();
            EditorGUIUtility.labelWidth = 120;
            EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.Set)), new GUIContent("Object Set"));
            ObjectSet set = settings.Set;
            if (set == null)
            {
                EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.Prefab)));
                if (GUILayout.Button("New Object Set..."))
                {
                    CreateSet(settings);
                }
            }
            else
            {
                DrawSet(set);
            }

            EditorGUILayout.Space(4);
            EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.Mode)));
            EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.ScaleMultiplier)),
                new GUIContent("Scale ×", "Extra scale of placed objects. Shift + mouse wheel in the Scene view changes it in Click mode."));
            EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.Snap)));
            if (settings.Snap == ObjectSnapMode.Grid)
            {
                EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.GridSize)));
            }

            if (settings.Mode == ObjectPlacementMode.Brush)
            {
                EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.Density)), new GUIContent("Density / 100 m²"));
                EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.Spacing)), new GUIContent("Min spacing (m)"));
            }

            EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.OnObjects)), new GUIContent("Place on objects"));
            EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.Grounded)));
            EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.ClearFoliageUnder)), new GUIContent("Clear foliage under"));
            if (set == null)
            {
                EditorGUILayout.PropertyField(_settings.FindProperty(nameof(ObjectPlacementSettings.Variation)), new GUIContent("Randomness"), true);
            }

            if (_settings.ApplyModifiedPropertiesWithoutUndo())
            {
                settings.Save();
            }
        }

        private void DrawSet(ObjectSet set)
        {
            if (_set == null || _set.targetObject != set)
            {
                _set = new SerializedObject(set);
            }

            _set.Update();
            SerializedProperty entries = _set.FindProperty(nameof(ObjectSet.Entries));
            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.MaxHeight(180));
            for (int i = 0; i < entries.arraySize; i++)
            {
                SerializedProperty e = entries.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.HorizontalScope())
                {
                    var prefab = e.FindPropertyRelative(nameof(ObjectSetEntry.Prefab)).objectReferenceValue as GameObject;
                    Texture preview = prefab != null ? AssetPreview.GetAssetPreview(prefab) ?? AssetPreview.GetMiniThumbnail(prefab) : null;
                    GUILayout.Label(preview, GUILayout.Width(32), GUILayout.Height(32));
                    using (new EditorGUILayout.VerticalScope())
                    {
                        EditorGUILayout.PropertyField(e.FindPropertyRelative(nameof(ObjectSetEntry.Prefab)), GUIContent.none);
                        EditorGUILayout.Slider(e.FindPropertyRelative(nameof(ObjectSetEntry.Weight)), 0f, 10f, "Weight");
                    }

                    if (GUILayout.Button("×", GUILayout.Width(20)))
                    {
                        entries.DeleteArrayElementAtIndex(i);
                        break;
                    }
                }
            }

            EditorGUILayout.EndScrollView();
            Rect drop = GUILayoutUtility.GetRect(0f, 28f, GUILayout.ExpandWidth(true));
            GUI.Box(drop, "Drop prefabs here to add them", EditorStyles.helpBox);
            HandleDrop(drop, entries);
            EditorGUILayout.PropertyField(_set.FindProperty(nameof(ObjectSet.Variation)), new GUIContent("Randomness"), true);
            _set.ApplyModifiedProperties(); // undoable, saved with the asset
        }

        private static void HandleDrop(Rect area, SerializedProperty entries)
        {
            Event e = Event.current;
            if ((e.type != EventType.DragUpdated && e.type != EventType.DragPerform) || !area.Contains(e.mousePosition))
            {
                return;
            }

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type != EventType.DragPerform)
            {
                e.Use();
                return;
            }

            DragAndDrop.AcceptDrag();
            foreach (Object o in DragAndDrop.objectReferences)
            {
                if (o is GameObject go && PrefabUtility.IsPartOfPrefabAsset(go))
                {
                    entries.InsertArrayElementAtIndex(entries.arraySize);
                    SerializedProperty added = entries.GetArrayElementAtIndex(entries.arraySize - 1);
                    added.FindPropertyRelative(nameof(ObjectSetEntry.Prefab)).objectReferenceValue = go;
                    added.FindPropertyRelative(nameof(ObjectSetEntry.Weight)).floatValue = 1f;
                }
            }

            e.Use();
        }

        private static void CreateSet(ObjectPlacementSettings settings)
        {
            string path = EditorUtility.SaveFilePanelInProject("New Object Set", "NewObjectSet", "asset", "Save the Object Set");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            var set = ScriptableObject.CreateInstance<ObjectSet>();
            if (settings.Prefab != null)
            {
                set.Add(settings.Prefab);
                set.Variation = settings.Variation;
            }

            AssetDatabase.CreateAsset(set, path);
            settings.Set = set;
            settings.Save();
        }
    }
}
