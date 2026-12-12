using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>
    /// Base of the foliage tools (T-25, FO-10, FO-11): brush tools on the shared <see cref="WorldTool"/> stroke (fixed
    /// dab spacing, so results do not depend on mouse speed). They work on the types selected and enabled in the
    /// <see cref="FoliagePaletteOverlay"/>. A stroke is one undo step in the world's <see cref="FoliageUndoStack"/>.
    /// </summary>
    public abstract class FoliageTool : WorldTool
    {
        private readonly HashSet<int> _typeIds = new HashSet<int>();
        private FoliagePainter _painter;
        private FoliageUndoStack _undo;
        private uint _stroke;

        /// <summary>Name of the undo step.</summary>
        protected abstract string UndoName { get; }

        /// <summary>The foliage settings and palette.</summary>
        public static FoliagePaintSettings Settings => BrushSession.instance.Foliage;

        /// <summary>The operations (created on first use).</summary>
        protected FoliagePainter Painter => _painter ??= new FoliagePainter();

        /// <summary>
        /// The active brush types of a world: selected and enabled palette types, registered in the world asset and the
        /// grid's type table (T23-5) on first use.
        /// </summary>
        public static List<FoliageBrushType> ActiveTypes(AuthoringContext context)
        {
            var result = new List<FoliageBrushType>();
            FoliagePaintSettings settings = Settings;
            foreach (FoliageType type in context.Asset.FoliageTypes)
            {
                if (settings.IsActive(type))
                {
                    result.Add(FoliageBrushType.Of(type, IdOf(context, type), settings.EntryOf(type)));
                }
            }

            return result;
        }

        /// <summary>The grid table IDs of the active types (selected and enabled), or of all enabled types.</summary>
        public static void ActiveTypeIds(AuthoringContext context, bool selectedOnly, HashSet<int> ids)
        {
            ids.Clear();
            FoliagePaintSettings settings = Settings;
            foreach (FoliageType type in context.Asset.FoliageTypes)
            {
                if (type != null && settings.EntryOf(type).Enabled && (!selectedOnly || settings.EntryOf(type).Selected))
                {
                    ids.Add(IdOf(context, type));
                }
            }
        }

        /// <summary>The grid table ID of a type, registering it in the asset and the table if needed.</summary>
        public static int IdOf(AuthoringContext context, FoliageType type)
        {
            if (!ContainsType(context.Asset, type))
            {
                Undo.RecordObject(context.Asset, "Register Foliage Type");
                context.Asset.RegisterFoliageType(type);
                EditorUtility.SetDirty(context.Asset);
            }

            return context.Foliage.Types.GetOrAdd(type);
        }

        private static bool ContainsType(WorldAsset asset, FoliageType type)
        {
            foreach (FoliageType t in asset.FoliageTypes)
            {
                if (t == type)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// A salt for one dab, new for every dab of every stroke: erase, replace and modify draw their random choices
        /// with it, so that dabbing over the same spot keeps working instead of repeating the same choice.
        /// </summary>
        protected uint DabSalt(in BrushDab dab) => Hash.Hash32(new int4((int)_stroke, dab.Index, 0x5A17, 0), 0x9E3779B9u);

        /// <summary>Type IDs the current stroke works on (filled at stroke start).</summary>
        protected HashSet<int> StrokeTypes => _typeIds;

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            _stroke = Hash.Hash32(new int4((int)(EditorApplication.timeSinceStartup * 1000.0), (int)_stroke, 0x57, 0), 0x85EBCA6Bu);
            _undo = FoliageUndoStack.Of(context);
            _undo.BeginRecording();
            Painter.Recorder = _undo;
            Painter.WorldSeed = FoliagePainter.SeedOf(context.Asset);
            FoliageScatterCommands.CollectExclusions(Painter.Exclusions);
            ActiveTypeIds(context, true, _typeIds);
        }

        /// <inheritdoc/>
        protected override void AfterDabs(AuthoringContext context)
        {
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null && view.camera != null)
            {
                EditorWorldHost.FoliageViewOf(context).Update(view.camera.transform.position);
            }

            SceneView.RepaintAll();
        }

        /// <inheritdoc/>
        protected override void StrokeEnd(AuthoringContext context)
        {
            _undo?.EndRecording(UndoName);
            _undo = null;
            if (_painter != null)
            {
                _painter.Recorder = null;
            }
        }

        /// <inheritdoc/>
        protected override void OnDisable()
        {
            base.OnDisable();
            _painter?.Dispose();
            _painter = null;
        }
    }

    /// <summary>Menu switch for terrain following (T-26): <see cref="FoliagePaintSettings.UpdateOnSculpt"/>.</summary>
    public static class FoliageSculptMenu
    {
        private const string MenuPath = "Tools/Low Poly Worldbuilder/Foliage/Update Foliage on Sculpt";

        /// <summary>Turns terrain following on or off for the session.</summary>
        [MenuItem(MenuPath, false, 80)]
        public static void Toggle()
        {
            FoliagePaintSettings settings = BrushSession.instance.Foliage;
            settings.UpdateOnSculpt = !settings.UpdateOnSculpt;
            BrushSession.instance.NotifyChanged();
        }

        [MenuItem(MenuPath, true)]
        private static bool Validate()
        {
            Menu.SetChecked(MenuPath, BrushSession.instance.Foliage.UpdateOnSculpt);
            return true;
        }
    }

    /// <summary>Paint foliage (FO-10): tops the selected types up to their density; Ctrl held erases them.</summary>
    [EditorTool("Paint Foliage")]
    public sealed class FoliagePaintTool : FoliageTool
    {
        private List<FoliageBrushType> _types;

        /// <inheritdoc/>
        protected override string UndoName => "Paint Foliage";

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            base.StrokeBegin(context);
            _types = ActiveTypes(context);
            if (_types.Count == 0)
            {
                SceneView.lastActiveSceneView?.ShowNotification(new GUIContent("Select a foliage type in the Foliage palette."), 1.5);
            }
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            if (strength < 0f)
            {
                Painter.Erase(context.Foliage, shape, -strength, StrokeTypes, DabSalt(dab));
            }
            else if (_types != null)
            {
                Painter.Paint(context.Field, context.Foliage, shape, strength, _types);
            }
        }

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Foliage/Paint Foliage", false, 60)]
        public static void Select() => ToolManager.SetActiveTool<FoliagePaintTool>();
    }

    /// <summary>Erase foliage (FO-11): removes the selected types, or every enabled type (palette option).</summary>
    [EditorTool("Erase Foliage")]
    public sealed class FoliageEraseTool : FoliageTool
    {
        /// <inheritdoc/>
        protected override string UndoName => "Erase Foliage";

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            base.StrokeBegin(context);
            ActiveTypeIds(context, Settings.EraseSelectedOnly, StrokeTypes);
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength) =>
            Painter.Erase(context.Foliage, shape, math.abs(strength), StrokeTypes, DabSalt(dab));

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Foliage/Erase Foliage", false, 61)]
        public static void Select() => ToolManager.SetActiveTool<FoliageEraseTool>();
    }

    /// <summary>Replace foliage (FO-11): turns the selected types into the palette's replace target.</summary>
    [EditorTool("Replace Foliage")]
    public sealed class FoliageReplaceTool : FoliageTool
    {
        private FoliageType _target;
        private int _targetId = -1;

        /// <inheritdoc/>
        protected override string UndoName => "Replace Foliage";

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            base.StrokeBegin(context);
            _target = null;
            foreach (FoliageType t in context.Asset.FoliageTypes)
            {
                if (t != null && t.Guid == Settings.ReplaceTarget)
                {
                    _target = t;
                }
            }

            _targetId = _target != null ? IdOf(context, _target) : -1;
            if (_target == null)
            {
                SceneView.lastActiveSceneView?.ShowNotification(new GUIContent("Choose the type to replace with in the Foliage palette."), 1.5);
            }
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            if (_target != null)
            {
                Painter.Replace(context.Foliage, shape, math.abs(strength), StrokeTypes, _targetId, _target, DabSalt(dab));
            }
        }

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Foliage/Replace Foliage", false, 62)]
        public static void Select() => ToolManager.SetActiveTool<FoliageReplaceTool>();
    }

    /// <summary>Modify foliage (FO-11): scales or turns the selected types inside the brush; Ctrl held reverses.</summary>
    [EditorTool("Modify Foliage")]
    public sealed class FoliageModifyTool : FoliageTool
    {
        /// <inheritdoc/>
        protected override string UndoName => "Modify Foliage";

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            Painter.Modify(context.Foliage, shape, strength, Settings.ModifyMode, StrokeTypes, DabSalt(dab));
            if (Painter.LastScaleLimitHits > 0 && !_limitShown)
            {
                _limitShown = true;
                SceneView.lastActiveSceneView?.ShowNotification(
                    new GUIContent($"Scale limit reached ({FoliagePainter.MinScale:0.##}× to {FoliagePainter.MaxScale:0}×)"), 1.5);
            }
        }

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            base.StrokeBegin(context);
            _limitShown = false;
        }

        private bool _limitShown;

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Foliage/Modify Foliage", false, 63)]
        public static void Select() => ToolManager.SetActiveTool<FoliageModifyTool>();
    }

    /// <summary>Re-randomise foliage (FO-11): draws variant, rotation and scale again for the selected types.</summary>
    [EditorTool("Re-randomise Foliage")]
    public sealed class FoliageRerandomizeTool : FoliageTool
    {
        private uint _salt;

        /// <inheritdoc/>
        protected override string UndoName => "Re-randomise Foliage";

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            base.StrokeBegin(context);
            _salt = Hash.Hash32((int)(EditorApplication.timeSinceStartup * 1000.0), 0xB5297A4Du) | 1u;
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength) =>
            Painter.Rerandomize(context.Foliage, shape, math.abs(strength), StrokeTypes, _salt);

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Foliage/Re-randomise Foliage", false, 64)]
        public static void Select() => ToolManager.SetActiveTool<FoliageRerandomizeTool>();
    }

    /// <summary>
    /// Select and move foliage (FO-11): click an instance to select it (Shift adds or removes), drag the brush to select
    /// every instance of the selected types inside it (Ctrl held deselects), then move and turn the selection with the
    /// standard handles (W move, E rotate). Delete removes the selection, Escape clears it. Moved instances snap back
    /// onto the surface when the palette's option is on.
    /// </summary>
    [EditorTool("Select Foliage")]
    public sealed class FoliageSelectTool : FoliageTool
    {
        private readonly HashSet<FoliageSelectionItem> _selection = new HashSet<FoliageSelectionItem>();
        private readonly List<FoliageSelectionItem> _items = new List<FoliageSelectionItem>();
        private readonly HashSet<FoliageSelectionItem> _brushHits = new HashSet<FoliageSelectionItem>();
        private readonly List<float3> _positions = new List<float3>();
        private readonly List<FoliageInstance> _instances = new List<FoliageInstance>();
        private FoliageUndoStack _handleUndo;
        private quaternion _handleRotation = quaternion.identity;
        private bool _clickPending;

        /// <inheritdoc/>
        protected override string UndoName => "Select Foliage";

        /// <summary>The selected instances.</summary>
        public IReadOnlyCollection<FoliageSelectionItem> Selection => _selection;

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            ActiveTypeIds(context, true, StrokeTypes);
            _clickPending = true;
            bool additive = Event.current != null && (Event.current.shift || EditorGUI.actionKey);
            if (!additive)
            {
                _selection.Clear();
            }

            Ray ray = HandleUtility.GUIPointToWorldRay(Event.current != null ? Event.current.mousePosition : Vector2.zero);
            if (HasCursorHit && Painter.Pick(context.Foliage, ray, CursorHit.Position, 3f, StrokeTypes, out FoliageSelectionItem item))
            {
                if (!_selection.Add(item))
                {
                    _selection.Remove(item);
                }
            }
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            if (dab.Index == 0)
            {
                return; // the click itself picks a single instance
            }

            _clickPending = false;
            _brushHits.Clear();
            Painter.SelectInBrush(context.Foliage, shape, StrokeTypes, _brushHits);
            if (strength < 0f)
            {
                _selection.ExceptWith(_brushHits);
            }
            else
            {
                _selection.UnionWith(_brushHits);
            }
        }

        /// <inheritdoc/>
        protected override void StrokeEnd(AuthoringContext context)
        {
            _clickPending = false;
            SceneView.RepaintAll();
        }

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            if (context == null)
            {
                return;
            }

            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace) && _selection.Count > 0)
            {
                FoliageUndoStack undo = FoliageUndoStack.Of(context);
                undo.BeginRecording();
                Painter.Recorder = undo;
                Painter.Delete(context.Foliage, _selection);
                Painter.Recorder = null;
                undo.EndRecording("Delete Foliage");
                _selection.Clear();
                AfterDabs(context);
                e.Use();
                return;
            }

            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape && _selection.Count > 0)
            {
                _selection.Clear();
                e.Use();
                return;
            }

            DrawSelection(context);
            if (_selection.Count == 0 || _clickPending)
            {
                return;
            }

            float3 pivot = Pivot(context);
            if (BrushSession.instance.Foliage.RotateHandle)
            {
                EditorGUI.BeginChangeCheck();
                Quaternion turned = Handles.RotationHandle(_handleRotation, pivot);
                if (EditorGUI.EndChangeCheck())
                {
                    quaternion delta = math.mul((quaternion)turned, math.inverse(_handleRotation));
                    _handleRotation = turned;
                    ApplyTransform(context, pivot, float3.zero, delta);
                }
            }
            else
            {
                EditorGUI.BeginChangeCheck();
                Vector3 moved = Handles.PositionHandle(pivot, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    ApplyTransform(context, pivot, (float3)moved - pivot, quaternion.identity);
                }
            }

            if (_handleUndo != null && GUIUtility.hotControl == 0)
            {
                // The handle drag ended: one undo step, then snap once.
                if (Settings.SnapToSurface)
                {
                    _items.Clear();
                    _items.AddRange(_selection);
                    Painter.Transform(context.Foliage, _items, pivot, float3.zero, quaternion.identity, context.Field);
                    ReplaceSelection(_items);
                }

                Painter.Recorder = null;
                _handleUndo.EndRecording("Move Foliage");
                _handleUndo = null;
                _handleRotation = quaternion.identity;
                AfterDabs(context);
            }
        }

        private void ApplyTransform(AuthoringContext context, float3 pivot, float3 delta, quaternion rotation)
        {
            if (_handleUndo == null)
            {
                _handleUndo = FoliageUndoStack.Of(context);
                _handleUndo.BeginRecording();
                Painter.Recorder = _handleUndo;
            }

            _items.Clear();
            _items.AddRange(_selection);
            Painter.Transform(context.Foliage, _items, pivot, delta, rotation);
            ReplaceSelection(_items);
            AfterDabs(context);
        }

        private void ReplaceSelection(List<FoliageSelectionItem> items)
        {
            _selection.Clear();
            _selection.UnionWith(items);
        }

        private float3 Pivot(AuthoringContext context)
        {
            _positions.Clear();
            Painter.Resolve(context.Foliage, _selection, _positions, null);
            float3 sum = float3.zero;
            foreach (float3 p in _positions)
            {
                sum += p;
            }

            return _positions.Count > 0 ? sum / _positions.Count : float3.zero;
        }

        private void DrawSelection(AuthoringContext context)
        {
            if (Event.current.type != EventType.Repaint || _selection.Count == 0)
            {
                return;
            }

            _positions.Clear();
            _instances.Clear();
            Painter.Resolve(context.Foliage, _selection, _positions, _instances);
            using (new Handles.DrawingScope(new Color(1f, 0.6f, 0.1f)))
            {
                for (int i = 0; i < _positions.Count && i < 4000; i++)
                {
                    float3 p = _positions[i];
                    float3 up = math.mul(_instances[i].GetRotation(), new float3(0f, 1f, 0f));
                    float h = math.max(0.3f, _instances[i].GetScale().y);
                    Handles.DrawLine(p, p + up * h, 2f);
                    Handles.DrawWireDisc(p, up, 0.25f * h);
                }
            }
        }

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Foliage/Select Foliage", false, 65)]
        public static void Select() => ToolManager.SetActiveTool<FoliageSelectTool>();
    }
}
