using System;
using System.Collections.Generic;
using System.Linq;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Zones
{
    /// <summary>
    /// The zone list and property inspector (T-34, ZN-05), built with UI Toolkit. The list filters by name, tag and text
    /// values, supports multi-select and isolate; the inspector edits the selected zones (name, colour, priority, feather,
    /// parent, tags, shapes) and one row per schema property with a "set" toggle (unset inherits from the parent zone,
    /// then the schema default). Several selected zones are edited together. Every change is one undo step.
    /// </summary>
    public sealed class ZoneWindow : EditorWindow
    {
        private AuthoringContext _context;
        private ZoneUndoStack _stack;
        private ListView _list;
        private VisualElement _details;
        private Label _status;
        private readonly List<ZoneDefinition> _shown = new List<ZoneDefinition>();
        private int _seenVersion = -1;
        private string _detailsKey = "";
        private bool _ownChange;
        private bool _syncingSelection;

        /// <summary>Opens the window.</summary>
        [MenuItem("Window/Low Poly Worldbuilder/Zones")]
        public static ZoneWindow Open()
        {
            var window = GetWindow<ZoneWindow>("Zones");
            window.minSize = new Vector2(420f, 300f);
            return window;
        }

        private void CreateGUI()
        {
            VisualElement root = rootVisualElement;
            root.style.flexDirection = FlexDirection.Column;

            var bar = new UnityEditor.UIElements.Toolbar();
            var search = new ToolbarSearchField { value = ZoneSession.instance.Filter, tooltip = "Filter by name, tag or text value." };
            search.style.flexGrow = 1;
            search.RegisterValueChangedCallback(e =>
            {
                ZoneSession.instance.Filter = e.newValue;
                RefreshList();
            });
            bar.Add(search);
            bar.Add(new ToolbarButton(() => StartDrawing(ZoneShapeKind.Polygon)) { text = "+ Polygon", tooltip = "Draw a polygon zone on the terrain with the Zone tool." });
            bar.Add(new ToolbarButton(() => StartDrawing(ZoneShapeKind.Box)) { text = "+ Box", tooltip = "Place a box (caves, interiors)." });
            bar.Add(new ToolbarButton(() => StartDrawing(ZoneShapeKind.Sphere)) { text = "+ Sphere" });
            bar.Add(new ToolbarButton(() => StartDrawing(ZoneShapeKind.Hull)) { text = "+ Hull", tooltip = "Convex hull of at least four points." });
            root.Add(bar);

            var bar2 = new UnityEditor.UIElements.Toolbar();
            var isolate = new ToolbarToggle { text = "Isolate", value = ZoneSession.instance.Isolate, tooltip = "Draw only the selected zones in the Scene view." };
            isolate.RegisterValueChangedCallback(e => ZoneSession.instance.Isolate = e.newValue);
            bar2.Add(isolate);
            var overlay = new ToolbarToggle { text = "Show zones", value = ZoneSession.instance.ShowOverlay, tooltip = "Draw the zones in the Scene view (the eye in each row hides single zones)." };
            overlay.RegisterValueChangedCallback(e => ZoneSession.instance.ShowOverlay = e.newValue);
            bar2.Add(overlay);
            var labels = new ToolbarToggle { text = "Labels", value = ZoneSession.instance.ShowLabels };
            labels.RegisterValueChangedCallback(e => ZoneSession.instance.ShowLabels = e.newValue);
            bar2.Add(labels);
            bar2.Add(new ToolbarButton(DuplicateSelected) { text = "Duplicate" });
            bar2.Add(new ToolbarButton(DeleteSelected) { text = "Delete" });
            bar2.Add(new ToolbarButton(FrameSelected) { text = "Frame" });
            root.Add(bar2);

            _status = new Label { style = { paddingLeft = 6, paddingTop = 2, opacity = 0.75f } };
            root.Add(_status);

            var split = new TwoPaneSplitView(0, 190f, TwoPaneSplitViewOrientation.Horizontal) { style = { flexGrow = 1 } };
            _list = new ListView
            {
                selectionType = SelectionType.Multiple,
                fixedItemHeight = 22f,
                makeItem = MakeRow,
                bindItem = BindRow,
                itemsSource = _shown,
            };
            _list.selectionChanged += _ => OnListSelection();
            split.Add(_list);
            _details = new ScrollView();
            _details.style.paddingLeft = 6;
            _details.style.paddingRight = 6;
            split.Add(_details);
            root.Add(split);

            root.schedule.Execute(Poll).Every(250);
            ZoneSession.instance.Changed += OnSessionChanged;
            Poll();
        }

        private void OnDisable()
        {
            ZoneSession.instance.Changed -= OnSessionChanged;
            Bind(null);
        }

        private static void StartDrawing(ZoneShapeKind kind)
        {
            ToolManager.SetActiveTool<ZoneTool>();
            ZoneSession.instance.DrawKind = kind;
            ZoneTool.Mode = ZoneToolMode.Draw;
            if (SceneView.lastActiveSceneView != null)
            {
                SceneView.lastActiveSceneView.Focus();
            }
        }

        private void Poll()
        {
            AuthoringContext context = WorldTool.FindContext();
            if (context != _context)
            {
                Bind(context);
            }

            if (_context != null && _context.Zones.Version != _seenVersion)
            {
                _seenVersion = _context.Zones.Version;
                ZoneSession.instance.Prune(_context.Zones);
                RefreshList();
                RebuildDetails(false);
            }
            else if (_context == null && _seenVersion != -2)
            {
                _seenVersion = -2;
                RefreshList();
                RebuildDetails(true);
            }
        }

        private void Bind(AuthoringContext context)
        {
            if (_stack != null)
            {
                _stack.Changed -= OnStackChanged;
                _stack = null;
            }

            _context = context;
            if (context != null)
            {
                _stack = ZoneUndoStack.Of(context);
                _stack.Changed += OnStackChanged;
            }

            _seenVersion = -1;
            _detailsKey = "";
        }

        private void OnStackChanged()
        {
            // An undo or redo replaced the definitions: rebuild everything. Our own edits only refresh the list.
            if (!_ownChange)
            {
                _detailsKey = "";
            }
        }

        private void OnSessionChanged()
        {
            if (_list == null || _context == null)
            {
                return;
            }

            if (!_syncingSelection)
            {
                SelectInList();
            }

            RebuildDetails(false);
        }

        // ---------------------------------------------------------------- list

        private VisualElement MakeRow()
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            var eye = new Toggle { name = "eye", tooltip = "Show this zone in the Scene view.", style = { marginRight = 4 } };
            eye.RegisterValueChangedCallback(e =>
            {
                if (row.userData is string id)
                {
                    ZoneSession.instance.SetHidden(id, !e.newValue);
                }
            });
            row.Add(eye);
            var swatch = new VisualElement { name = "swatch", style = { width = 12, height = 12, marginRight = 6 } };
            row.Add(swatch);
            row.Add(new Label { name = "name", style = { flexGrow = 1, overflow = Overflow.Hidden } });
            row.Add(new Label { name = "meta", style = { opacity = 0.6f, marginRight = 4 } });
            return row;
        }

        private void BindRow(VisualElement row, int index)
        {
            if (index < 0 || index >= _shown.Count)
            {
                return;
            }

            ZoneDefinition z = _shown[index];
            row.userData = z.Id;
            row.Q<Toggle>("eye").SetValueWithoutNotify(!ZoneSession.instance.IsHidden(z.Id));
            row.Q<VisualElement>("swatch").style.backgroundColor = z.Color;
            row.Q<Label>("name").text = string.IsNullOrEmpty(z.ParentId) ? z.Name : "↳ " + z.Name;
            row.Q<Label>("meta").text = "P" + z.Priority + " · " + z.Shapes.Count + (z.Shapes.Count == 1 ? " shape" : " shapes");
        }

        private void RefreshList()
        {
            if (_list == null)
            {
                return;
            }

            _shown.Clear();
            if (_context != null)
            {
                string filter = ZoneSession.instance.Filter;
                foreach (ZoneDefinition z in OrderedForList(_context.Zones))
                {
                    if (ZoneSession.Matches(z, filter))
                    {
                        _shown.Add(z);
                    }
                }
            }

            _list.RefreshItems();
            SelectInList();
            _status.text = _context == null
                ? "Open a World Scene to edit zones."
                : _context.Zones.Zones.Count + " zones" + (_shown.Count != _context.Zones.Zones.Count ? " (" + _shown.Count + " shown)" : "") +
                  (_context.Zones.IsDirty ? " · unsaved (saved with the scene)" : "");
        }

        // Parents first, children right after them, so nesting reads as a tree.
        private static List<ZoneDefinition> OrderedForList(ZoneSet set)
        {
            var done = new HashSet<string>();
            var result = new List<ZoneDefinition>();

            void Add(ZoneDefinition z, int depth)
            {
                if (depth > 32 || !done.Add(z.Id))
                {
                    return;
                }

                result.Add(z);
                foreach (ZoneDefinition child in set.Zones)
                {
                    if (child.ParentId == z.Id)
                    {
                        Add(child, depth + 1);
                    }
                }
            }

            foreach (ZoneDefinition z in set.Zones)
            {
                if (string.IsNullOrEmpty(z.ParentId) || set.Find(z.ParentId) == null)
                {
                    Add(z, 0);
                }
            }

            foreach (ZoneDefinition z in set.Zones)
            {
                Add(z, 0);
            }

            return result;
        }

        private void SelectInList()
        {
            if (_list == null)
            {
                return;
            }

            var indices = new List<int>();
            for (int i = 0; i < _shown.Count; i++)
            {
                if (ZoneSession.instance.IsSelected(_shown[i].Id))
                {
                    indices.Add(i);
                }
            }

            _syncingSelection = true;
            _list.SetSelectionWithoutNotify(indices);
            _syncingSelection = false;
        }

        private void OnListSelection()
        {
            if (_syncingSelection)
            {
                return;
            }

            _syncingSelection = true;
            ZoneSession.instance.Select(_list.selectedIndices.Where(i => i >= 0 && i < _shown.Count).Select(i => _shown[i].Id).ToList());
            _syncingSelection = false;
            RebuildDetails(true);
        }

        // ---------------------------------------------------------------- commands

        private List<string> Ids() => new List<string>(ZoneSession.instance.Selected);

        private void DuplicateSelected()
        {
            if (_context == null || ZoneSession.instance.Selected.Count == 0)
            {
                return;
            }

            ZoneSession.instance.Select(ZoneEditing.Duplicate(_context, Ids()));
        }

        private void DeleteSelected()
        {
            if (_context == null || ZoneSession.instance.Selected.Count == 0)
            {
                return;
            }

            ZoneEditing.Delete(_context, Ids());
            ZoneSession.instance.Select((ZoneDefinition)null);
        }

        private void FrameSelected()
        {
            if (_context == null)
            {
                return;
            }

            bool any = false;
            Bounds total = default;
            foreach (string id in ZoneSession.instance.Selected)
            {
                ZoneDefinition z = _context.Zones.Find(id);
                if (z != null && ZoneEditing.TryGetBounds(z, out Bounds b))
                {
                    if (!any)
                    {
                        total = b;
                        any = true;
                    }
                    else
                    {
                        total.Encapsulate(b);
                    }
                }
            }

            if (any && SceneView.lastActiveSceneView != null)
            {
                SceneView.lastActiveSceneView.Frame(total, false);
            }
        }

        private void Apply(string undoName, string mergeKey, Action<ZoneDefinition> change)
        {
            if (_context == null)
            {
                return;
            }

            _ownChange = true;
            try
            {
                ZoneEditing.Modify(_context, undoName, ZoneSession.instance.Selected, change, mergeKey);
            }
            finally
            {
                _ownChange = false;
            }

            _seenVersion = _context.Zones.Version;
            RefreshList();
            SceneView.RepaintAll();
        }

        // ---------------------------------------------------------------- details

        private void RebuildDetails(bool force)
        {
            if (_details == null)
            {
                return;
            }

            string key = DetailsKey();
            if (!force && key == _detailsKey)
            {
                return;
            }

            _detailsKey = key;
            _details.Clear();
            if (_context == null)
            {
                return;
            }

            ZoneSet set = _context.Zones;
            var selected = new List<ZoneDefinition>();
            foreach (string id in ZoneSession.instance.Selected)
            {
                ZoneDefinition z = set.Find(id);
                if (z != null)
                {
                    selected.Add(z);
                }
            }

            if (selected.Count == 0)
            {
                _details.Add(new Label("Select a zone, or draw one with the buttons above (Tools > Low Poly Worldbuilder > Zones > Zone Tool).") { style = { whiteSpace = WhiteSpace.Normal, marginTop = 6 } });
                AddSchemaHint(set);
                return;
            }

            ZoneDefinition first = selected[0];
            bool multi = selected.Count > 1;
            _details.Add(new Label(multi ? selected.Count + " zones selected: changes apply to all." : "Zone") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 6 } });
            if (!multi)
            {
                var name = new TextField("Name") { value = first.Name };
                name.RegisterValueChangedCallback(e => Apply("Rename Zone", "name", z => z.Name = e.newValue));
                _details.Add(name);
            }

            var color = new ColorField("Colour") { value = first.Color };
            color.RegisterValueChangedCallback(e => Apply("Zone Colour", "color", z => z.Color = e.newValue));
            _details.Add(color);

            var priority = new IntegerField("Priority") { value = first.Priority, tooltip = "Higher wins where zones overlap." };
            priority.RegisterValueChangedCallback(e => Apply("Zone Priority", "priority", z => z.Priority = e.newValue));
            _details.Add(priority);

            var feather = new FloatField("Feather (m)") { value = first.Feather, tooltip = "Width of the band inside the border where the zone fades in. 0 is a hard border." };
            feather.RegisterValueChangedCallback(e => Apply("Zone Feather", "feather", z => z.Feather = Mathf.Max(0f, e.newValue)));
            _details.Add(feather);

            if (!multi)
            {
                AddParentField(set, first);
            }

            var tags = new TextField("Tags") { value = string.Join(", ", first.Tags), tooltip = "Comma separated." };
            tags.RegisterValueChangedCallback(e => Apply("Zone Tags", "tags", z =>
            {
                z.Tags = e.newValue.Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
            }));
            _details.Add(tags);

            if (!multi)
            {
                AddShapes(first);
            }

            AddProperties(set, selected);
        }

        private string DetailsKey()
        {
            if (_context == null)
            {
                return "none";
            }

            var sb = new System.Text.StringBuilder();
            sb.Append(_context.GetHashCode()).Append('|');
            foreach (string id in ZoneSession.instance.Selected)
            {
                ZoneDefinition z = _context.Zones.Find(id);
                sb.Append(id).Append(':').Append(z != null ? z.Shapes.Count : -1).Append(';');
            }

            sb.Append('|').Append(_context.Zones.Properties.Count).Append('|').Append(_context.Zones.Zones.Count);
            return sb.ToString();
        }

        private void AddSchemaHint(ZoneSet set)
        {
            if (set.Properties.Count > 0 || _context == null)
            {
                return;
            }

            var box = new VisualElement { style = { marginTop = 8 } };
            box.Add(new Label("This world has no zone schema, so zones carry no properties.") { style = { whiteSpace = WhiteSpace.Normal } });
            box.Add(new Button(CreateSchema) { text = "Create Zone Schema (starter template)" });
            _details.Add(box);
        }

        private void CreateSchema()
        {
            WorldAsset asset = _context.Asset;
            string assetPath = AssetDatabase.GetAssetPath(asset);
            string folder = string.IsNullOrEmpty(assetPath) ? "Assets" : System.IO.Path.GetDirectoryName(assetPath).Replace('\\', '/');
            string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + asset.name + " ZoneSchema.asset");
            var schema = ScriptableObject.CreateInstance<ZoneSchema>();
            schema.ApplyStarterTemplate();
            AssetDatabase.CreateAsset(schema, path);
            Undo.RecordObject(asset, "Assign Zone Schema");
            asset.ZoneSchema = schema;
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            _context.Zones.SyncSchema(schema);
            _context.Zones.MarkChanged();
            EditorGUIUtility.PingObject(schema);
            _detailsKey = "";
        }

        private void AddParentField(ZoneSet set, ZoneDefinition zone)
        {
            var choices = new List<string> { "(none)" };
            var ids = new List<string> { "" };
            foreach (ZoneDefinition other in set.Zones)
            {
                if (other != zone)
                {
                    choices.Add(other.Name);
                    ids.Add(other.Id);
                }
            }

            int current = Mathf.Max(0, ids.IndexOf(zone.ParentId));
            var parent = new DropdownField("Parent", choices, current) { tooltip = "Nesting: a child zone inherits unset properties from its parent." };
            parent.RegisterValueChangedCallback(_ =>
            {
                string newParent = ids[parent.index];
                if (!ZoneEditing.SetParent(_context, zone.Id, newParent))
                {
                    parent.SetValueWithoutNotify(choices[Mathf.Max(0, ids.IndexOf(zone.ParentId))]);
                    _status.text = "A zone cannot be nested inside itself or its own child.";
                }
                else
                {
                    _seenVersion = -1;
                }
            });
            _details.Add(parent);
        }

        private void AddShapes(ZoneDefinition zone)
        {
            _details.Add(new Label("Shapes") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 8 } });
            for (int i = 0; i < zone.Shapes.Count; i++)
            {
                int index = i;
                ZoneShape s = zone.Shapes[i];
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
                row.Add(new Label(Describe(s)) { style = { flexGrow = 1 } });
                row.Add(new Button(() =>
                {
                    ZoneEditing.RemoveShape(_context, zone, index);
                    _seenVersion = -1;
                }) { text = "Remove" });
                _details.Add(row);
                if (s.Kind == ZoneShapeKind.Polygon)
                {
                    var range = new Vector2Field("Y range") { value = new Vector2(s.MinY, s.MaxY) };
                    range.RegisterValueChangedCallback(e => ModifyShape(zone, index, "Zone Height Range", "yrange" + index, sh =>
                    {
                        sh.MinY = Mathf.Min(e.newValue.x, e.newValue.y);
                        sh.MaxY = Mathf.Max(e.newValue.x, e.newValue.y);
                    }));
                    _details.Add(range);
                }
                else if (s.Kind == ZoneShapeKind.Box)
                {
                    var size = new Vector3Field("Size") { value = (Vector3)s.Size };
                    size.RegisterValueChangedCallback(e => ModifyShape(zone, index, "Zone Box Size", "size" + index, sh => sh.Size = math.max((float3)e.newValue, 0.5f)));
                    _details.Add(size);
                    var yaw = new FloatField("Yaw (°)") { value = s.YawDegrees };
                    yaw.RegisterValueChangedCallback(e => ModifyShape(zone, index, "Zone Box Yaw", "yaw" + index, sh => sh.YawDegrees = e.newValue));
                    _details.Add(yaw);
                }
                else if (s.Kind == ZoneShapeKind.Sphere)
                {
                    var radius = new FloatField("Radius") { value = s.Radius };
                    radius.RegisterValueChangedCallback(e => ModifyShape(zone, index, "Zone Sphere Radius", "radius" + index, sh => sh.Radius = Mathf.Max(0.5f, e.newValue)));
                    _details.Add(radius);
                }
            }
        }

        private void ModifyShape(ZoneDefinition zone, int index, string undoName, string mergeKey, Action<ZoneShape> change)
        {
            string id = zone.Id;
            _ownChange = true;
            try
            {
                ZoneUndoStack.Of(_context).Edit(undoName, mergeKey + id, set =>
                {
                    ZoneDefinition live = set.Find(id);
                    if (live != null && index < live.Shapes.Count)
                    {
                        change(live.Shapes[index]);
                        live.Shapes[index].Prepare();
                    }
                });
            }
            finally
            {
                _ownChange = false;
            }

            _seenVersion = _context.Zones.Version;
            SceneView.RepaintAll();
        }

        private static string Describe(ZoneShape s)
        {
            switch (s.Kind)
            {
                case ZoneShapeKind.Polygon:
                    return "Polygon, " + s.Points.Length + " points";
                case ZoneShapeKind.Box:
                    return "Box " + s.Size.x.ToString("0.#") + " × " + s.Size.y.ToString("0.#") + " × " + s.Size.z.ToString("0.#") + " m";
                case ZoneShapeKind.Sphere:
                    return "Sphere, radius " + s.Radius.ToString("0.#") + " m";
                default:
                    return "Hull, " + s.HullPoints.Length + " points";
            }
        }

        // ---------------------------------------------------------------- schema-driven properties

        private void AddProperties(ZoneSet set, List<ZoneDefinition> selected)
        {
            if (set.Properties.Count == 0)
            {
                AddSchemaHint(set);
                return;
            }

            _details.Add(new Label("Properties") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 8 } });
            var inheritIndex = new ZoneIndex(set);
            ZoneDefinition first = selected[0];
            foreach (ZonePropertyDefinition def in set.Properties)
            {
                AddProperty(def, first, inheritIndex);
            }
        }

        private void AddProperty(ZonePropertyDefinition def, ZoneDefinition first, ZoneIndex inherited)
        {
            string key = def.Key;
            bool isSet = first.Values.ContainsKey(key);
            ZoneDefinition liveFirst = inherited.GetZoneById(first.Id);
            ZoneValue shown = isSet ? first.Values[key] : (liveFirst != null ? inherited.GetZoneValue(liveFirst, key) : def.DefaultValue);

            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            var toggle = new Toggle { value = isSet, tooltip = "Set on this zone. Off: inherited from the parent zone, then the schema default." };
            row.Add(toggle);
            string label = string.IsNullOrEmpty(def.Unit) ? key : key + " (" + def.Unit + ")";
            VisualElement field = MakeField(def, label, shown, value => ApplyValue(key, value));
            field.style.flexGrow = 1;
            field.SetEnabled(isSet);
            row.Add(field);
            toggle.RegisterValueChangedCallback(e =>
            {
                field.SetEnabled(e.newValue);
                if (e.newValue)
                {
                    ApplyValue(key, shown);
                }
                else
                {
                    _ownChange = true;
                    ZoneEditing.SetValue(_context, ZoneSession.instance.Selected, key, null);
                    _ownChange = false;
                    _seenVersion = _context.Zones.Version;
                }
            });
            _details.Add(row);
        }

        private void ApplyValue(string key, ZoneValue value)
        {
            _ownChange = true;
            try
            {
                ZoneEditing.SetValue(_context, ZoneSession.instance.Selected, key, value);
            }
            finally
            {
                _ownChange = false;
            }

            _seenVersion = _context.Zones.Version;
            SceneView.RepaintAll();
        }

        private static VisualElement MakeField(ZonePropertyDefinition def, string label, ZoneValue value, Action<ZoneValue> changed)
        {
            switch (def.Type)
            {
                case ZonePropertyType.Float:
                    if (def.HasRange)
                    {
                        var slider = new Slider(label, def.Min, def.Max) { value = Mathf.Clamp(value.X, def.Min, def.Max), showInputField = true };
                        slider.RegisterValueChangedCallback(e => changed(ZoneValue.FromFloat(e.newValue)));
                        return slider;
                    }

                    var f = new FloatField(label) { value = value.X };
                    f.RegisterValueChangedCallback(e => changed(ZoneValue.FromFloat(e.newValue)));
                    return f;

                case ZonePropertyType.Int:
                    if (def.HasRange)
                    {
                        var slider = new SliderInt(label, (int)def.Min, (int)def.Max) { value = Mathf.RoundToInt(Mathf.Clamp(value.X, def.Min, def.Max)), showInputField = true };
                        slider.RegisterValueChangedCallback(e => changed(ZoneValue.FromInt(e.newValue)));
                        return slider;
                    }

                    var i = new IntegerField(label) { value = Mathf.RoundToInt(value.X) };
                    i.RegisterValueChangedCallback(e => changed(ZoneValue.FromInt(e.newValue)));
                    return i;

                case ZonePropertyType.Bool:
                    var b = new Toggle(label) { value = value.X > 0.5f };
                    b.RegisterValueChangedCallback(e => changed(ZoneValue.FromBool(e.newValue)));
                    return b;

                case ZonePropertyType.Color:
                    var c = new ColorField(label) { value = value.AsColor };
                    c.RegisterValueChangedCallback(e => changed(ZoneValue.FromColor(e.newValue)));
                    return c;

                case ZonePropertyType.Enum:
                    var options = new List<string>(def.EnumOptions ?? Array.Empty<string>());
                    if (options.Count == 0)
                    {
                        options.Add("(no options)");
                    }

                    var d = new DropdownField(label, options, Mathf.Clamp((int)value.X, 0, options.Count - 1));
                    d.RegisterValueChangedCallback(e => changed(ZoneValue.FromInt(d.index)));
                    return d;

                case ZonePropertyType.Custom:
                    var custom = new FloatField(label + " [" + def.CustomTypeId + "]") { value = value.X, tooltip = "Custom type: edited as a number here." };
                    custom.RegisterValueChangedCallback(e => changed(new ZoneValue { X = e.newValue, Text = value.Text }));
                    return custom;

                default:
                    var t = new TextField(label) { value = value.Text ?? "" };
                    t.RegisterValueChangedCallback(e => changed(ZoneValue.FromString(e.newValue)));
                    return t;
            }
        }
    }
}
