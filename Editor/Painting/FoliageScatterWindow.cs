using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Zones;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>Where a scatter-by-rules run places foliage.</summary>
    public enum FoliageScatterRegionKind
    {
        /// <summary>The whole world.</summary>
        WholeWorld = 0,

        /// <summary>A box in world space (edited with handles in the Scene view).</summary>
        Box = 1,

        /// <summary>A polygon in world XZ with a height range (corners edited with handles in the Scene view).</summary>
        Polygon = 2,

        /// <summary>The shapes of a zone (T-35, ZN-08): polygons and boxes exactly, spheres and hulls by their bounding box.</summary>
        Zone = 3,
    }

    /// <summary>
    /// Scatter by rules (FO-14, T-28): fills a region with a foliage type or set, with filters, clumping and a seed. Running
    /// it again replaces the target's instances in the region (the same seed gives the same result). Scene-view handles
    /// edit the region while the window is open. <i>Tools &gt; Low Poly Worldbuilder &gt; Foliage &gt; Scatter by Rules</i>.
    /// </summary>
    public sealed class FoliageScatterWindow : EditorWindow
    {
        [SerializeField] private FoliageType _type;
        [SerializeField] private FoliageSet _set;
        [SerializeField] private FoliageScatterRegionKind _regionKind = FoliageScatterRegionKind.Box;
        [SerializeField] private FoliageVolumeShape _shape = new FoliageVolumeShape { Size = new Vector3(100f, 200f, 100f) };
        [SerializeField] private FoliageScatterRules _rules = new FoliageScatterRules();
        [SerializeField] private string _zoneId = "";
        private readonly BoxBoundsHandle _boxHandle = new BoxBoundsHandle();
        private FoliagePainter _painter;
        private FoliageVolumeHandles _handles;
        private SerializedObject _serialized;
        private string _status = "";
        private Vector2 _scroll;

        /// <summary>Opens the window.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Foliage/Scatter by Rules", false, 70)]
        public static void Open() => GetWindow<FoliageScatterWindow>("Scatter Foliage");

        private void OnEnable()
        {
            _serialized = new SerializedObject(this);
            SceneView.duringSceneGui += OnSceneGUI;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
            _painter?.Dispose();
            _painter = null;
            _handles?.Dispose();
            _handles = null;
        }

        private void OnGUI()
        {
            _serialized.Update();
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.LabelField("Target", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(_serialized.FindProperty(nameof(_set)), new GUIContent("Foliage Set", "A set scatters each of its types at its share of the type's density."));
            using (new EditorGUI.DisabledScope(_set != null))
            {
                EditorGUILayout.PropertyField(_serialized.FindProperty(nameof(_type)), new GUIContent("Foliage Type", "Used when no set is chosen."));
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Region", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(_serialized.FindProperty(nameof(_regionKind)), new GUIContent("Region"));
            SerializedProperty shape = _serialized.FindProperty(nameof(_shape));
            if (_regionKind == FoliageScatterRegionKind.Box)
            {
                EditorGUILayout.PropertyField(shape.FindPropertyRelative(nameof(FoliageVolumeShape.Center)));
                EditorGUILayout.PropertyField(shape.FindPropertyRelative(nameof(FoliageVolumeShape.Size)));
                if (GUILayout.Button("Centre on Scene View"))
                {
                    CentreOnView();
                }
            }
            else if (_regionKind == FoliageScatterRegionKind.Zone)
            {
                DrawZonePicker();
            }
            else if (_regionKind == FoliageScatterRegionKind.Polygon)
            {
                EditorGUILayout.PropertyField(shape.FindPropertyRelative(nameof(FoliageVolumeShape.Points)), new GUIContent("Corners (world XZ)"), true);
                EditorGUILayout.PropertyField(shape.FindPropertyRelative(nameof(FoliageVolumeShape.MinY)));
                EditorGUILayout.PropertyField(shape.FindPropertyRelative(nameof(FoliageVolumeShape.MaxY)));
                EditorGUILayout.HelpBox("Drag the corner handles in the Scene view. Shift+click on the terrain adds a corner.", MessageType.None);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Rules", EditorStyles.boldLabel);
            SerializedProperty rules = _serialized.FindProperty(nameof(_rules));
            foreach (string name in new[]
                     {
                         nameof(FoliageScatterRules.Seed), nameof(FoliageScatterRules.DensityScale), nameof(FoliageScatterRules.SlopeRange),
                         nameof(FoliageScatterRules.AltitudeRange), nameof(FoliageScatterRules.Clumping), nameof(FoliageScatterRules.ClumpSize),
                     })
            {
                EditorGUILayout.PropertyField(rules.FindPropertyRelative(name));
            }

            SerializedProperty mask = rules.FindPropertyRelative(nameof(FoliageScatterRules.AllowedMaterials));
            mask.longValue = (uint)EditorGUILayout.MaskField(new GUIContent("Allowed Materials", "Palette entries (combined with each type's own mask)."),
                (int)(uint)mask.longValue, MaterialNames());
            _serialized.ApplyModifiedProperties();

            EditorGUILayout.Space();
            AuthoringContext context = WorldTool.FindContext();
            using (new EditorGUI.DisabledScope(context == null || (_type == null && _set == null) || context.IsBusy))
            {
                if (GUILayout.Button("Scatter", GUILayout.Height(28)))
                {
                    Run(context);
                }
            }

            if (context == null)
            {
                EditorGUILayout.HelpBox("Open a World Scene to scatter foliage.", MessageType.Info);
            }

            if (!string.IsNullOrEmpty(_status))
            {
                EditorGUILayout.HelpBox(_status, MessageType.None);
            }

            EditorGUILayout.EndScrollView();
            if (GUI.changed)
            {
                SceneView.RepaintAll();
            }
        }

        private string[] MaterialNames()
        {
            AuthoringContext context = WorldTool.FindContext();
            var names = new string[32];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = i.ToString();
            }

            if (context?.Asset.Palette != null)
            {
                for (int i = 0; i < context.Asset.Palette.Count && i < names.Length; i++)
                {
                    names[i] = i + " " + context.Asset.Palette[i].Name;
                }
            }

            return names;
        }

        private void DrawZonePicker()
        {
            AuthoringContext context = WorldTool.FindContext();
            if (context == null || context.Zones.Zones.Count == 0)
            {
                EditorGUILayout.HelpBox("This world has no zones yet (Tools > Low Poly Worldbuilder > Zones > Zone Tool).", MessageType.Info);
                return;
            }

            var names = new string[context.Zones.Zones.Count];
            int current = 0;
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = context.Zones.Zones[i].Name;
                if (context.Zones.Zones[i].Id == _zoneId)
                {
                    current = i;
                }
            }

            int picked = EditorGUILayout.Popup(new GUIContent("Zone", "Foliage is scattered inside the zone's shapes."), current, names);
            _zoneId = context.Zones.Zones[picked].Id;
        }

        private void Run(AuthoringContext context)
        {
            _painter ??= new FoliagePainter();
            if (_regionKind == FoliageScatterRegionKind.Zone)
            {
                ZoneDefinition zone = context.Zones.Find(_zoneId);
                if (zone == null)
                {
                    _status = "Pick a zone first.";
                    return;
                }

                int inZone = FoliageScatterCommands.ScatterInZone(context, _painter, _type, _set, zone, _rules);
                _status = $"Zone {zone.Name}: placed {inZone:N0} instances in {zone.Shapes.Count} shapes.";
                return;
            }

            FoliageVolumeShape region = _regionKind == FoliageScatterRegionKind.WholeWorld ? null : RegionShape();
            int added = FoliageScatterCommands.Scatter(context, _painter, _type, _set, region, Matrix4x4.identity, _rules);
            _status = $"Removed {_painter.LastScatterRemoved:N0}, placed {added:N0} instances in {_painter.LastScatterMilliseconds / 1000f:0.00} s.";
        }

        private FoliageVolumeShape RegionShape()
        {
            var shape = new FoliageVolumeShape();
            shape.CopyFrom(_shape);
            shape.Kind = _regionKind == FoliageScatterRegionKind.Polygon ? FoliageVolumeKind.Polygon : FoliageVolumeKind.Box;
            return shape;
        }

        private void CentreOnView()
        {
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null)
            {
                Undo.RecordObject(this, "Move Scatter Region");
                _shape.Center = view.pivot;
            }
        }

        private void OnSceneGUI(SceneView view)
        {
            if (_regionKind == FoliageScatterRegionKind.WholeWorld || _regionKind == FoliageScatterRegionKind.Zone)
            {
                return;
            }

            Color color = new Color(0.4f, 1f, 0.5f, 0.9f);
            if (_regionKind == FoliageScatterRegionKind.Box)
            {
                _boxHandle.center = _shape.Center;
                _boxHandle.size = _shape.Size;
                _boxHandle.SetColor(color);
                EditorGUI.BeginChangeCheck();
                _boxHandle.DrawHandle();
                Vector3 moved = Handles.PositionHandle(_shape.Center, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(this, "Edit Scatter Region");
                    _shape.Center = moved != _shape.Center ? moved : _boxHandle.center;
                    _shape.Size = _boxHandle.size;
                    Repaint();
                }

                return;
            }

            _handles ??= new FoliageVolumeHandles();
            if (_handles.PolygonHandles(this, _shape, Matrix4x4.identity, color, WorldTool.FindContext()))
            {
                Repaint();
            }
        }
    }
}
