using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Objects;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Editor.Zones;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>
    /// The World window (UX-01, T-42): every world tool and setting in one dockable window instead of Scene view overlays.
    /// A tab rail on the left (Overview, Terrain, Materials, Foliage, Objects, Zones, Map, Bake, Debug) with icons; each
    /// tool tab shows its tools as grouped icon tiles, the active one highlighted, and the active tool's settings below.
    /// An "active tool" card under the header always says what is active; clicking a tile switches tools, clicking the
    /// active tile (or Esc in the Scene view) leaves it. While the window is open the tool overlays stay hidden; closed,
    /// they are the fallback (DECISIONS.md T42-1).
    /// </summary>
    public sealed class WorldWindow : EditorWindow
    {
        private const string TabKey = "LPW.WorldWindow.Tab";
        private static int s_OpenCount;
        private static readonly Dictionary<Type, EditorWindow> s_Hosted = new Dictionary<Type, EditorWindow>();

        private readonly List<Tab> _tabs = new List<Tab>();
        private readonly List<(Type Tool, VisualElement Tile)> _tiles = new List<(Type, VisualElement)>();
        private readonly List<Overlay> _overlays = new List<Overlay>();
        private VisualElement _rail;
        private VisualElement _content;
        private VisualElement _activeCard;
        private VisualElement _activeIcon;
        private Label _activeName;
        private Label _activeHint;
        private Label _title;
        private Label _status;
        private Button _save;
        private Label _stats;
        private int _tab;
        private VisualElement _brushContent;
        private VisualElement _foliageContent;
        private VisualElement _objectContent;
        private VisualElement _zoneContent;
        private VisualElement _viewContent;
        private VisualElement _streamingContent;
        private Vector2 _imguiScroll;
        private VisualElement _settingsCard;
        private bool _scrollToSettings;

        /// <summary>True while a World window is open: the tool overlays hide then.</summary>
        public static bool IsOpen => s_OpenCount > 0;

        /// <summary>Opens the window.</summary>
        [MenuItem("Tools/Geoshift/World", false, 0)]
        [MenuItem("Window/Geoshift/World", false, 0)]
        public static void Open()
        {
            var window = GetWindow<WorldWindow>();
            window.titleContent = new GUIContent(UiText.World.Title);
            window.minSize = new Vector2(300f, 360f);
        }

        /// <summary>The tab a tool belongs to (its index in the rail), or -1 for tools the window does not list.</summary>
        public int TabOf(Type tool)
        {
            for (int i = 0; i < _tabs.Count; i++)
            {
                foreach (Group g in _tabs[i].Groups)
                {
                    foreach (Entry e in g.Entries)
                    {
                        if (e.Tool != null && e.Tool == tool)
                        {
                            return i;
                        }
                    }
                }
            }

            return -1;
        }

        private void OnEnable()
        {
            s_OpenCount++;
            ToolManager.activeToolChanged += OnToolChanged;
            SceneView.RepaintAll();
        }

        private void OnDisable()
        {
            s_OpenCount = Math.Max(0, s_OpenCount - 1);
            ToolManager.activeToolChanged -= OnToolChanged;
            foreach (Overlay overlay in _overlays)
            {
                overlay.OnWillBeDestroyed();
            }

            _overlays.Clear();
            SceneView.RepaintAll();
        }

        private void CreateGUI()
        {
            DefineTabs();
            VisualElement root = rootVisualElement;
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(PackagePaths.GetToolPath("Editor/Windows/WorldWindow.uss"));
            if (sheet != null)
            {
                root.styleSheets.Add(sheet);
            }

            var frame = new VisualElement();
            frame.AddToClassList("lpw-root");
            if (!EditorGUIUtility.isProSkin)
            {
                frame.AddToClassList("lpw-light");
            }

            root.Add(frame);
            frame.Add(CreateHeader());
            frame.Add(CreateActiveCard());

            var body = new VisualElement();
            body.AddToClassList("lpw-body");
            frame.Add(body);
            _rail = new VisualElement();
            _rail.AddToClassList("lpw-rail");
            body.Add(_rail);
            for (int i = 0; i < _tabs.Count; i++)
            {
                int index = i;
                var tab = new VisualElement { tooltip = _tabs[i].Label };
                tab.AddToClassList("lpw-rail-tab");
                tab.Add(LpwIcons.Create(_tabs[i].Icon, 20f));
                var dot = new VisualElement();
                dot.AddToClassList("lpw-rail-tab__dot");
                tab.Add(dot);
                tab.RegisterCallback<ClickEvent>(_ => Select(index));
                _rail.Add(tab);
            }

            _content = new VisualElement();
            _content.AddToClassList("lpw-content");
            body.Add(_content);

            int start = SessionState.GetInt(TabKey, 0);
            int toolTab = TabOf(ToolManager.activeToolType);
            Select(toolTab >= 0 ? toolTab : Mathf.Clamp(start, 0, _tabs.Count - 1));
            root.schedule.Execute(UpdateStatus).Every(400);
            UpdateStatus();
        }

        private VisualElement CreateHeader()
        {
            var header = new VisualElement();
            header.AddToClassList("lpw-header");
            header.Add(LpwIcons.Create("terrain", 18f));
            _title = new Label(UiText.World.Title);
            _title.AddToClassList("lpw-header__title");
            header.Add(_title);
            header.Add(Spacer());
            _status = new Label();
            _status.AddToClassList("lpw-chip");
            header.Add(_status);
            _save = new Button(SaveAll) { tooltip = UiText.World.SaveTooltip };
            _save.AddToClassList("lpw-button");
            _save.Add(LpwIcons.Create("save", 14f));
            _save.Add(new Label(UiText.World.Save));
            header.Add(_save);
            return header;
        }

        private VisualElement CreateActiveCard()
        {
            _activeCard = new VisualElement { tooltip = UiText.World.ToolHint };
            _activeCard.AddToClassList("lpw-active");
            _activeCard.RegisterCallback<ClickEvent>(_ =>
            {
                int tab = TabOf(ToolManager.activeToolType);
                if (tab >= 0)
                {
                    Select(tab);
                }
            });
            _activeIcon = new VisualElement();
            _activeCard.Add(_activeIcon);
            var text = new VisualElement();
            text.AddToClassList("lpw-active__text");
            _activeName = new Label();
            _activeName.AddToClassList("lpw-active__name");
            _activeHint = new Label();
            _activeHint.AddToClassList("lpw-active__hint");
            text.Add(_activeName);
            text.Add(_activeHint);
            _activeCard.Add(text);
            var leave = new Button(LeaveTool) { text = "✕", tooltip = UiText.World.ToolHint };
            leave.AddToClassList("lpw-active__leave");
            _activeCard.Add(leave);
            return _activeCard;
        }

        private void Select(int index)
        {
            _tab = index;
            SessionState.SetInt(TabKey, index);
            for (int i = 0; i < _rail.childCount; i++)
            {
                _rail[i].EnableInClassList("lpw-rail-tab--selected", i == index);
            }

            _content.Clear();
            _tiles.Clear();
            _stats = null;
            _settingsCard = null;
            Tab tab = _tabs[index];
            var page = new VisualElement();
            page.AddToClassList("lpw-page");
            var title = new Label(tab.Label);
            title.AddToClassList("lpw-page__title");
            page.Add(title);
            if (!string.IsNullOrEmpty(tab.Subtitle))
            {
                var subtitle = new Label(tab.Subtitle);
                subtitle.AddToClassList("lpw-page__subtitle");
                page.Add(subtitle);
            }

            foreach (Group group in tab.Groups)
            {
                page.Add(CreateGroup(group));
            }

            if (tab.Hosted != null)
            {
                // An IMGUI window hosted in place: it fills the page and scrolls itself.
                page.style.flexGrow = 1;
                var container = new IMGUIContainer(() => DrawHosted(tab.Hosted)) { style = { flexGrow = 1, marginTop = 6 } };
                page.Add(container);
                _content.Add(page);
            }
            else
            {
                tab.Build?.Invoke(page);
                var scroll = new ScrollView(ScrollViewMode.Vertical) { style = { flexGrow = 1 } };
                scroll.Add(page);
                _content.Add(scroll);
                if (_scrollToSettings && _settingsCard != null)
                {
                    // A tool was just picked: bring its settings into view (T-42 follow-up).
                    VisualElement target = _settingsCard;
                    _scrollToSettings = false;
                    target.RegisterCallback<GeometryChangedEvent>(OnSettingsLaidOut);

                    void OnSettingsLaidOut(GeometryChangedEvent _)
                    {
                        target.UnregisterCallback<GeometryChangedEvent>(OnSettingsLaidOut);
                        scroll.ScrollTo(target);
                    }
                }
            }

            UpdateToolState();
        }

        private VisualElement CreateGroup(Group group)
        {
            var element = new VisualElement();
            element.AddToClassList("lpw-group");
            var title = new Label(group.Title.ToUpperInvariant());
            title.AddToClassList("lpw-group__title");
            element.Add(title);
            var tiles = new VisualElement();
            tiles.AddToClassList("lpw-tiles");
            element.Add(tiles);
            foreach (Entry entry in group.Entries)
            {
                var tile = new VisualElement { tooltip = entry.Tooltip };
                tile.AddToClassList("lpw-tile");
                if (entry.Tool == null)
                {
                    tile.AddToClassList("lpw-tile--command");
                }

                tile.Add(LpwIcons.Create(entry.Icon, 22f));
                var label = new Label(entry.Label);
                label.AddToClassList("lpw-tile__label");
                tile.Add(label);
                tile.RegisterCallback<ClickEvent>(_ => Activate(entry));
                tiles.Add(tile);
                if (entry.Tool != null)
                {
                    _tiles.Add((entry.Tool, tile));
                }
            }

            return element;
        }

        private static void Activate(Entry entry)
        {
            if (entry.Tool == null)
            {
                entry.Command?.Invoke();
                return;
            }

            if (ToolManager.activeToolType == entry.Tool)
            {
                LeaveTool();
                return;
            }

            ToolManager.SetActiveTool(entry.Tool);
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null)
            {
                view.Focus();
            }
        }

        private static void LeaveTool()
        {
            if (ToolManager.activeToolType != null && IsWorldTool(ToolManager.activeToolType))
            {
                ToolManager.RestorePreviousPersistentTool();
            }
        }

        private static bool IsWorldTool(Type type) =>
            typeof(WorldTool).IsAssignableFrom(type) || type == typeof(ZoneTool) || type == typeof(SectionViewTool);

        private void OnToolChanged()
        {
            if (_content == null)
            {
                return;
            }

            int tab = TabOf(ToolManager.activeToolType);
            _scrollToSettings = tab >= 0;
            if (tab >= 0 && tab != _tab)
            {
                Select(tab); // the tool was switched elsewhere (shortcut, toolbar): follow it
            }
            else
            {
                Select(_tab); // rebuilds the settings card for the new tool
            }
        }

        private void UpdateToolState()
        {
            Type active = ToolManager.activeToolType;
            foreach ((Type tool, VisualElement tile) in _tiles)
            {
                tile.EnableInClassList("lpw-tile--active", tool == active);
            }

            int activeTab = TabOf(active);
            for (int i = 0; i < _rail.childCount; i++)
            {
                _rail[i].EnableInClassList("lpw-rail-tab--has-tool", i == activeTab);
            }

            Entry entry = FindEntry(active);
            bool on = entry != null;
            _activeCard.EnableInClassList("lpw-active--on", on);
            _activeIcon.Clear();
            _activeIcon.Add(LpwIcons.Create(on ? entry.Icon : "select", 22f));
            _activeName.text = on ? entry.Label : UiText.World.NoToolActive;
            _activeHint.text = on ? $"{_tabs[activeTab].Label} · {UiText.World.ToolHint}" : string.Empty;
            _activeHint.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
            _activeCard.Q<Button>().style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private Entry FindEntry(Type tool)
        {
            if (tool == null)
            {
                return null;
            }

            foreach (Tab tab in _tabs)
            {
                foreach (Group g in tab.Groups)
                {
                    foreach (Entry e in g.Entries)
                    {
                        if (e.Tool == tool)
                        {
                            return e;
                        }
                    }
                }
            }

            return null;
        }

        private void UpdateStatus()
        {
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            AuthoringContext context = world != null ? world.Context : null;
            _title.text = world == null ? UiText.World.NoWorld : world.Asset != null ? world.Asset.name : UiText.World.Title;
            _status.RemoveFromClassList("lpw-chip--warn");
            _status.RemoveFromClassList("lpw-chip--busy");
            if (context == null)
            {
                _status.text = world == null ? "–" : UiText.World.Loading;
                _save.SetEnabled(false);
            }
            else if (context.IsBusy)
            {
                _status.text = UiText.World.Busy;
                _status.AddToClassList("lpw-chip--busy");
                _save.SetEnabled(false);
            }
            else if (context.HasUnsavedChanges)
            {
                int terrain = context.Store.DirtyTiles.Count, foliage = context.Foliage.DirtyTiles.Count;
                _status.text = terrain + foliage > 0 ? string.Format(UiText.World.Unsaved, terrain, foliage) : UiText.World.UnsavedOther;
                _status.AddToClassList("lpw-chip--warn");
                _save.SetEnabled(true);
            }
            else
            {
                _status.text = UiText.World.Saved;
                _save.SetEnabled(world.gameObject.scene.isDirty);
            }

            if (_stats != null)
            {
                _stats.text = Statistics(world, context);
            }

            if (BakeService.instance.IsRunning && _tabs[_tab].Hosted != null)
            {
                Repaint();
            }
        }

        private static void SaveAll()
        {
            // The scene save writes the world data too (EditorWorldHost); saving the world first covers an unsaved scene.
            foreach (WorldAuthoring world in Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Exclude))
            {
                if (world.Context != null && world.Context.HasUnsavedChanges)
                {
                    world.Context.Save();
                    StrokeJournal.Discard(world.Asset);
                }
            }

            EditorSceneManager.SaveOpenScenes();
        }

        private void DrawHosted(Type type)
        {
            if (!s_Hosted.TryGetValue(type, out EditorWindow window) || window == null)
            {
                // A hidden instance draws in place; opening the window from its menu shows this same instance.
                window = (EditorWindow)CreateInstance(type);
                window.hideFlags = HideFlags.HideAndDontSave;
                s_Hosted[type] = window;
            }

            _imguiScroll = EditorGUILayout.BeginScrollView(_imguiScroll);
            if (window is BakeWindow bake)
            {
                bake.OnGUI();
            }
            else if (window is MapCaptureWindow map)
            {
                map.OnGUI();
            }

            EditorGUILayout.EndScrollView();
        }

        private VisualElement Card(string icon, string title, VisualElement content)
        {
            var card = new VisualElement();
            card.AddToClassList("lpw-card");
            var head = new VisualElement();
            head.AddToClassList("lpw-card__title");
            head.Add(LpwIcons.Create(icon, 14f));
            head.Add(new Label(title));
            card.Add(head);
            if (content != null)
            {
                card.Add(content);
            }

            return card;
        }

        private VisualElement Hosted<T>(ref VisualElement cache) where T : Overlay, new()
        {
            if (cache == null)
            {
                var overlay = new T();
                _overlays.Add(overlay);
                cache = overlay.CreatePanelContent();
                cache.style.minWidth = StyleKeyword.Auto;
            }

            return cache;
        }

        private void ToolSettings(VisualElement page)
        {
            // The active tool's settings, when it belongs to this tab.
            Type active = ToolManager.activeToolType;
            bool here = active != null && TabOf(active) == _tab;
            WorldTool tool = WorldTool.Active;
            if (here && tool != null && tool.GetType() == active && tool.HasSettingsGUI)
            {
                var gui = new IMGUIContainer(() => WorldTool.Active?.SettingsGUI());
                VisualElement own = Card(FindEntry(active)?.Icon ?? "raise", FindEntry(active)?.Label ?? UiText.World.ToolSettings, gui);
                page.Add(own);
                _settingsCard ??= own;
            }

            if (here && typeof(WorldTool).IsAssignableFrom(active) && (tool == null || tool.ShowsBrushSettings))
            {
                VisualElement brush = Card("raise", UiText.World.ToolSettings, Hosted<BrushSettingsOverlay>(ref _brushContent));
                page.Add(brush);
                _settingsCard ??= brush;
            }
            else if (here && typeof(WorldTool).IsAssignableFrom(active))
            {
                return; // the tool's own panel above is all it has
            }
            else if (here && active == typeof(SectionViewTool))
            {
                page.Add(Card("cutaway", UiText.World.ToolSettings, Hosted<ViewOverlay>(ref _viewContent)));
            }
            else
            {
                var hint = new Label(UiText.World.PickToolForSettings);
                hint.AddToClassList("lpw-hint");
                page.Add(Card("raise", UiText.World.ToolSettings, hint));
            }
        }

        private static VisualElement LayerToggle(string layerId, string label, string tooltip)
        {
            // An editor view layer (EditorLayerRegistry): the same state as the Debug tab's View card.
            var toggle = new Toggle(label) { value = EditorLayerRegistry.instance.IsVisible(layerId), tooltip = tooltip };
            toggle.RegisterValueChangedCallback(e => EditorLayerRegistry.instance.SetVisible(layerId, e.newValue));
            return toggle;
        }

        private static VisualElement BlendSettings()
        {
            // Border noise and sharpness of blended materials (palette settings, T-42 follow-up).
            var root = new VisualElement();
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            Terrain.Materials.MaterialPalette palette = world != null && world.Context != null ? world.Context.Palette.Palette : null;
            if (palette == null)
            {
                root.Add(new Label(UiText.World.NoWorld));
                return root;
            }

            var noise = new Slider("Border noise", 0f, 1f) { showInputField = true, value = palette.BlendNoise,
                tooltip = "Breaks material borders up with world-space noise and narrows the mixed band (0: plain linear blend)." };
            noise.RegisterValueChangedCallback(e =>
            {
                Undo.RecordObject(palette, "Border Noise");
                palette.BlendNoise = e.newValue;
                EditorUtility.SetDirty(palette);
                SceneView.RepaintAll();
            });
            var size = new Slider("Noise size (m)", 0.2f, 10f) { showInputField = true, value = palette.BlendNoiseScale };
            size.RegisterValueChangedCallback(e =>
            {
                Undo.RecordObject(palette, "Border Noise Size");
                palette.BlendNoiseScale = e.newValue;
                EditorUtility.SetDirty(palette);
                SceneView.RepaintAll();
            });
            root.Add(noise);
            root.Add(size);
            if (world.Asset.Palette == null)
            {
                var hint = new Label("This world uses the built-in default palette: changes here last for this session only. Assign a Material Palette to the World asset to keep them.");
                hint.AddToClassList("lpw-hint");
                root.Add(hint);
            }

            return root;
        }

        private void BuildOverview(VisualElement page)
        {
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            if (world == null)
            {
                var none = new VisualElement();
                none.Add(new Label(UiText.World.NoWorld) { style = { marginBottom = 6 } });
                none.Add(new Button(WorldSetupWizard.Open) { text = UiText.World.NewWorld });
                page.Add(Card("overview", UiText.Groups.Statistics, none));
                return;
            }

            _stats = new Label(Statistics(world, world.Context)) { style = { whiteSpace = WhiteSpace.Normal } };
            page.Add(Card("overview", UiText.Groups.Statistics, _stats));

            var view = new VisualElement();
            var grid = new Toggle(UiText.Overview.ChunkGrid) { value = world.ShowChunkGrid };
            grid.RegisterValueChangedCallback(e =>
            {
                Undo.RecordObject(world, "Toggle Chunk Grid");
                world.ShowChunkGrid = e.newValue;
                SceneView.RepaintAll();
            });
            var bounds = new Toggle(UiText.Overview.Bounds) { value = world.ShowBounds };
            bounds.RegisterValueChangedCallback(e =>
            {
                Undo.RecordObject(world, "Toggle World Bounds");
                world.ShowBounds = e.newValue;
                SceneView.RepaintAll();
            });
            var dirty = new Toggle(UiText.Overview.DirtyTiles) { value = DirtyTileView.Show, tooltip = UiText.Overview.DirtyTilesTooltip };
            dirty.RegisterValueChangedCallback(e => DirtyTileView.Show = e.newValue);
            view.Add(grid);
            view.Add(bounds);
            view.Add(dirty);
            page.Add(Card("eye", UiText.Groups.View, view));

            var workflow = new VisualElement();
            var group = new Toggle(UiText.Overview.GroupByCategory) { tooltip = UiText.Overview.GroupByCategoryTooltip };
            var tidy = new Button(() => Debug.Log($"[Geoshift] Tidied {WorldHierarchy.Tidy(world, group.value)} objects."))
            {
                text = UiText.Overview.TidyHierarchy,
                tooltip = UiText.Overview.TidyHierarchyTooltip,
            };
            workflow.Add(group);
            workflow.Add(tidy);
            var journal = new Toggle(UiText.Overview.AutosaveOn) { value = StrokeJournal.Enabled, tooltip = UiText.Overview.AutosaveTooltip };
            journal.RegisterValueChangedCallback(e => StrokeJournal.Enabled = e.newValue);
            workflow.Add(journal);
            page.Add(Card("hierarchy", UiText.Groups.Workflow, workflow));
            page.Add(Card("validate", UiText.Groups.Validation, new ValidatorPanel()));
        }

        private static string Statistics(WorldAuthoring world, AuthoringContext context)
        {
            if (world == null || world.Asset == null)
            {
                return UiText.World.NoWorld;
            }

            WorldAsset a = world.Asset;
            string text = $"{a.Tiles.Count} tiles of {a.TileWorldSize:F0} m · voxel {a.VoxelSize:0.##} m";
            if (context == null)
            {
                return text + "\n" + UiText.World.Loading;
            }

            text += $"\nBricks {context.Field.BrickCount:N0} ({context.Field.DenseBrickCount:N0} dense)";
            text += $"\nSections {context.MeshView.ActiveSectionCount:N0} · triangles {context.MeshView.TriangleCount:N0}";
            if (context.Foliage.Count > 0)
            {
                text += $"\nFoliage {context.Foliage.Count:N0} instances";
            }

            return text;
        }

        private void DefineTabs()
        {
            _tabs.Clear();
            _tabs.Add(new Tab(UiText.Tabs.Overview, "overview", "Statistics, view options, workflow and validation of the open world.") { Build = BuildOverview });
            _tabs.Add(new Tab(UiText.Tabs.Terrain, "terrain", "Sculpt the volumetric terrain. Hold Ctrl to invert, Shift to smooth.")
            {
                Groups =
                {
                    new Group(UiText.Groups.Sculpt,
                        T<RaiseLowerTool>("Raise / Lower", "raise", "Raise the ground (Ctrl lowers)."),
                        T<SmoothTool>("Smooth", "smooth", "Soften bumps and edges."),
                        T<FlattenTool>("Flatten", "flatten", "Flatten towards a picked height or plane."),
                        T<LevelTool>("Level", "level", "Set the ground to an exact height."),
                        T<RoughenTool>("Roughen", "roughen", "Add low-poly noise.")),
                    new Group(UiText.Groups.Shape,
                        T<ExtrudeTool>("Extrude", "extrude", "Push the surface out along its normal."),
                        T<UndercutTool>("Undercut", "undercut", "Carve overhangs."),
                        T<CaveTool>("Cave", "cave", "Dig a tunnel along a path."),
                        T<CliffTool>("Cliff", "cliff", "Build a cliff face."),
                        T<TerraceTool>("Terrace", "terrace", "Cut terraces."),
                        T<RampTool>("Path Ramp", "ramp", "Lay a ramp or road along a path."),
                        T<StampTool>("Stamp", "stamp", "Stamp a height or mesh shape.")),
                    new Group(UiText.Groups.Detail,
                        T<ErodeTool>("Erode", "erode", "Hydraulic and thermal erosion."),
                        T<NaturalizeTool>("Naturalize", "naturalize", "Break up artificial shapes.")),
                    new Group(UiText.Groups.Edit,
                        T<RegionTool>("Region", "region", "Select a box region to copy, move or clear."),
                        T<MeasureTool>("Measure", "measure", "Measure distances, heights and slopes.")),
                    new Group(UiText.Groups.More,
                        C("Protection", "shield", "Protection volumes keep areas from being edited.", ProtectionWindow.Open),
                        C("Resample", "grid", "Change the voxel size of the world.", ResampleWindow.Open)),
                },
                Build = ToolSettings,
            });
            _tabs.Add(new Tab(UiText.Tabs.Extent, "expand", "Grow or shrink the world tile by tile. Ghost tiles mark where it can grow.")
            {
                Groups =
                {
                    new Group(UiText.Groups.Expansion,
                        T<ExpandWorldTool>("Add Tiles", "expand", "Show ghost tiles around the world; click one to add it."),
                        T<ShrinkWorldTool>("Remove Tiles", "shrink", "Click a tile to remove it with its terrain, foliage, objects and zones (asks first).")),
                },
                Build = ToolSettings,
            });
            _tabs.Add(new Tab(UiText.Tabs.Materials, "materials", "Paint terrain materials by hand, by fill or by rules.")
            {
                Groups =
                {
                    new Group(UiText.Groups.Paint,
                        T<MaterialPaintTool>("Paint", "paint", "Paint the active material."),
                        T<EraseMaterialTool>("Erase", "erase", "Paint back the base material."),
                        T<ReplaceMaterialTool>("Replace", "replace", "Swap one material for another."),
                        T<SmoothMaterialTool>("Smooth", "blur", "Soften material borders."),
                        T<TintPaintTool>("Tint", "tint", "Tint the surface colour.")),
                    new Group(UiText.Groups.Automatic,
                        T<FillTool>("Fill", "fill", "Fill a connected surface."),
                        T<EyedropperTool>("Eyedropper", "eyedropper", "Pick the material under the cursor."),
                        T<SurfaceClassesTool>("Classes", "classes", "Paint by surface class (floor, wall, ceiling)."),
                        T<RulePaintTool>("Rule Paint", "rules", "Paint by slope, height and enclosure rules.")),
                    new Group(UiText.Groups.View,
                        T<SectionViewTool>("Cutaway", "cutaway", "Edit the section box or plane.")),
                },
                Build = page =>
                {
                    ToolSettings(page);
                    page.Add(Card("blur", "Blending", BlendSettings()));
                    var rules = new Foldout { text = "Material rules", value = ToolManager.activeToolType == typeof(RulePaintTool) };
                    rules.Add(new MaterialRulesPanel());
                    page.Add(Card("rules", "Material rules", rules));
                },
            });
            _tabs.Add(new Tab(UiText.Tabs.Foliage, "foliage", "Paint and edit grass, plants and trees.")
            {
                Groups =
                {
                    new Group(UiText.Groups.FoliageBrushes,
                        T<FoliagePaintTool>("Paint", "sprout", "Paint the selected foliage types."),
                        T<FoliageEraseTool>("Erase", "sprout-erase", "Erase foliage."),
                        T<FoliageReplaceTool>("Replace", "sprout-replace", "Swap foliage types."),
                        T<FoliageModifyTool>("Modify", "sprout-modify", "Scale, tint or lean instances."),
                        T<FoliageRerandomizeTool>("Re-randomise", "dice", "New random seeds for instances.")),
                    new Group(UiText.Groups.FoliageEdit,
                        T<FoliageSelectTool>("Select", "select", "Select single instances."),
                        C("Scatter", "scatter", "Scatter foliage by rules over the world.", FoliageScatterWindow.Open)),
                },
                Build = page =>
                {
                    page.Add(Card("eye", UiText.Groups.View, LayerToggle(FoliageLayerToggle.LayerId, "Show foliage in the Scene view",
                        "Editor only: hides the painted foliage in the Scene view. Play Mode and builds are not affected.")));
                    page.Add(Card("foliage", "Foliage types", Hosted<FoliagePaletteOverlay>(ref _foliageContent)));
                    ToolSettings(page);
                },
            });
            _tabs.Add(new Tab(UiText.Tabs.Objects, "objects", "Place prefabs that snap to the terrain.")
            {
                Groups =
                {
                    new Group(UiText.Groups.Place,
                        T<ObjectPlacementTool>("Place", "place", "Place, paint and align objects.")),
                },
                Build = page =>
                {
                    page.Add(Card("eye", UiText.Groups.View, LayerToggle(ObjectLayerToggle.LayerId, "Show objects in the Scene view",
                        "Editor only: hides the placed world objects in the Scene view (Scene visibility). Play Mode, the Game view and builds are not affected.")));
                    page.Add(Card("objects", "Palette", Hosted<ObjectPaletteOverlay>(ref _objectContent)));
                    ToolSettings(page);
                },
            });
            _tabs.Add(new Tab(UiText.Tabs.Zones, "zones", "Draw zones for gameplay, ambience and map regions.")
            {
                Groups =
                {
                    new Group(UiText.Groups.ZoneEdit,
                        T<ZoneTool>("Edit Zones", "zone-edit", "Draw and edit zone shapes."),
                        C("Zone list", "window", "Open the zone list window.", () => ZoneWindow.Open())),
                },
                Build = page =>
                {
                    var view = new VisualElement();
                    var show = new Toggle("Show zones") { value = ZoneSession.instance.ShowOverlay, tooltip = "Draw the zones in the Scene view." };
                    show.RegisterValueChangedCallback(e => ZoneSession.instance.ShowOverlay = e.newValue);
                    var labels = new Toggle("Labels") { value = ZoneSession.instance.ShowLabels };
                    labels.RegisterValueChangedCallback(e => ZoneSession.instance.ShowLabels = e.newValue);
                    var isolate = new Toggle("Only selected") { value = ZoneSession.instance.Isolate, tooltip = "Draw only the zones selected in the zone list." };
                    isolate.RegisterValueChangedCallback(e => ZoneSession.instance.Isolate = e.newValue);
                    view.Add(show);
                    view.Add(labels);
                    view.Add(isolate);
                    page.Add(Card("eye", UiText.Groups.View, view));
                    if (ToolManager.activeToolType == typeof(ZoneTool))
                    {
                        page.Add(Card("zones", UiText.World.ToolSettings, Hosted<ZoneToolOverlay>(ref _zoneContent)));
                    }
                    else
                    {
                        var hint = new Label(UiText.World.PickToolForSettings);
                        hint.AddToClassList("lpw-hint");
                        page.Add(Card("zones", UiText.World.ToolSettings, hint));
                    }
                },
            });
            _tabs.Add(new Tab(UiText.Tabs.Map, "map", "Capture the world map.") { Hosted = typeof(MapCaptureWindow) });
            _tabs.Add(new Tab(UiText.Tabs.Bake, "bake", "Bake chunks for streaming; costs and warnings of the last bake.") { Hosted = typeof(BakeWindow) });
            _tabs.Add(new Tab(UiText.Tabs.Debug, "debug", "View layers, cutaway and streaming preview.")
            {
                Build = page =>
                {
                    page.Add(Card("eye", "View", Hosted<ViewOverlay>(ref _viewContent)));
                    page.Add(Card("stream", "Streaming preview", Hosted<StreamingPreviewOverlay>(ref _streamingContent)));
                },
            });
        }

        private static Entry T<TTool>(string label, string icon, string tooltip) => new Entry { Tool = typeof(TTool), Label = label, Icon = icon, Tooltip = tooltip };

        private static Entry C(string label, string icon, string tooltip, Action command) => new Entry { Command = command, Label = label, Icon = icon, Tooltip = tooltip };

        private static VisualElement Spacer()
        {
            var spacer = new VisualElement();
            spacer.AddToClassList("lpw-spacer");
            return spacer;
        }

        private sealed class Entry
        {
            public Type Tool;
            public Action Command;
            public string Label;
            public string Icon;
            public string Tooltip;
        }

        private sealed class Group
        {
            public Group(string title, params Entry[] entries)
            {
                Title = title;
                Entries = entries;
            }

            public string Title { get; }

            public Entry[] Entries { get; }
        }

        private sealed class Tab
        {
            public Tab(string label, string icon, string subtitle)
            {
                Label = label;
                Icon = icon;
                Subtitle = subtitle;
            }

            public string Label { get; }

            public string Icon { get; }

            public string Subtitle { get; }

            public List<Group> Groups { get; } = new List<Group>();

            public Action<VisualElement> Build { get; set; }

            public Type Hosted { get; set; }
        }
    }
}
