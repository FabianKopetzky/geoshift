using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.ShortcutManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Base class of every brush-driven world tool (T-08). Picks the terrain under the mouse by raycasting the field
    /// (ST-21), draws the brush cursor (disc on the surface, falloff ring and volume wireframe, BR-06), and turns mouse
    /// drags into a stroke: <see cref="StrokeBegin"/>, one <see cref="Dab"/> per <see cref="BrushDab"/> at a fixed spacing,
    /// then <see cref="StrokeEnd"/>. Brush settings come from the shared <see cref="BrushSession"/> (BR-01).
    /// </summary>
    /// <remarks>Ctrl (Cmd on macOS) held inverts and Shift held smooths (BR-08); <see cref="BrushShortcuts"/> holds the
    /// rebindable keys. Derived tools add the <c>[EditorTool]</c> attribute.</remarks>
    public abstract class WorldTool : EditorTool
    {
        private static readonly int s_ControlHint = "LowPolyWorldbuilder.WorldTool".GetHashCode();
        private readonly List<BrushDab> _dabs = new List<BrushDab>();
        private readonly List<(BrushDab Dab, float3 View)> _symmetric = new List<(BrushDab, float3)>(4);
        private readonly BrushStrokeSampler _sampler = new BrushStrokeSampler();
        private readonly Vector3[] _ring = new Vector3[65];
        private NativeScope _scope;
        private FieldRaycaster _raycaster;
        private WorldToolShortcutContext _shortcuts;
        private AuthoringContext _strokeContext;
        private uint _strokeSeed;
        private int _strokeCount;
        private bool _dragActive;

        /// <summary>Largest picking distance in metres.</summary>
        public float MaxPickDistance { get; set; } = 10000f;

        /// <summary>True if the last pick hit the terrain.</summary>
        public bool HasCursorHit { get; private set; }

        /// <summary>The last terrain hit under the mouse.</summary>
        public FieldHit CursorHit { get; private set; }

        /// <summary>True if <see cref="CursorHit"/> was placed in the air (BR-07) because the ray hit no terrain.</summary>
        public bool CursorInAir { get; private set; }

        /// <summary>
        /// Brush position for a ray that hit nothing, with air placement (BR-07): <paramref name="distance"/> metres along
        /// the ray, facing the camera.
        /// </summary>
        public static FieldHit AirHit(Ray ray, float distance)
        {
            float3 direction = math.normalizesafe((float3)ray.direction, new float3(0f, 0f, 1f));
            return new FieldHit { Position = (float3)ray.origin + direction * distance, Normal = -direction, Distance = distance };
        }

        /// <summary>Camera forward direction of the last pick.</summary>
        public float3 ViewDirection { get; private set; } = new float3(0f, 0f, 1f);

        /// <summary>True while a stroke is in progress.</summary>
        public bool InStroke => _sampler.Active || _dragActive;

        /// <summary>
        /// True (default) for brush tools that apply dabs along the stroke. Drag tools (T-10: Extrude, Undercut) return
        /// false and get <see cref="StrokeDrag"/> with the mouse ray instead.
        /// </summary>
        protected virtual bool UsesDabs => true;

        /// <summary>The world tool that is active now, or null (the World window draws its settings).</summary>
        public static WorldTool Active { get; private set; }

        /// <summary>False for tools whose settings have no brush (Region, Measure): the World window hides the brush.</summary>
        public virtual bool ShowsBrushSettings => true;

        /// <summary>False for tools that pick whole tiles or points instead of painting (Expand World): no brush cursor.</summary>
        protected virtual bool DrawsBrushCursor => true;

        /// <summary>True if the tool draws extra IMGUI settings (<see cref="SettingsGUI"/>) in the World window.</summary>
        public virtual bool HasSettingsGUI => false;

        /// <summary>The tool's own settings, drawn in the World window (and in a Scene view panel while it is closed).</summary>
        public virtual void SettingsGUI()
        {
        }

        /// <summary>
        /// Screen rectangle of a panel the tool draws in the Scene view; clicks inside never start a stroke (T-42 fix).
        /// </summary>
        protected virtual Rect ScenePanelRect => Rect.zero;

        /// <summary>
        /// Shift + mouse wheel (T-42): by default scales the brush size. <paramref name="steps"/> is positive for wheel up.
        /// </summary>
        protected virtual void ShiftScroll(AuthoringContext context, float steps)
        {
            Brush.ScaleSize(math.pow(1.1f, steps));
        }

        /// <summary>Mouse position (GUI points) where the current stroke started.</summary>
        protected Vector2 StrokeStartMouse { get; private set; }

        /// <summary>Strokes completed since the tool was activated.</summary>
        public int StrokeCount => _strokeCount;

        /// <summary>Native memory owner of this tool (freed when the tool is disabled).</summary>
        protected NativeScope Scope
        {
            get
            {
                EnsureNative();
                return _scope;
            }
        }

        /// <summary>The shared brush settings.</summary>
        public static BrushState Brush => BrushSession.instance.State;

        /// <summary>The first loaded world in the open scenes, or null.</summary>
        public static AuthoringContext FindContext()
        {
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            return world != null ? world.Context : null;
        }

        /// <summary>
        /// Raycasts the world's field, limited to its tile extent. Usable without an active tool (tests, other tools).
        /// </summary>
        public bool Pick(AuthoringContext context, Ray ray, out FieldHit hit)
        {
            hit = default;
            if (context == null)
            {
                return false;
            }

            EnsureNative();
            return _raycaster.Raycast(context.Field, ray.origin, ray.direction, MaxPickDistance, context.Extent, out hit);
        }

        /// <summary>Called once when a stroke starts, before its first dab.</summary>
        protected virtual void StrokeBegin(AuthoringContext context)
        {
        }

        /// <summary>Applies one dab. <paramref name="strength"/> includes jitter and is negated when inverted.</summary>
        /// <param name="context">The world being edited.</param>
        /// <param name="shape">The placed brush stamp.</param>
        /// <param name="dab">Position, normal and index of the dab.</param>
        /// <param name="strength">Signed strength, -1 to 1.</param>
        protected abstract void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength);

        /// <summary>
        /// Drag tools only (<see cref="UsesDabs"/> false): called for every mouse drag of a stroke with the mouse ray,
        /// whether or not it hits the terrain. <see cref="AfterDabs"/> follows.
        /// </summary>
        /// <param name="context">The world being edited.</param>
        /// <param name="ray">World ray under the mouse.</param>
        /// <param name="mousePosition">Mouse position in GUI points.</param>
        protected virtual void StrokeDrag(AuthoringContext context, Ray ray, Vector2 mousePosition)
        {
        }

        /// <summary>
        /// Called at the start of every scene view event, before the tool handles the mouse: draw handles and gizmos,
        /// react to keys. Using the event (<c>Event.Use</c>) keeps the tool from starting a stroke with it.
        /// </summary>
        protected virtual void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
        }

        /// <summary>Called after the dabs of one mouse event were applied (at least one), for example to remesh once.</summary>
        protected virtual void AfterDabs(AuthoringContext context)
        {
        }

        /// <summary>Called once when the stroke ends (mouse up, tool change or lost focus).</summary>
        protected virtual void StrokeEnd(AuthoringContext context)
        {
        }

        /// <inheritdoc/>
        public override void OnActivated()
        {
            Active = this;
            EnsureNative();
            _shortcuts = new WorldToolShortcutContext { Tool = this };
            ShortcutManager.RegisterContext(_shortcuts);
            if (Brush.Brush == null)
            {
                Brush.Brush = BrushLibrary.LoadDefault();
            }
        }

        /// <inheritdoc/>
        public override void OnWillBeDeactivated()
        {
            if (Active == this)
            {
                Active = null;
            }

            FinishStroke();
            if (_shortcuts != null)
            {
                ShortcutManager.UnregisterContext(_shortcuts);
                _shortcuts = null;
            }

            HasCursorHit = false;
        }

        /// <inheritdoc/>
        public override void OnToolGUI(EditorWindow window)
        {
            if (!(window is SceneView view))
            {
                return;
            }

            Event e = Event.current;
            int id = GUIUtility.GetControlID(s_ControlHint, FocusType.Passive);
            BrushState brush = Brush;
            brush.InvertHeld = EditorGUI.actionKey;
            brush.SmoothHeld = e.shift;
            if (e.type == EventType.MouseDown || e.type == EventType.MouseDrag)
            {
                // Pen pressure (BR-10); the mouse always counts as full pressure.
                brush.Pressure = e.pointerType == PointerType.Pen ? Mathf.Clamp01(e.pressure) : 1f;
            }
            AuthoringContext context = FindContext();
            if (e.type == EventType.ScrollWheel && e.shift && !e.alt && !InStroke)
            {
                // Shift + wheel; some platforms turn a shifted wheel into a horizontal one.
                float delta = Mathf.Abs(e.delta.y) >= Mathf.Abs(e.delta.x) ? e.delta.y : e.delta.x;
                if (delta != 0f)
                {
                    ShiftScroll(context, -Mathf.Sign(delta));
                    e.Use();
                    view.Repaint();
                    return;
                }
            }

            ToolGUI(context, view, e);
            if (e.type == EventType.Used)
            {
                return;
            }
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape && !InStroke)
            {
                // T-42: Esc leaves the tool unless the tool used it (to cancel a preview, a path or a selection).
                ToolManager.RestorePreviousPersistentTool();
                e.Use();
                return;
            }

            switch (e.GetTypeForControl(id))
            {
                case EventType.Layout:
                    HandleUtility.AddDefaultControl(id);
                    break;

                case EventType.MouseMove:
                    UpdateCursor(context, view, e.mousePosition);
                    view.Repaint();
                    break;

                case EventType.MouseDown:
                    if (e.button == 0 && !e.alt && context != null && context.IsBusy)
                    {
                        view.ShowNotification(new GUIContent("The world is busy (a fill is running)."), 1.5);
                        e.Use();
                    }
                    else if (e.button == 0 && !e.alt && context != null && !ScenePanelRect.Contains(e.mousePosition) && UpdateCursor(context, view, e.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        BeginStroke(context);
                        e.Use();
                    }

                    break;

                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        if (_dragActive)
                        {
                            UpdateCursor(context, view, e.mousePosition);
                            if (context == _strokeContext)
                            {
                                StrokeDrag(_strokeContext, HandleUtility.GUIPointToWorldRay(e.mousePosition), e.mousePosition);
                                AfterDabs(_strokeContext);
                            }
                        }
                        else if (UpdateCursor(context, view, e.mousePosition) && context == _strokeContext)
                        {
                            _dabs.Clear();
                            _sampler.MoveTo(CursorHit.Position, CursorHit.Normal, _dabs);
                            ApplyDabs();
                        }

                        e.Use();
                    }

                    break;

                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        FinishStroke();
                        GUIUtility.hotControl = 0;
                        e.Use();
                    }

                    break;

                case EventType.MouseLeaveWindow:
                    HasCursorHit = false;
                    view.Repaint();
                    break;

                case EventType.Repaint:
                    if (!InStroke)
                    {
                        UpdateCursor(context, view, e.mousePosition);
                    }

                    if (HasCursorHit && context != null && !_dragActive && DrawsBrushCursor)
                    {
                        DrawCursor(brush);
                    }

                    if (UsesDabs && brush.Symmetry != SymmetryMode.Off)
                    {
                        DrawSymmetry(brush);
                    }

                    break;
            }
        }

        private bool UpdateCursor(AuthoringContext context, SceneView view, Vector2 mousePosition)
        {
            Ray ray = HandleUtility.GUIPointToWorldRay(mousePosition);
            ViewDirection = view.camera != null ? (float3)view.camera.transform.forward : (float3)ray.direction;
            HasCursorHit = Pick(context, ray, out FieldHit hit);
            CursorInAir = false;
            if (!HasCursorHit && context != null && Brush.AirPlacement)
            {
                hit = AirHit(ray, Brush.AirDistance);
                HasCursorHit = true;
                CursorInAir = true;
            }

            CursorHit = hit;
            return HasCursorHit;
        }

        private void BeginStroke(AuthoringContext context)
        {
            _strokeContext = context;
            _strokeSeed = Hash.Hash32((int)(EditorApplication.timeSinceStartup * 1000.0), 0x9E3779B9u);
            StrokeStartMouse = Event.current != null ? Event.current.mousePosition : Vector2.zero;
            if (!UsesDabs)
            {
                _dragActive = true;
                StrokeBegin(context);
                return;
            }

            StrokeBegin(context);
            _dabs.Clear();
            _sampler.Begin(CursorHit.Position, CursorHit.Normal, Brush.SpacingMetres, _dabs);
            ApplyDabs();
        }

        private void ApplyDabs()
        {
            if (_dabs.Count == 0)
            {
                return;
            }

            BrushState brush = Brush;
            float sign = brush.EffectiveInvert ? -1f : 1f;
            foreach (BrushDab dab in _dabs)
            {
                // Symmetry (BR-09): every copy is a full dab with the same jitter.
                brush.SymmetricDabs(dab, ViewDirection, _symmetric);
                foreach ((BrushDab copy, float3 view) in _symmetric)
                {
                    BrushShape shape = brush.CreateShape(copy, view, _strokeSeed, out float strength);
                    Dab(_strokeContext, shape, copy, strength * sign);
                }
            }

            _dabs.Clear();
            AfterDabs(_strokeContext);
        }

        private void FinishStroke()
        {
            if (!InStroke)
            {
                return;
            }

            if (_sampler.Active)
            {
                _sampler.End();
            }

            _dragActive = false;
            _strokeCount++;
            if (_strokeContext != null)
            {
                StrokeEnd(_strokeContext);
            }

            _strokeContext = null;
        }

        private void DrawCursor(BrushState brush)
        {
            var dab = new BrushDab { Position = CursorHit.Position, Normal = CursorHit.Normal };
            BrushShape shape = brush.CreateShape(dab, ViewDirection, 0u, out _, false);
            Color color = brush.SmoothHeld ? new Color(0.45f, 0.75f, 1f) : brush.EffectiveInvert ? new Color(1f, 0.45f, 0.35f) : new Color(1f, 0.95f, 0.6f);
            float halfLevel = BrushMath.FalloffRadiusAt(shape, 0.5f);

            using (new Handles.DrawingScope())
            {
                // Visible parts bright, hidden parts (behind terrain, e.g. from inside a cave) faint.
                Handles.zTest = UnityEngine.Rendering.CompareFunction.Greater;
                DrawShape(shape, halfLevel, new Color(color.r, color.g, color.b, 0.2f));
                Handles.zTest = UnityEngine.Rendering.CompareFunction.LessEqual;
                DrawShape(shape, halfLevel, color);
                Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
                Handles.color = color;
                float r = math.cmax(shape.Extents);
                Handles.DrawLine(shape.Center, shape.Center + CursorHit.Normal * (r * 0.35f), 2f);
                Handles.DrawWireDisc(shape.Center, CursorHit.Normal, r * 0.04f, 2f);
            }
        }

        private void DrawSymmetry(BrushState brush)
        {
            // The symmetry pivot and planes, and a faint ring at every mirrored copy of the cursor.
            Vector3 c = brush.SymmetryCenter;
            float r = math.max(brush.Size * 3f, 8f);
            using (new Handles.DrawingScope(new Color(0.55f, 0.8f, 1f, 0.8f)))
            {
                Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
                Handles.DrawWireDisc(c, Vector3.up, r * 0.08f, 2f);
                Handles.DrawLine(c, c + Vector3.up * r * 0.5f, 2f);
                SymmetryMode mode = brush.Symmetry;
                if (mode == SymmetryMode.MirrorX || mode == SymmetryMode.MirrorXZ)
                {
                    Handles.DrawDottedLine(c - Vector3.forward * r, c + Vector3.forward * r, 4f);
                }

                if (mode == SymmetryMode.MirrorZ || mode == SymmetryMode.MirrorXZ)
                {
                    Handles.DrawDottedLine(c - Vector3.right * r, c + Vector3.right * r, 4f);
                }

                if (mode == SymmetryMode.Plane)
                {
                    Vector3 along = Quaternion.Euler(0f, brush.SymmetryAngle, 0f) * Vector3.forward;
                    Handles.DrawDottedLine(c - along * r, c + along * r, 4f);
                }

                if (!HasCursorHit)
                {
                    return;
                }

                var dab = new BrushDab { Position = CursorHit.Position, Normal = CursorHit.Normal };
                brush.SymmetricDabs(dab, ViewDirection, _symmetric);
                for (int i = 1; i < _symmetric.Count; i++)
                {
                    BrushShape shape = brush.CreateShape(_symmetric[i].Dab, _symmetric[i].View, 0u, out _, false);
                    float3 x = math.mul(shape.Rotation, new float3(1f, 0f, 0f));
                    float3 z = math.mul(shape.Rotation, new float3(0f, 0f, 1f));
                    Handles.color = new Color(0.55f, 0.8f, 1f, 0.7f);
                    Ring(shape.Center, x * shape.Extents.x, z * shape.Extents.z, shape.Kind == BrushShapeKind.Box, 1.5f);
                }
            }
        }

        private void DrawShape(in BrushShape shape, float halfLevel, Color color)
        {
            Handles.color = color;
            float3 e = shape.Extents;
            quaternion q = shape.Rotation;
            float3 c = shape.Center;
            float3 x = math.mul(q, new float3(1f, 0f, 0f));
            float3 y = math.mul(q, new float3(0f, 1f, 0f));
            float3 z = math.mul(q, new float3(0f, 0f, 1f));

            // Footprint on the surface plane and the falloff ring at half weight.
            bool square = shape.Kind == BrushShapeKind.Box;
            Ring(c, x * e.x, z * e.z, square, 2.5f);
            if (halfLevel > 0.02f && halfLevel < 0.98f)
            {
                Ring(c, x * (e.x * halfLevel), z * (e.z * halfLevel), square, 1.5f);
            }

            // Volume wireframe.
            switch (shape.Kind)
            {
                case BrushShapeKind.Sphere:
                    Ring(c, x * e.x, y * e.y, false, 1f);
                    Ring(c, y * e.y, z * e.z, false, 1f);
                    break;
                case BrushShapeKind.Cylinder:
                    Ring(c + y * e.y, x * e.x, z * e.z, false, 1f);
                    Ring(c - y * e.y, x * e.x, z * e.z, false, 1f);
                    for (int i = 0; i < 4; i++)
                    {
                        float a = i * math.PI * 0.5f;
                        float3 side = x * (e.x * math.cos(a)) + z * (e.z * math.sin(a));
                        Handles.DrawLine(c + side - y * e.y, c + side + y * e.y, 1f);
                    }

                    break;
                default:
                    using (new Handles.DrawingScope(color, Matrix4x4.TRS(c, q, Vector3.one)))
                    {
                        Handles.DrawWireCube(Vector3.zero, (Vector3)(e * 2f));
                    }

                    break;
            }
        }

        private void Ring(float3 center, float3 a, float3 b, bool square, float thickness)
        {
            int n = _ring.Length - 1;
            for (int i = 0; i <= n; i++)
            {
                float angle = i * (2f * math.PI / n);
                float2 p = new float2(math.cos(angle), math.sin(angle));
                if (square)
                {
                    p /= math.cmax(math.abs(p));
                }

                _ring[i] = center + a * p.x + b * p.y;
            }

            Handles.DrawAAPolyLine(thickness * 2f, _ring);
        }

        private void EnsureNative()
        {
            if (_scope == null)
            {
                _scope = new NativeScope("WorldTool " + GetType().Name);
                _raycaster = new FieldRaycaster(_scope);
            }
        }

        /// <summary>Frees native memory (domain reload, tool destroyed).</summary>
        protected virtual void OnDisable()
        {
            FinishStroke();
            if (_shortcuts != null)
            {
                ShortcutManager.UnregisterContext(_shortcuts);
                _shortcuts = null;
            }

            _raycaster?.Dispose();
            _raycaster = null;
            _scope?.Dispose();
            _scope = null;
        }
    }

    /// <summary>Shortcut context that is active while a <see cref="WorldTool"/> is the active tool, so brush keys do not leak into other tools.</summary>
    public sealed class WorldToolShortcutContext : IShortcutContext
    {
        /// <summary>The tool that registered the context.</summary>
        public WorldTool Tool;

        /// <inheritdoc/>
        public bool active => Tool != null && ToolManager.IsActiveTool(Tool);
    }
}
