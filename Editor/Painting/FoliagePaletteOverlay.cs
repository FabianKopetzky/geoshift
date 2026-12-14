using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Foliage;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// Scene view overlay with the foliage palette (FO-04), shown while a <see cref="FoliageTool"/> is active: the world's
    /// foliage types with thumbnails and a search field. Click selects a type (Shift or Ctrl adds or removes), the check
    /// box enables or locks it, and the section below holds the selected type's brush overrides and the tools' options.
    /// Dropping a foliage type into <i>Add type</i> registers it in the world.
    /// </summary>
    [Overlay(typeof(SceneView), OverlayId, "Foliage", true)]
    public sealed class FoliagePaletteOverlay : Overlay, ITransientOverlay
    {
        /// <summary>Overlay identifier.</summary>
        public const string OverlayId = "lpw-foliage-palette";

        private static readonly Color s_Selected = new Color(0.24f, 0.48f, 0.9f, 0.45f);

        private VisualElement _list;
        private VisualElement _details;
        private VisualElement _options;
        private string _signature;
        private bool _loadingPreviews;

        /// <inheritdoc/>
        public bool visible => !Windows.WorldWindow.IsOpen && ToolManager.activeToolType != null && typeof(FoliageTool).IsAssignableFrom(ToolManager.activeToolType);

        private static FoliagePaintSettings Settings => BrushSession.instance.Foliage;

        /// <inheritdoc/>
        public override VisualElement CreatePanelContent()
        {
            var root = new VisualElement { style = { minWidth = 280, maxWidth = 340 } };
            var search = new ToolbarSearchField { value = Settings.Search };
            search.style.width = new StyleLength(StyleKeyword.Auto);
            search.RegisterValueChangedCallback(e =>
            {
                Settings.Search = e.newValue;
                Rebuild();
            });
            root.Add(search);

            var add = new ObjectField("Add type") { objectType = typeof(FoliageType), allowSceneObjects = false };
            add.RegisterValueChangedCallback(e =>
            {
                if (e.newValue is FoliageType type && WorldTool.FindContext() is AuthoringContext context)
                {
                    FoliageTool.IdOf(context, type);
                    Settings.Select(type, context.Asset.FoliageTypes, false);
                    Changed();
                }

                add.SetValueWithoutNotify(null);
            });
            root.Add(add);

            var follow = new Toggle("Update foliage on sculpt")
            {
                value = Settings.UpdateOnSculpt,
                tooltip = "Sculpt strokes move foliage back onto the changed surface, or remove it when no surface is near (each type can opt out).",
            };
            follow.RegisterValueChangedCallback(e =>
            {
                Settings.UpdateOnSculpt = e.newValue;
                BrushSession.instance.NotifyChanged();
            });
            root.Add(follow);

            _list = new ScrollView { style = { maxHeight = 280, marginTop = 2 } };
            root.Add(_list);
            _details = new VisualElement { style = { marginTop = 4 } };
            root.Add(_details);
            _options = new VisualElement { style = { marginTop = 4 } };
            root.Add(_options);
            Rebuild();
            root.schedule.Execute(Poll).Every(500);
            return root;
        }

        private void Poll()
        {
            AuthoringContext context = WorldTool.FindContext();
            string signature = Signature(context);
            if (signature != _signature || (_loadingPreviews && !AssetPreview.IsLoadingAssetPreviews()))
            {
                Rebuild();
            }
        }

        private static string Signature(AuthoringContext context)
        {
            if (context == null)
            {
                return "none";
            }

            var sb = new System.Text.StringBuilder();
            foreach (FoliageType t in context.Asset.FoliageTypes)
            {
                sb.Append(t != null ? t.name : "-").Append(t != null ? t.Revision : 0).Append('|');
            }

            sb.Append(ToolManager.activeToolType?.Name);
            return sb.ToString();
        }

        private void Changed()
        {
            BrushSession.instance.NotifyChanged();
            Rebuild();
        }

        private void Rebuild()
        {
            if (_list == null)
            {
                return;
            }

            AuthoringContext context = WorldTool.FindContext();
            _signature = Signature(context);
            _list.Clear();
            _details.Clear();
            _options.Clear();
            if (context == null)
            {
                _list.Add(new HelpBox("Open a World Scene to paint foliage.", HelpBoxMessageType.Info));
                return;
            }

            FoliagePaintSettings settings = Settings;
            IReadOnlyList<FoliageType> types = context.Asset.FoliageTypes;
            string search = settings.Search.Trim();
            _loadingPreviews = false;
            int shown = 0;
            foreach (FoliageType type in types)
            {
                if (type == null || (search.Length > 0 && type.name.IndexOf(search, System.StringComparison.OrdinalIgnoreCase) < 0))
                {
                    continue;
                }

                _list.Add(Row(context, type, settings.EntryOf(type)));
                shown++;
            }

            if (shown == 0)
            {
                _list.Add(new HelpBox(types.Count == 0 ? "No foliage types yet: drop one into Add type (create them with Assets > Create > Low Poly Worldbuilder > Foliage Type from Prefab)." : "No type matches the search.",
                    HelpBoxMessageType.Info));
            }

            BuildDetails(context, settings);
            BuildOptions(context, settings);
        }

        private VisualElement Row(AuthoringContext context, FoliageType type, FoliagePaletteEntry entry)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, paddingLeft = 2, paddingTop = 1, paddingBottom = 1 } };
            if (entry.Selected)
            {
                row.style.backgroundColor = s_Selected;
            }

            var enabled = new Toggle { value = entry.Enabled, tooltip = "Enabled: tools may paint or edit this type. Off locks it." };
            enabled.RegisterValueChangedCallback(e =>
            {
                entry.Enabled = e.newValue;
                Changed();
            });
            row.Add(enabled);

            GameObject prefab = type.Variants.Count > 0 ? type.Variants[0].Prefab : null;
            Texture2D preview = prefab != null ? AssetPreview.GetAssetPreview(prefab) : null;
            if (preview == null && prefab != null)
            {
                _loadingPreviews = true;
            }

            var image = new Image { image = preview != null ? preview : AssetPreview.GetMiniThumbnail(type), style = { width = 36, height = 36, marginRight = 4 } };
            row.Add(image);
            var label = new Label(type.name) { style = { flexGrow = 1, unityFontStyleAndWeight = entry.Enabled ? FontStyle.Normal : FontStyle.Italic } };
            label.tooltip = $"Density {type.Density:0.##}/m², draw distance {type.DrawDistance:0} m";
            row.Add(label);
            row.RegisterCallback<MouseDownEvent>(e =>
            {
                if (e.button != 0)
                {
                    return;
                }

                if (e.clickCount == 2)
                {
                    Selection.activeObject = type;
                }

                Settings.Select(type, context.Asset.FoliageTypes, e.shiftKey || e.actionKey);
                Changed();
                e.StopPropagation();
            });
            return row;
        }

        private void BuildDetails(AuthoringContext context, FoliagePaintSettings settings)
        {
            FoliageType first = null;
            int selected = 0;
            foreach (FoliageType t in context.Asset.FoliageTypes)
            {
                if (t != null && settings.EntryOf(t).Selected)
                {
                    first = first ?? t;
                    selected++;
                }
            }

            if (first == null)
            {
                _details.Add(new Label("Select a type to paint it.") { style = { unityFontStyleAndWeight = FontStyle.Italic } });
                return;
            }

            FoliagePaletteEntry entry = settings.EntryOf(first);
            _details.Add(new Label(selected > 1 ? $"Brush overrides: {first.name} (+{selected - 1} more selected)" : $"Brush overrides: {first.name}")
                { style = { unityFontStyleAndWeight = FontStyle.Bold } });
            AddOverride(entry.OverrideDensity, v => entry.OverrideDensity = v, new FloatField("Density /m²") { value = entry.Density }, v => entry.Density = Mathf.Max(0f, v),
                $"Type: {first.Density:0.##}");
            var align = new Slider("Align to surface", 0f, 1f) { value = entry.AlignToSurface, showInputField = true };
            AddOverride(entry.OverrideAlign, v => entry.OverrideAlign = v, align, v => entry.AlignToSurface = v, $"Type: {first.Variation.AlignToNormal:0.##}");
            var scale = new Vector2Field("Scale range") { value = entry.ScaleRange };
            var scaleRow = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            var scaleToggle = new Toggle { value = entry.OverrideScale, tooltip = "Override the type's scale range" };
            scaleToggle.RegisterValueChangedCallback(e =>
            {
                entry.OverrideScale = e.newValue;
                Changed();
            });
            scale.SetEnabled(entry.OverrideScale);
            scale.style.flexGrow = 1;
            scale.RegisterValueChangedCallback(e =>
            {
                entry.ScaleRange = e.newValue;
                BrushSession.instance.NotifyChanged();
            });
            scaleRow.Add(scaleToggle);
            scaleRow.Add(scale);
            _details.Add(scaleRow);
        }

        private void AddOverride(bool on, System.Action<bool> setOn, BaseField<float> field, System.Action<float> setValue, string typeValue)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            var toggle = new Toggle { value = on, tooltip = "Override the type's value (" + typeValue + ")" };
            toggle.RegisterValueChangedCallback(e =>
            {
                setOn(e.newValue);
                Changed();
            });
            field.SetEnabled(on);
            field.style.flexGrow = 1;
            field.RegisterValueChangedCallback(e =>
            {
                setValue(e.newValue);
                BrushSession.instance.NotifyChanged();
            });
            row.Add(toggle);
            row.Add(field);
            _details.Add(row);
        }

        private void BuildOptions(AuthoringContext context, FoliagePaintSettings settings)
        {
            System.Type tool = ToolManager.activeToolType;
            if (tool == typeof(FoliageEraseTool))
            {
                var only = new Toggle("Only selected types") { value = settings.EraseSelectedOnly, tooltip = "Off: erase every enabled type." };
                only.RegisterValueChangedCallback(e =>
                {
                    settings.EraseSelectedOnly = e.newValue;
                    Changed();
                });
                _options.Add(only);
            }
            else if (tool == typeof(FoliageReplaceTool))
            {
                var choices = new List<FoliageType>();
                FoliageType current = null;
                foreach (FoliageType t in context.Asset.FoliageTypes)
                {
                    if (t != null)
                    {
                        choices.Add(t);
                        current = t.Guid == settings.ReplaceTarget ? t : current;
                    }
                }

                if (choices.Count > 0)
                {
                    var popup = new PopupField<FoliageType>("Replace with", choices, current ?? choices[0], t => t.name, t => t.name);
                    if (current == null)
                    {
                        settings.ReplaceTarget = choices[0].Guid;
                    }

                    popup.RegisterValueChangedCallback(e =>
                    {
                        settings.ReplaceTarget = e.newValue.Guid;
                        Changed();
                    });
                    _options.Add(popup);
                }
            }
            else if (tool == typeof(FoliageModifyTool))
            {
                var mode = new EnumField("Modify", settings.ModifyMode);
                mode.RegisterValueChangedCallback(e =>
                {
                    settings.ModifyMode = (FoliageModifyMode)e.newValue;
                    Changed();
                });
                _options.Add(mode);
                _options.Add(new Label("Ctrl held: shrink or turn back.") { style = { unityFontStyleAndWeight = FontStyle.Italic } });
            }
            else if (tool == typeof(FoliageSelectTool))
            {
                var snap = new Toggle("Snap to surface") { value = settings.SnapToSurface };
                snap.RegisterValueChangedCallback(e =>
                {
                    settings.SnapToSurface = e.newValue;
                    Changed();
                });
                _options.Add(snap);
                var handle = new Toggle("Rotate handle") { value = settings.RotateHandle, tooltip = "Off: move handle. On: rotation handle." };
                handle.RegisterValueChangedCallback(e =>
                {
                    settings.RotateHandle = e.newValue;
                    Changed();
                    SceneView.RepaintAll();
                });
                _options.Add(handle);
                _options.Add(new Label("Click: select · Shift: add · drag: brush select · Ctrl drag: deselect · Del: delete · Esc: clear")
                    { style = { whiteSpace = WhiteSpace.Normal, unityFontStyleAndWeight = FontStyle.Italic } });
            }
            else if (tool == typeof(FoliagePaintTool))
            {
                _options.Add(new Label("Strength = share of the target density. Ctrl held: erase the selected types.")
                    { style = { whiteSpace = WhiteSpace.Normal, unityFontStyleAndWeight = FontStyle.Italic } });
            }
        }
    }
}
