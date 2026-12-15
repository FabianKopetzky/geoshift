using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Scene view overlay (UI Toolkit) with the shared brush settings, shown while a <see cref="WorldTool"/> is active:
    /// brush preset, size, strength, invert, a hint line for the shortcuts, the sculpt settings and one section per
    /// terraform tool (T-10: Flatten, Level, Extrude, Undercut).
    /// </summary>
    [Overlay(typeof(SceneView), OverlayId, "Brush", true)]
    public sealed partial class BrushSettingsOverlay : Overlay, ITransientOverlay
    {
        /// <summary>Overlay identifier.</summary>
        public const string OverlayId = "lpw-brush-overlay";

        /// <summary>Largest radius offered by the slider (larger values can be typed).</summary>
        public const float SliderMaxSize = 64f;

        private PopupField<BrushDefinition> _brush;
        private Slider _size;
        private Slider _strength;
        private Toggle _invert;
        private VisualElement _sculpt;
        private Label _timing;
        private readonly List<(Type Tool, VisualElement Section)> _toolSections = new List<(Type, VisualElement)>();
        private FloatField _levelHeight;
        private Label _caveStatus;
        private Label _cliffStatus;
        private Button _eyedropper;
        private VisualElement _palette;
        private VisualElement _swatches;
        private Label _activeMaterial;
        private Toggle _sculptOverride;
        private VisualElement _paint;
        private Label _fillStatus;
        private Label _classesStatus;
        private MaterialPalette _shownPalette;
        private int _shownVersion = -1;
        private int _shownActive = -1;

        /// <inheritdoc/>
        public bool visible => !Windows.WorldWindow.IsOpen && ToolManager.activeToolType != null && typeof(WorldTool).IsAssignableFrom(ToolManager.activeToolType);

        /// <inheritdoc/>
        public override VisualElement CreatePanelContent()
        {
            var root = new VisualElement { style = { minWidth = 260 } };
            BrushState state = BrushSession.instance.State;

            List<BrushDefinition> brushes = BrushLibrary.FindAll();
            if (brushes.Count == 0)
            {
                root.Add(new HelpBox("No brush assets found. Run Window > Low Poly Worldbuilder > Development > Rebuild Default Brushes.", HelpBoxMessageType.Warning));
            }
            else
            {
                if (state.Brush == null || !brushes.Contains(state.Brush))
                {
                    state.Brush = brushes[0];
                }

                _brush = new PopupField<BrushDefinition>("Brush", brushes, state.Brush, b => b != null ? b.name : "None", b => b != null ? b.name : "None");
                _brush.RegisterValueChangedCallback(e => Apply(s => s.Brush = e.newValue));
                root.Add(_brush);
            }

            _size = new Slider("Size (m)", BrushState.MinSize, SliderMaxSize) { showInputField = true, value = state.Size };
            _size.RegisterValueChangedCallback(e => Apply(s => s.Size = e.newValue));
            root.Add(_size);

            _strength = new Slider("Strength", 0f, 1f) { showInputField = true, value = state.Strength };
            _strength.RegisterValueChangedCallback(e => Apply(s => s.Strength = e.newValue));
            root.Add(_strength);

            _invert = new Toggle("Invert") { value = state.Invert };
            _invert.RegisterValueChangedCallback(e => Apply(s => s.Invert = e.newValue));
            root.Add(_invert);

            var air = new Toggle("Air placement") { value = state.AirPlacement, tooltip = "When the cursor points at no terrain, place the brush this far along the view ray." };
            var airDistance = new FloatField("Air distance (m)") { value = state.AirDistance };
            air.RegisterValueChangedCallback(e =>
            {
                Apply(s => s.AirPlacement = e.newValue);
                airDistance.SetEnabled(e.newValue);
            });
            airDistance.RegisterValueChangedCallback(e => Apply(s => s.AirDistance = e.newValue));
            airDistance.SetEnabled(state.AirPlacement);
            root.Add(air);
            root.Add(airDistance);

            root.Add(CreateSymmetrySection());
            root.Add(new Label("[ ] size · Shift+[ ] strength · hold Ctrl invert · hold Shift smooth")
            {
                style = { opacity = 0.7f, whiteSpace = WhiteSpace.Normal, marginTop = 4 },
            });

            root.Add(CreateSculptSection());
            root.Add(CreatePaletteSection());
            root.Add(CreatePaintSection());
            _toolSections.Clear();
            root.Add(AddToolSection(typeof(ReplaceMaterialTool), CreateReplaceSection()));
            root.Add(AddToolSection(typeof(TintPaintTool), CreateTintSection()));
            root.Add(AddToolSection(typeof(FillTool), CreateFillSection()));
            root.Add(AddToolSection(typeof(SurfaceClassesTool), CreateSurfaceClassesSection()));
            root.Add(AddToolSection(typeof(FlattenTool), CreateFlattenSection()));
            root.Add(AddToolSection(typeof(LevelTool), CreateLevelSection()));
            root.Add(AddToolSection(typeof(ExtrudeTool), CreateExtrudeSection()));
            root.Add(AddToolSection(typeof(UndercutTool), CreateUndercutSection()));
            root.Add(AddToolSection(typeof(CaveTool), CreateCaveSection()));
            root.Add(AddToolSection(typeof(CliffTool), CreateCliffSection()));
            AddTerraformSections(root);

            // T-42: the active tool's own settings come first, above the brush, so they are visible without scrolling.
            for (int i = _toolSections.Count - 1; i >= 0; i--)
            {
                VisualElement section = _toolSections[i].Section;
                section.style.marginTop = 0;
                section.style.marginBottom = 6;
                root.Insert(0, section);
            }
            ToolManager.activeToolChanged -= UpdateSections;
            ToolManager.activeToolChanged += UpdateSections;
            UpdateSections();

            // Shortcuts change the state outside the overlay: pull it back regularly.
            root.schedule.Execute(Refresh).Every(150);
            return root;
        }

        /// <inheritdoc/>
        public override void OnWillBeDestroyed()
        {
            ToolManager.activeToolChanged -= UpdateSections;
            base.OnWillBeDestroyed();
        }

        private VisualElement CreateSymmetrySection()
        {
            // T-42: symmetry (BR-09) and pen pressure (BR-10).
            BrushState state = BrushSession.instance.State;
            var section = new Foldout { text = UiText.Brush.SymmetryAndPressure, value = state.Symmetry != SymmetryMode.Off };
            section.style.marginTop = 4;
            var mode = new EnumField(UiText.Brush.Symmetry, state.Symmetry) { tooltip = UiText.Brush.SymmetryTooltip };
            var angle = new Slider(UiText.Brush.PlaneAngle, -180f, 180f) { showInputField = true, value = state.SymmetryAngle };
            var count = new SliderInt(UiText.Brush.RadialCopies, 2, 16) { showInputField = true, value = state.RadialCount };
            var center = new Vector3Field(UiText.Brush.SymmetryCenter) { value = state.SymmetryCenter };
            var pivot = new Button(() =>
            {
                SceneView view = SceneView.lastActiveSceneView;
                if (view != null)
                {
                    center.value = view.pivot;
                }
            }) { text = UiText.Brush.CenterAtPivot, tooltip = UiText.Brush.CenterAtPivotTooltip };

            void UpdateVisibility()
            {
                SymmetryMode m = BrushSession.instance.State.Symmetry;
                angle.style.display = m == SymmetryMode.Plane ? DisplayStyle.Flex : DisplayStyle.None;
                count.style.display = m == SymmetryMode.Radial ? DisplayStyle.Flex : DisplayStyle.None;
                center.SetEnabled(m != SymmetryMode.Off);
                pivot.SetEnabled(m != SymmetryMode.Off);
            }

            mode.RegisterValueChangedCallback(e =>
            {
                Apply(s => s.Symmetry = (SymmetryMode)e.newValue);
                UpdateVisibility();
            });
            angle.RegisterValueChangedCallback(e => Apply(s => s.SymmetryAngle = e.newValue));
            count.RegisterValueChangedCallback(e => Apply(s => s.RadialCount = e.newValue));
            center.RegisterValueChangedCallback(e => Apply(s => s.SymmetryCenter = e.newValue));
            section.Add(mode);
            section.Add(angle);
            section.Add(count);
            section.Add(center);
            section.Add(pivot);

            var size = new Toggle(UiText.Brush.PressureSize) { value = state.PressureSize, tooltip = UiText.Brush.PressureTooltip };
            size.RegisterValueChangedCallback(e => Apply(s => s.PressureSize = e.newValue));
            var strength = new Toggle(UiText.Brush.PressureStrength) { value = state.PressureStrength, tooltip = UiText.Brush.PressureTooltip };
            strength.RegisterValueChangedCallback(e => Apply(s => s.PressureStrength = e.newValue));
            var minimum = new Slider(UiText.Brush.PressureMinimum, 0f, 1f) { showInputField = true, value = state.PressureMinimum };
            minimum.RegisterValueChangedCallback(e => Apply(s => s.PressureMinimum = e.newValue));
            section.Add(size);
            section.Add(strength);
            section.Add(minimum);
            UpdateVisibility();
            return section;
        }

        private VisualElement CreateSculptSection()
        {
            SculptSettings sculpt = BrushSession.instance.Sculpt;
            _sculpt = new VisualElement { style = { marginTop = 6 } };
            _sculpt.Add(new Label("Sculpt") { style = { unityFontStyleAndWeight = UnityEngine.FontStyle.Bold } });

            var direction = new EnumField("Push direction", sculpt.Direction) { tooltip = "Raise and Lower push along the averaged surface normal (also on walls) or world up." };
            direction.RegisterValueChangedCallback(e => Apply(_ => BrushSession.instance.Sculpt.Direction = (PushDirection)e.newValue));
            _sculpt.Add(direction);

            var blend = new Slider("Blend", 0f, 1f) { showInputField = true, value = sculpt.Blend, tooltip = "How softly added or removed terrain blends into the existing surface." };
            blend.RegisterValueChangedCallback(e => Apply(_ => BrushSession.instance.Sculpt.Blend = e.newValue));
            _sculpt.Add(blend);

            var preserve = new Toggle("Preserve volume") { value = sculpt.PreserveVolume, tooltip = "Smooth keeps the enclosed volume instead of shrinking bumps." };
            preserve.RegisterValueChangedCallback(e => Apply(_ => BrushSession.instance.Sculpt.PreserveVolume = e.newValue));
            _sculpt.Add(preserve);

            _timing = new Label { style = { opacity = 0.7f, whiteSpace = WhiteSpace.Normal } };
            _sculpt.Add(_timing);
            return _sculpt;
        }

        private static PaintSettings PaintSettings => BrushSession.instance.Paint;

        private static void ApplyPaint(Action<PaintSettings> change)
        {
            change(PaintSettings);
            BrushSession.instance.NotifyChanged();
            SceneView.RepaintAll();
        }

        private VisualElement CreatePaletteSection()
        {
            _palette = Section("Palette");
            _swatches = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginTop = 2 } };
            _palette.Add(_swatches);
            _activeMaterial = Hint("");
            _palette.Add(_activeMaterial);
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            row.Add(new Button(EyedropperTool.Select) { text = "Eyedropper", tooltip = "Click a surface to pick its material." });
            _palette.Add(row);
            _sculptOverride = new Toggle("Sculpt with active material")
            {
                value = PaintSettings.SculptWithActiveMaterial,
                tooltip = "Sculpt tools give new terrain the active material instead of inheriting the material it grew from (ST-17).",
            };
            _sculptOverride.RegisterValueChangedCallback(e =>
            {
                ApplyPaint(p => p.SculptWithActiveMaterial = e.newValue);
                UpdateSections();
            });

            // T-42: the swatches only matter to sculpt tools with this switch on; the switch sits with the sculpt settings.
            (_sculpt ?? _palette).Add(_sculptOverride);
            return _palette;
        }

        private void RefreshPalette()
        {
            AuthoringContext context = WorldTool.FindContext();
            MaterialPalette palette = context != null ? context.Palette.Palette : null;
            int active = PaintSettings.ActiveMaterial;
            int version = palette != null ? palette.Version : -1;
            if (palette == _shownPalette && version == _shownVersion && active == _shownActive)
            {
                return;
            }

            _shownPalette = palette;
            _shownVersion = version;
            _shownActive = active;
            _swatches.Clear();
            int count = palette != null ? Math.Min(palette.Count, MaterialPalette.MaxEntries) : 0;
            for (int i = 0; i < count; i++)
            {
                int index = i;
                PaletteEntry entry = palette[i];
                var swatch = new Button(() => ApplyPaint(p => p.ActiveMaterial = index))
                {
                    tooltip = index + ": " + entry.Name + (string.IsNullOrEmpty(entry.SurfaceTag) ? "" : " (" + entry.SurfaceTag + ")"),
                    style =
                    {
                        width = 22, height = 22, marginLeft = 1, marginRight = 1, marginTop = 1, marginBottom = 1,
                        backgroundColor = new UnityEngine.Color(entry.Side.Tint.r, entry.Side.Tint.g, entry.Side.Tint.b, 1f),
                    },
                };
                if (entry.IsTextured && entry.Side.Albedo != null)
                {
                    swatch.style.backgroundImage = new StyleBackground(entry.Side.Albedo);
                }

                float border = index == active ? 2f : 0f;
                swatch.style.borderTopWidth = border;
                swatch.style.borderBottomWidth = border;
                swatch.style.borderLeftWidth = border;
                swatch.style.borderRightWidth = border;
                UnityEngine.Color white = UnityEngine.Color.white;
                swatch.style.borderTopColor = white;
                swatch.style.borderBottomColor = white;
                swatch.style.borderLeftColor = white;
                swatch.style.borderRightColor = white;
                _swatches.Add(swatch);
            }

            _activeMaterial.text = palette == null
                ? "Open a world scene to see its palette."
                : "Active: " + active + " " + (active < count ? palette[active].Name : "(not in the palette)");
        }

        private static string MaterialName(int index)
        {
            AuthoringContext context = WorldTool.FindContext();
            MaterialPalette palette = context != null ? context.Palette.Palette : null;
            return palette != null && index < palette.Count ? index + " " + palette[index].Name : index.ToString();
        }

        private static List<int> MaterialIndices()
        {
            var list = new List<int>();
            for (int i = 0; i < MaterialPalette.MaxEntries; i++)
            {
                list.Add(i);
            }

            return list;
        }

        private VisualElement CreatePaintSection()
        {
            _paint = Section("Paint");
            _paint.Add(Hint("Strength = opacity, brush falloff = hardness. Hold Ctrl to invert, Shift to smooth blends."));
            var filter = new EnumField("Surface filter", PaintSettings.Filter)
            {
                tooltip = "Camera-facing only (default), every surface in the brush volume (reaches hidden surfaces), or by normal direction.",
            };
            var direction = new EnumField("Normal direction", PaintSettings.NormalDirection) { tooltip = "Which way painted surfaces face (By Normal)." };
            var angle = new Slider("Normal angle", 1f, 180f) { showInputField = true, value = PaintSettings.NormalAngle, tooltip = "Largest angle from the direction." };
            void UpdateNormal()
            {
                DisplayStyle d = PaintSettings.Filter == SurfaceFilter.ByNormal ? DisplayStyle.Flex : DisplayStyle.None;
                direction.style.display = d;
                angle.style.display = d;
            }

            filter.RegisterValueChangedCallback(e =>
            {
                ApplyPaint(p => p.Filter = (SurfaceFilter)e.newValue);
                UpdateNormal();
            });
            direction.RegisterValueChangedCallback(e => ApplyPaint(p => p.NormalDirection = (NormalFilterDirection)e.newValue));
            angle.RegisterValueChangedCallback(e => ApplyPaint(p => p.NormalAngle = e.newValue));
            _paint.Add(filter);
            _paint.Add(direction);
            _paint.Add(angle);
            UpdateNormal();
            return _paint;
        }

        private VisualElement CreateReplaceSection()
        {
            VisualElement section = Section("Replace");
            var from = new PopupField<int>("From material", MaterialIndices(), PaintSettings.ReplaceFrom, MaterialName, MaterialName)
            {
                tooltip = "Replace changes this material into the active material, only where it exists. Ctrl swaps them.",
            };
            from.RegisterValueChangedCallback(e => ApplyPaint(p => p.ReplaceFrom = e.newValue));
            section.Add(from);
            return section;
        }

        private VisualElement CreateTintSection()
        {
            VisualElement section = Section("Tint");
            var preview = new VisualElement { style = { height = 12, marginTop = 2, marginBottom = 2 } };
            void UpdatePreview() => preview.style.backgroundColor = TintCode.Multiplier(PaintSettings.TintCode) * new UnityEngine.Color(0.6f, 0.6f, 0.6f, 1f);
            var hue = new SliderInt("Hue", 0, TintCode.HueCount) { showInputField = true, value = PaintSettings.TintHue, tooltip = "0 = no colour, 1 to 15 = hues around the colour wheel." };
            var brightness = new SliderInt("Brightness", TintCode.MinBrightness, TintCode.MaxBrightness)
            {
                showInputField = true,
                value = PaintSettings.TintBrightness,
                tooltip = "Brightness steps of 7 %; 0 keeps the material's brightness.",
            };
            hue.RegisterValueChangedCallback(e =>
            {
                ApplyPaint(p => p.TintHue = e.newValue);
                UpdatePreview();
            });
            brightness.RegisterValueChangedCallback(e =>
            {
                ApplyPaint(p => p.TintBrightness = e.newValue);
                UpdatePreview();
            });
            section.Add(hue);
            section.Add(brightness);
            section.Add(preview);
            section.Add(Hint("Hold Ctrl to clear the tint."));
            UpdatePreview();
            return section;
        }

        private VisualElement CreateFillSection()
        {
            VisualElement section = Section("Fill");
            var angle = new Slider("Max angle", 1f, 180f) { showInputField = true, value = PaintSettings.FillMaxAngle, tooltip = "Largest angle from the clicked surface's normal (180 = any)." };
            angle.RegisterValueChangedCallback(e => ApplyPaint(p => p.FillMaxAngle = e.newValue));
            var same = new Toggle("Same material only") { value = PaintSettings.FillSameMaterial, tooltip = "Only fill surfaces showing the clicked material." };
            same.RegisterValueChangedCallback(e => ApplyPaint(p => p.FillSameMaterial = e.newValue));
            var distance = new FloatField("Max distance (m)") { value = PaintSettings.FillMaxDistance, tooltip = "0 = unlimited." };
            distance.RegisterValueChangedCallback(e => ApplyPaint(p => p.FillMaxDistance = e.newValue));
            section.Add(angle);
            section.Add(same);
            section.Add(distance);
            section.Add(Hint("Click a surface to fill it with the active material (Ctrl: base material). Runs in the background."));
            _fillStatus = Hint("");
            section.Add(_fillStatus);
            return section;
        }

        private VisualElement CreateSurfaceClassesSection()
        {
            VisualElement section = Section("Surface Classes");
            PopupField<int> Material(string label, int value, Action<PaintSettings, int> set)
            {
                var field = new PopupField<int>(label, MaterialIndices(), value, MaterialName, MaterialName);
                field.RegisterValueChangedCallback(e => ApplyPaint(p => set(p, e.newValue)));
                return field;
            }

            section.Add(Material("Floor", PaintSettings.FloorMaterial, (p, v) => p.FloorMaterial = v));
            section.Add(Material("Walls", PaintSettings.WallMaterial, (p, v) => p.WallMaterial = v));
            section.Add(Material("Ceiling", PaintSettings.CeilingMaterial, (p, v) => p.CeilingMaterial = v));
            var floorAngle = new Slider("Floor angle", 0f, 90f) { showInputField = true, value = PaintSettings.FloorAngle, tooltip = "Surfaces within this angle of up are floors." };
            floorAngle.RegisterValueChangedCallback(e => ApplyPaint(p => p.FloorAngle = e.newValue));
            var ceilingAngle = new Slider("Ceiling angle", 0f, 90f) { showInputField = true, value = PaintSettings.CeilingAngle, tooltip = "Surfaces within this angle of down are ceilings." };
            ceilingAngle.RegisterValueChangedCallback(e => ApplyPaint(p => p.CeilingAngle = e.newValue));
            var transition = new Slider("Transition", 0f, 60f) { showInputField = true, value = PaintSettings.ClassTransition, tooltip = "Blend width in degrees at the class boundaries (0 = hard)." };
            transition.RegisterValueChangedCallback(e => ApplyPaint(p => p.ClassTransition = e.newValue));
            section.Add(floorAngle);
            section.Add(ceilingAngle);
            section.Add(transition);
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            row.Add(new Button(SurfaceClassesTool.ApplyToOpenWorld) { text = "Apply (Enter)", tooltip = "Paint floors, walls and ceilings in the box; one undo step." });
            row.Add(new Button(SurfaceClassesTool.UseCutawayBox) { text = "Use Cutaway Box" });
            section.Add(row);
            section.Add(Hint("Click a surface to centre the box; drag the handles to size and turn it."));
            _classesStatus = Hint("");
            section.Add(_classesStatus);
            return section;
        }

        private VisualElement AddToolSection(Type tool, VisualElement section)
        {
            _toolSections.Add((tool, section));
            return section;
        }

        private static VisualElement Section(string title)
        {
            var section = new VisualElement { style = { marginTop = 6 } };
            section.Add(new Label(title) { style = { unityFontStyleAndWeight = UnityEngine.FontStyle.Bold } });
            return section;
        }

        private static Label Hint(string text) => new Label(text) { style = { opacity = 0.7f, whiteSpace = WhiteSpace.Normal } };

        private static SculptSettings Settings => BrushSession.instance.Sculpt;

        private VisualElement CreateFlattenSection()
        {
            VisualElement section = Section("Flatten");
            var mode = new EnumField("Mode", Settings.FlattenMode) { tooltip = "Cut terrain above the plane, fill below it, or both." };
            mode.RegisterValueChangedCallback(e => Apply(_ => Settings.FlattenMode = (PlaneMode)e.newValue));
            section.Add(mode);
            var horizontal = new Toggle("Horizontal plane") { value = Settings.FlattenHorizontal, tooltip = "The first click sets a horizontal plane instead of one along the surface normal." };
            horizontal.RegisterValueChangedCallback(e => Apply(_ => Settings.FlattenHorizontal = e.newValue));
            section.Add(horizontal);
            section.Add(new Button(() =>
            {
                foreach (FlattenTool tool in UnityEngine.Resources.FindObjectsOfTypeAll<FlattenTool>())
                {
                    tool.ClearPlane();
                }
            }) { text = "New plane (Esc)" });
            section.Add(Hint("The first click sets the plane; it stays for later strokes. Drag the arrow or the rings to adjust it, PageUp/PageDown move it by one voxel."));
            return section;
        }

        private VisualElement CreateLevelSection()
        {
            VisualElement section = Section("Level");
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            _levelHeight = new FloatField("Height (m)") { value = Settings.LevelHeight, style = { flexGrow = 1 } };
            _levelHeight.RegisterValueChangedCallback(e => Apply(_ => Settings.LevelHeight = e.newValue));
            row.Add(_levelHeight);
            _eyedropper = new Button(() =>
            {
                BrushSession.instance.EyedropperArmed = !BrushSession.instance.EyedropperArmed;
                SceneView.RepaintAll();
            }) { text = "Pick", tooltip = "Click the terrain to take its height as the target (Esc cancels)." };
            row.Add(_eyedropper);
            section.Add(row);
            var mode = new EnumField("Mode", Settings.LevelMode);
            mode.RegisterValueChangedCallback(e => Apply(_ => Settings.LevelMode = (PlaneMode)e.newValue));
            section.Add(mode);
            var limit = new Toggle("Limit range") { value = Settings.LevelLimit, tooltip = "Move the surface at most this far down or up towards the target." };
            section.Add(limit);
            var maxCut = new FloatField("Max cut (m)") { value = Settings.LevelMaxCut };
            maxCut.RegisterValueChangedCallback(e => Apply(_ => Settings.LevelMaxCut = e.newValue));
            var maxFill = new FloatField("Max fill (m)") { value = Settings.LevelMaxFill };
            maxFill.RegisterValueChangedCallback(e => Apply(_ => Settings.LevelMaxFill = e.newValue));
            section.Add(maxCut);
            section.Add(maxFill);
            void ShowLimits(bool on)
            {
                maxCut.SetEnabled(on);
                maxFill.SetEnabled(on);
            }

            limit.RegisterValueChangedCallback(e =>
            {
                Apply(_ => Settings.LevelLimit = e.newValue);
                ShowLimits(e.newValue);
            });
            ShowLimits(Settings.LevelLimit);
            return section;
        }

        private VisualElement CreateExtrudeSection()
        {
            VisualElement section = Section("Extrude");
            var direction = new EnumField("Direction", Settings.ExtrudeDirection);
            direction.RegisterValueChangedCallback(e => Apply(_ => Settings.ExtrudeDirection = (ExtrudeDirection)e.newValue));
            section.Add(direction);
            var tip = new Slider("Tip size", 0f, 1f) { showInputField = true, value = Settings.ExtrudeTip, tooltip = "Radius at the tip relative to the brush size; the brush falloff shapes the profile in between." };
            tip.RegisterValueChangedCallback(e => Apply(_ => Settings.ExtrudeTip = e.newValue));
            section.Add(tip);
            section.Add(Hint("Drag from the surface; the distance sets the length. Hold Ctrl to push in."));
            return section;
        }

        private VisualElement CreateUndercutSection()
        {
            VisualElement section = Section("Undercut");
            var tip = new Slider("Back size", 0f, 1f) { showInputField = true, value = Settings.UndercutTip, tooltip = "Radius at the back of the carve relative to the opening." };
            tip.RegisterValueChangedCallback(e => Apply(_ => Settings.UndercutTip = e.newValue));
            section.Add(tip);
            var lip = new Slider("Lip", 0f, 0.5f) { showInputField = true, value = Settings.UndercutLip, tooltip = "Rim of rock kept at the top of the opening, relative to the brush size. 0 for none." };
            lip.RegisterValueChangedCallback(e => Apply(_ => Settings.UndercutLip = e.newValue));
            section.Add(lip);
            section.Add(Hint("Click a wall and drag into it; the distance sets the depth."));
            return section;
        }

        private static CaveTool ActiveCaveTool()
        {
            if (ToolManager.activeToolType != typeof(CaveTool))
            {
                return null;
            }

            CaveTool[] tools = UnityEngine.Resources.FindObjectsOfTypeAll<CaveTool>();
            return tools.Length > 0 ? tools[0] : null;
        }

        private static Slider CaveSlider(VisualElement section, string label, float min, float max, float value, string tooltip, Action<float> set)
        {
            var slider = new Slider(label, min, max) { showInputField = true, value = value, tooltip = tooltip };
            slider.RegisterValueChangedCallback(e => Apply(_ => set(e.newValue)));
            section.Add(slider);
            return slider;
        }

        private VisualElement CreateCaveSection()
        {
            VisualElement section = Section("Cave");
            var mode = new EnumField("Mode", Settings.CaveMode);
            section.Add(mode);
            var tunnelOnly = new VisualElement();
            var chamberOnly = new VisualElement();
            var previewed = new VisualElement();

            CaveSlider(section, "Radius noise", 0f, 1f, Settings.CaveRadiusNoise, "Variation of the radius, relative to it.", v => Settings.CaveRadiusNoise = v);
            CaveSlider(section, "Wobble (m)", 0f, 8f, Settings.CaveWobble, "How far the walls and the path meander.", v => Settings.CaveWobble = v);
            CaveSlider(section, "Noise scale (m)", 1f, 64f, Settings.CaveNoiseScale, "Wavelength of the noise.", v => Settings.CaveNoiseScale = v);
            var seed = new IntegerField("Seed") { value = Settings.CaveSeed };
            seed.RegisterValueChangedCallback(e => Apply(_ => Settings.CaveSeed = e.newValue));
            section.Add(seed);

            CaveSlider(previewed, "Floor", 0f, 1f, Settings.CaveFloor, "Flattens the bottom so the cave is walkable: the fraction of the radius cut off.", v => Settings.CaveFloor = v);
            CaveSlider(previewed, "Depth (radii)", 0f, 4f, Settings.CaveDepth, "How far a click goes into the terrain, in tunnel radii (chamber: vertical radii).", v => Settings.CaveDepth = v);
            CaveSlider(tunnelOnly, "Slope limit (°)", 5f, 90f, Settings.CaveSlopeLimit, "Steeper segments are drawn red (not walkable).", v => Settings.CaveSlopeLimit = v);
            tunnelOnly.Add(Hint("Click to add nodes (radius = brush size). Click a node to select it, drag its handles, click a '+' dot to insert, Delete removes."));
            var radii = new Vector3Field("Chamber radii (m)") { value = Settings.ChamberRadii };
            radii.RegisterValueChangedCallback(e => Apply(_ => Settings.ChamberRadii = e.newValue));
            chamberOnly.Add(radii);
            chamberOnly.Add(Hint("Click to place, then move and size it with the handles."));
            var buttons = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            buttons.Add(new Button(() =>
            {
                CaveTool tool = ActiveCaveTool();
                tool?.Commit(WorldTool.FindContext());
            }) { text = "Commit (Enter)", style = { flexGrow = 1 } });
            buttons.Add(new Button(() => ActiveCaveTool()?.Cancel()) { text = "Cancel (Esc)", style = { flexGrow = 1 } });
            previewed.Add(tunnelOnly);
            previewed.Add(chamberOnly);
            previewed.Add(buttons);
            section.Add(previewed);
            var immediate = Hint("Entrance: drag from the surface; the distance sets the depth. Freehand: paint to carve, Ctrl adds.");
            section.Add(immediate);
            _caveStatus = Hint("");
            section.Add(_caveStatus);

            void ShowMode(CaveMode m)
            {
                bool preview = m == CaveMode.Tunnel || m == CaveMode.Chamber;
                previewed.style.display = preview ? DisplayStyle.Flex : DisplayStyle.None;
                tunnelOnly.style.display = m == CaveMode.Tunnel ? DisplayStyle.Flex : DisplayStyle.None;
                chamberOnly.style.display = m == CaveMode.Chamber ? DisplayStyle.Flex : DisplayStyle.None;
                immediate.style.display = preview ? DisplayStyle.None : DisplayStyle.Flex;
            }

            mode.RegisterValueChangedCallback(e =>
            {
                ActiveCaveTool()?.Cancel();
                Apply(_ => Settings.CaveMode = (CaveMode)e.newValue);
                ShowMode((CaveMode)e.newValue);
            });
            ShowMode(Settings.CaveMode);
            return section;
        }

        private static CliffTool ActiveCliffTool()
        {
            if (ToolManager.activeToolType != typeof(CliffTool))
            {
                return null;
            }

            CliffTool[] tools = UnityEngine.Resources.FindObjectsOfTypeAll<CliffTool>();
            return tools.Length > 0 ? tools[0] : null;
        }

        private VisualElement CreateCliffSection()
        {
            VisualElement section = Section("Cliff");
            CaveSlider(section, "Height (m)", 2f, 80f, Settings.CliffHeight, "Height of new nodes; drag a node's post handle to change one node.", v => Settings.CliffHeight = v);
            CaveSlider(section, "Face angle (°)", 30f, 85f, Settings.CliffFaceAngle, "Steepness of the face.", v => Settings.CliffFaceAngle = v);
            CaveSlider(section, "Plateau (m)", 0f, 80f, Settings.CliffPlateau, "How far the full height reaches behind the top edge before it blends back.", v => Settings.CliffPlateau = v);
            CaveSlider(section, "Layer (m)", 1f, 16f, Settings.CliffLayer, "Rock layer thickness: ledges sit at multiples of it in world height.", v => Settings.CliffLayer = v);
            CaveSlider(section, "Ledge depth (m)", 0f, 6f, Settings.CliffLedge, "How far each ledge sticks out. 0 for a face without strata.", v => Settings.CliffLedge = v);
            CaveSlider(section, "Talus", 0f, 1f, Settings.CliffTalus, "Height of the rubble slope at the foot, relative to the cliff height.", v => Settings.CliffTalus = v);
            CaveSlider(section, "Roughness (m)", 0f, 4f, Settings.CliffRoughness, "Ridged noise on the face.", v => Settings.CliffRoughness = v);
            CaveSlider(section, "Erosion (m)", 0f, 8f, Settings.CliffErosion, "Gullies and bays along the face.", v => Settings.CliffErosion = v);
            CaveSlider(section, "Noise scale (m)", 1f, 32f, Settings.CliffNoiseScale, "Wavelength of the roughness; erosion uses three times this.", v => Settings.CliffNoiseScale = v);
            var seed = new IntegerField("Seed") { value = Settings.CliffSeed };
            seed.RegisterValueChangedCallback(e => Apply(_ => Settings.CliffSeed = e.newValue));
            section.Add(seed);
            var material = new IntegerField("Face material") { value = Settings.CliffFaceMaterial, tooltip = "Palette slot of the face and talus (2 is rock in the default palette); -1 keeps the terrain's material." };
            material.RegisterValueChangedCallback(e => Apply(_ => Settings.CliffFaceMaterial = e.newValue));
            section.Add(material);
            section.Add(Hint("Click along the foot of the cliff to add nodes. The arrows point to the high side. Click a node to select it, drag its handles, click a '+' dot to insert, Delete removes."));
            var buttons = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            buttons.Add(new Button(() => ActiveCliffTool()?.FlipSide()) { text = "Flip side (F)", style = { flexGrow = 1 } });
            buttons.Add(new Button(() => ActiveCliffTool()?.Commit(WorldTool.FindContext())) { text = "Commit (Enter)", style = { flexGrow = 1 } });
            buttons.Add(new Button(() => ActiveCliffTool()?.Cancel()) { text = "Cancel (Esc)", style = { flexGrow = 1 } });
            section.Add(buttons);
            _cliffStatus = Hint("");
            section.Add(_cliffStatus);
            return section;
        }

        private void UpdateSections()
        {
            Type active = ToolManager.activeToolType;
            if (_sculpt != null)
            {
                bool sculpting = active != null && typeof(SculptTool).IsAssignableFrom(active) && !typeof(PaintTool).IsAssignableFrom(active);
                _sculpt.style.display = sculpting ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (_palette != null)
            {
                bool sculpting = active != null && typeof(SculptTool).IsAssignableFrom(active) && !typeof(PaintTool).IsAssignableFrom(active) &&
                                 active != typeof(Painting.RulePaintTool);
                bool painting = active != null && (typeof(PaintTool).IsAssignableFrom(active) || active == typeof(FillTool) || active == typeof(EyedropperTool));
                _palette.style.display = painting || (sculpting && PaintSettings.SculptWithActiveMaterial) ? DisplayStyle.Flex : DisplayStyle.None;
                _sculptOverride.style.display = sculpting ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (_paint != null)
            {
                _paint.style.display = active != null && typeof(PaintTool).IsAssignableFrom(active) ? DisplayStyle.Flex : DisplayStyle.None;
            }

            foreach ((Type tool, VisualElement section) in _toolSections)
            {
                section.style.display = active == tool ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        private void Refresh()
        {
            if (_timing != null)
            {
                SculptTimings t = BrushSession.instance.Timings;
                _timing.text = t.StrokeDabs == 0 && t.LastOpMs == 0.0
                    ? "Dab timing appears after the first stroke."
                    : $"Last dab: op {t.LastOpMs:F1} ms, visible after {t.LastVisibleMs:F1} ms (stroke max {t.StrokeMaxVisibleMs:F1} ms), {t.LastBricksWritten} bricks";
            }

            _levelHeight?.SetValueWithoutNotify(Settings.LevelHeight);
            if (_swatches != null)
            {
                RefreshPalette();
            }

            if (_classesStatus != null)
            {
                _classesStatus.text = PaintSettings.SurfaceClassesStatus;
            }

            if (_fillStatus != null)
            {
                AuthoringContext context = WorldTool.FindContext();
                FillTask task = context != null ? context.GetService<FillTask>() : null;
                _fillStatus.text = task != null ? task.Status : "";
            }
            if (_caveStatus != null)
            {
                CaveTool cave = ActiveCaveTool();
                _caveStatus.text = cave != null ? cave.Status : "";
            }

            if (_cliffStatus != null)
            {
                CliffTool cliff = ActiveCliffTool();
                _cliffStatus.text = cliff != null ? cliff.Status : "";
            }

            if (_eyedropper != null)
            {
                _eyedropper.text = BrushSession.instance.EyedropperArmed ? "Click…" : "Pick";
            }

            BrushState state = BrushSession.instance.State;
            _size?.SetValueWithoutNotify(state.Size);
            _strength?.SetValueWithoutNotify(state.Strength);
            _invert?.SetValueWithoutNotify(state.Invert);
            if (_brush != null && state.Brush != null && _brush.value != state.Brush && _brush.choices.Contains(state.Brush))
            {
                _brush.SetValueWithoutNotify(state.Brush);
            }
        }

        private static void Apply(System.Action<BrushState> change)
        {
            change(BrushSession.instance.State);
            BrushSession.instance.NotifyChanged();
            SceneView.RepaintAll();
        }
    }
}
