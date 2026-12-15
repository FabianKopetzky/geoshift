using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Region tool (T-39, ST-14). Click the terrain to place a box or sphere selection, size it with the handles, then use the
    /// panel in the Scene view: duplicate, move, mirror, rotate, scale, delete, fill, copy and paste, or protect the selection.
    /// Foliage, objects and zones inside travel with the terrain when their toggles are on. Every command is one undo step.
    /// </summary>
    public sealed class RegionTool : WorldTool
    {
        private FieldOpRunner _runner;
        private bool _sphere;
        private bool _hasSelection;
        private float3 _center;
        private float3 _half = new float3(8f);
        private float3 _offset = new float3(16f, 0f, 0f);
        private float _yaw;
        private float _scale = 1f;
        private int _fillMaterial = 1;
        private RegionInclude _include = RegionInclude.All;
        private RegionClipboard _clipboard;
        private RegionContents _clipContents;

        /// <inheritdoc/>
        protected override bool UsesDabs => false;

        /// <summary>The current selection, if one was placed.</summary>
        public bool TryGetSelection(out RegionSelection selection)
        {
            selection = _sphere ? RegionSelection.Sphere(_center, _half.x) : RegionSelection.Box(_center, _half);
            return _hasSelection;
        }

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Region", false, 36)]
        public static void Select() => ToolManager.SetActiveTool<RegionTool>();

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
        }

        private static readonly Rect s_Panel = new Rect(10, 10, 270, 360);
        private AuthoringContext _settingsContext;

        /// <inheritdoc/>
        public override bool ShowsBrushSettings => false;

        /// <inheritdoc/>
        public override bool HasSettingsGUI => true;

        /// <inheritdoc/>
        protected override Rect ScenePanelRect => _hasSelection && !Windows.WorldWindow.IsOpen ? s_Panel : Rect.zero;

        /// <inheritdoc/>
        public override void SettingsGUI()
        {
            AuthoringContext context = _settingsContext ?? FindContext();
            if (context == null || !_hasSelection)
            {
                EditorGUILayout.HelpBox("Click the terrain in the Scene view to place a selection.", MessageType.Info);
                return;
            }

            PanelContents(context);
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            _settingsContext = context;
            if (context == null)
            {
                return;
            }

            // The panel is drawn first so its buttons get the click; a click elsewhere on the panel is ignored (the old
            // order moved the selection to the terrain behind the panel instead).
            if (_hasSelection && !Windows.WorldWindow.IsOpen)
            {
                DrawPanel(context, view);
                if (e.type == EventType.Used)
                {
                    return;
                }
            }

            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && GUIUtility.hotControl == 0 && HasCursorHit && !e.shift &&
                !ScenePanelRect.Contains(e.mousePosition))
            {
                _center = CursorHit.Position;
                _hasSelection = true;
                e.Use();
            }

            if (!_hasSelection && !Windows.WorldWindow.IsOpen)
            {
                Handles.BeginGUI();
                GUI.Label(new Rect(10, 10, 360, 20), "Region: click the terrain to place a selection", EditorStyles.helpBox);
                Handles.EndGUI();
                return;
            }

            if (_hasSelection)
            {
                DrawSelection();
            }
        }

        private void DrawSelection()
        {
            Handles.color = new Color(0.3f, 0.8f, 1f, 1f);
            if (_sphere)
            {
                Handles.DrawWireDisc(_center, Vector3.up, _half.x);
                Handles.DrawWireDisc(_center, Vector3.right, _half.x);
                Handles.DrawWireDisc(_center, Vector3.forward, _half.x);
            }
            else
            {
                Handles.DrawWireCube(_center, _half * 2f);
            }

            EditorGUI.BeginChangeCheck();
            Vector3 c = Handles.PositionHandle(_center, Quaternion.identity);
            Vector3 s = Handles.ScaleHandle((Vector3)(_half * 2f), c, Quaternion.identity, HandleUtility.GetHandleSize(c) * 1.2f) * 0.5f;
            if (EditorGUI.EndChangeCheck())
            {
                _center = c;
                _half = _sphere ? new float3(math.max(0.5f, s.x)) : math.max(new float3(s.x, s.y, s.z), 0.5f);
            }
        }

        private void DrawPanel(AuthoringContext context, SceneView view)
        {
            Handles.BeginGUI();
            GUILayout.BeginArea(s_Panel, "Region", GUI.skin.window);
            PanelContents(context);
            GUILayout.EndArea();
            Handles.EndGUI();
        }

        private void PanelContents(AuthoringContext context)
        {
            _sphere = GUILayout.Toggle(_sphere, "Sphere (off: box)");
            if (_sphere)
            {
                _half = new float3(EditorGUILayout.FloatField("Radius", _half.x));
            }
            else
            {
                _half = EditorGUILayout.Vector3Field("Half size", _half);
            }

            _include.Foliage = GUILayout.Toggle(_include.Foliage, "With foliage");
            _include.Objects = GUILayout.Toggle(_include.Objects, "With objects");
            _include.Zones = GUILayout.Toggle(_include.Zones, "With zones");
            _offset = EditorGUILayout.Vector3Field("Offset", _offset);
            _yaw = EditorGUILayout.FloatField("Rotate (deg)", _yaw);
            _scale = EditorGUILayout.FloatField("Scale", _scale);
            _fillMaterial = EditorGUILayout.IntField("Fill material", _fillMaterial);
            _runner ??= new FieldOpRunner(Scope);
            TryGetSelection(out RegionSelection sel);
            RegionPlacement place = Placement(sel);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Duplicate"))
            {
                RegionCommands.Copy(context, _runner, Scope, sel, place, _include, "Duplicate Region");
            }

            if (GUILayout.Button("Move"))
            {
                RegionCommands.Move(context, _runner, Scope, sel, place, _include);
                _center += _offset;
            }

            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Mirror X"))
            {
                RegionCommands.Copy(context, _runner, Scope, sel, RegionPlacement.Mirror(sel, 0), _include, "Mirror Region");
            }

            if (GUILayout.Button("Mirror Z"))
            {
                RegionCommands.Copy(context, _runner, Scope, sel, RegionPlacement.Mirror(sel, 2), _include, "Mirror Region");
            }

            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Delete"))
            {
                RegionCommands.Delete(context, _runner, sel, _include);
            }

            if (GUILayout.Button("Fill"))
            {
                RegionCommands.Fill(context, _runner, sel, _fillMaterial);
            }

            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Copy"))
            {
                _clipboard?.Dispose();
                _clipboard = RegionClipboard.Capture(context.Field, sel, Scope);
                _clipContents = RegionTransfer.Capture(context, sel, _include.Foliage, _include.Objects, _include.Zones);
            }

            GUI.enabled = _clipboard != null && HasCursorHit;
            if (GUILayout.Button("Paste at cursor"))
            {
                Paste(context);
            }

            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (GUILayout.Button("Protect selection"))
            {
                ProtectionVolume v = _sphere ? ProtectionVolume.Sphere(_center, _half.x) : ProtectionVolume.Box(_center, quaternion.identity, _half);
                context.Protection.Add("Region " + (context.Protection.Entries.Count + 1), v);
            }

            if (GUI.changed)
            {
                SceneView.RepaintAll();
            }
        }

        private RegionPlacement Placement(in RegionSelection sel)
        {
            RegionPlacement p = RegionPlacement.InPlace(sel);
            p.Center = _center + _offset;
            p.Rotation = math.mul(sel.Rotation, quaternion.RotateY(math.radians(_yaw)));
            p.Scale = new float3(_scale);
            return p;
        }

        private void Paste(AuthoringContext context)
        {
            RegionSelection src = _clipContents.Source;
            RegionPlacement p = RegionPlacement.InPlace(src);
            p.Center = CursorHit.Position + new float3(0f, _half.y * 0.5f, 0f);
            FieldUndoStack stack = FieldUndoStack.Of(context);
            stack.BeginRecording();
            _runner.Apply(context.Field, RegionPasteOp.Create(_clipboard, p), context.Extent, FieldOpSettings.Default, stack);
            stack.EndRecording("Paste Region");
        }

        /// <inheritdoc/>
        protected override void OnDisable()
        {
            base.OnDisable();
            _clipboard?.Dispose();
            _clipboard = null;
            _runner?.Dispose();
            _runner = null;
        }
    }
}
