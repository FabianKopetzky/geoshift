using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Zones
{
    /// <summary>What a click does in the Zone tool.</summary>
    public enum ZoneToolMode
    {
        /// <summary>Click a zone on the terrain to select it; drag the handles of the selected zone's shapes.</summary>
        Edit,

        /// <summary>Click to draw a new shape of the session's draw kind.</summary>
        Draw,
    }

    /// <summary>
    /// Zone tool (T-34, ZN-05). <b>Edit</b> mode selects the zone under the cursor and edits its shapes with handles:
    /// polygon vertices (a "+" at each edge inserts one, Delete removes), the Y range, box centre, size and yaw, sphere
    /// centre and radius, hull points. <b>Draw</b> mode places points on the terrain (polygon, hull) or one box or sphere
    /// per click; Enter makes a new zone, Shift+Enter adds the shape to the selected zone, Backspace removes the last point,
    /// Esc cancels. Every edit is one undo step (a handle drag is one step).
    /// </summary>
    [EditorTool("Zone")]
    public sealed class ZoneTool : EditorTool
    {
        private static readonly Color s_PendingColor = new Color(1f, 0.9f, 0.3f, 1f);
        private readonly List<float3> _pending = new List<float3>();
        private int _pendingSelected = -1;
        private int _selectedVertex = -1;
        private int _selectedShape;
        private NativeScope _scope;
        private FieldRaycaster _raycaster;
        private ZoneIndex _pickIndex;
        private int _pickVersion = -1;
        private ZoneSet _pickSet;

        /// <summary>The active tool instance, or null (the overlay talks to it).</summary>
        public static ZoneTool Active { get; private set; }

        /// <summary>The tool's mode.</summary>
        public static ZoneToolMode Mode { get; set; } = ZoneToolMode.Edit;

        /// <summary>Points of the shape being drawn.</summary>
        public IReadOnlyList<float3> Pending => _pending;

        /// <summary>Status line for the overlay.</summary>
        public string Status { get; private set; } = "";

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Zones/Zone Tool", false, 60)]
        public static void Select() => ToolManager.SetActiveTool<ZoneTool>();

        /// <summary>Starts drawing a shape of <paramref name="kind"/>.</summary>
        public void BeginDraw(ZoneShapeKind kind)
        {
            ZoneSession.instance.DrawKind = kind;
            Mode = ZoneToolMode.Draw;
            CancelDraw();
            Status = kind == ZoneShapeKind.Polygon ? "Click the border points on the terrain, Enter to finish." :
                kind == ZoneShapeKind.Hull ? "Click at least four points, Enter to finish." : "Click to place the shape.";
            SceneView.RepaintAll();
        }

        /// <summary>Discards the points being drawn.</summary>
        public void CancelDraw()
        {
            _pending.Clear();
            _pendingSelected = -1;
            Status = "";
            SceneView.RepaintAll();
        }

        /// <summary>
        /// Turns the points drawn so far into a zone, or into a shape of the selected zone with <paramref name="addToSelected"/>.
        /// </summary>
        /// <returns>The zone, or null if the points do not make a shape yet.</returns>
        public ZoneDefinition Commit(AuthoringContext context, bool addToSelected)
        {
            ZoneSession session = ZoneSession.instance;
            ZoneShape shape;
            if (session.DrawKind == ZoneShapeKind.Polygon && _pending.Count >= 3)
            {
                shape = ZoneEditing.CreatePolygon(_pending, session.HeightBelow, session.HeightAbove);
            }
            else if (session.DrawKind == ZoneShapeKind.Hull && _pending.Count >= 4)
            {
                shape = ZoneShape.CreateHull(_pending);
            }
            else
            {
                Status = session.DrawKind == ZoneShapeKind.Polygon ? "A polygon needs at least 3 points." : "A hull needs at least 4 points.";
                return null;
            }

            return Finish(context, shape, addToSelected);
        }

        /// <inheritdoc/>
        public override void OnActivated()
        {
            _scope = new NativeScope("ZoneTool");
            _raycaster = new FieldRaycaster(_scope);
            Active = this;
        }

        /// <inheritdoc/>
        public override void OnWillBeDeactivated()
        {
            CancelDraw();
            if (Active == this)
            {
                Active = null;
            }

            _raycaster?.Dispose();
            _raycaster = null;
            _scope?.Dispose();
            _scope = null;
        }

        /// <inheritdoc/>
        public override void OnToolGUI(EditorWindow window)
        {
            if (!(window is SceneView view))
            {
                return;
            }

            AuthoringContext context = WorldTool.FindContext();
            Event e = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            if (context == null)
            {
                Handles.BeginGUI();
                GUI.Label(new Rect(10, 10, 420, 20), "Zone tool: open a World Scene first.", EditorStyles.boldLabel);
                Handles.EndGUI();
                return;
            }

            ZoneSession session = ZoneSession.instance;
            session.Prune(context.Zones);
            if (e.type == EventType.KeyDown && HandleKey(context, e))
            {
                e.Use();
                return;
            }

            if (Mode == ZoneToolMode.Draw)
            {
                DrawGUI(context, session, e, id);
            }
            else
            {
                EditGUI(context, session, e, id);
            }

            if (e.type == EventType.Layout)
            {
                HandleUtility.AddDefaultControl(id);
            }
        }

        private bool HandleKey(AuthoringContext context, Event e)
        {
            if (e.keyCode == KeyCode.Escape)
            {
                if (_pending.Count > 0)
                {
                    CancelDraw();
                }
                else
                {
                    Mode = ZoneToolMode.Edit;
                    ZoneSession.instance.Select((ZoneDefinition)null);
                }

                return true;
            }

            if (Mode == ZoneToolMode.Draw && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
            {
                Commit(context, e.shift);
                return true;
            }

            if (Mode == ZoneToolMode.Draw && e.keyCode == KeyCode.Backspace && _pending.Count > 0)
            {
                _pending.RemoveAt(_pending.Count - 1);
                _pendingSelected = -1;
                return true;
            }

            return false;
        }

        // ---------------------------------------------------------------- drawing

        private void DrawGUI(AuthoringContext context, ZoneSession session, Event e, int controlId)
        {
            Handles.color = s_PendingColor;
            for (int i = 1; i < _pending.Count; i++)
            {
                Handles.DrawLine((Vector3)_pending[i - 1], (Vector3)_pending[i], 3f);
            }

            if (_pending.Count > 2 && session.DrawKind == ZoneShapeKind.Polygon)
            {
                Handles.DrawDottedLine((Vector3)_pending[_pending.Count - 1], (Vector3)_pending[0], 4f);
            }

            for (int i = 0; i < _pending.Count; i++)
            {
                float size = HandleUtility.GetHandleSize((Vector3)_pending[i]) * 0.09f;
                Handles.color = i == _pendingSelected ? Color.white : s_PendingColor;
                if (i != _pendingSelected && Handles.Button((Vector3)_pending[i], Quaternion.identity, size, size * 1.4f, Handles.SphereHandleCap))
                {
                    _pendingSelected = i;
                }
            }

            if (_pendingSelected >= 0 && _pendingSelected < _pending.Count)
            {
                EditorGUI.BeginChangeCheck();
                Vector3 moved = Handles.PositionHandle((Vector3)_pending[_pendingSelected], Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    _pending[_pendingSelected] = moved;
                }
            }

            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && GUIUtility.hotControl == 0 && HandleUtility.nearestControl == controlId)
            {
                if (PickPoint(context, e.mousePosition, out float3 point))
                {
                    ClickDraw(context, session, point, e.shift);
                }

                e.Use();
            }

            if (e.type == EventType.MouseMove)
            {
                SceneView.RepaintAll();
            }
        }

        private void ClickDraw(AuthoringContext context, ZoneSession session, float3 point, bool addToSelected)
        {
            switch (session.DrawKind)
            {
                case ZoneShapeKind.Box:
                {
                    Vector3 size = session.BoxSize;
                    Finish(context, ZoneShape.CreateBox(point + new float3(0f, size.y * 0.5f, 0f), (float3)size, 0f), addToSelected);
                    break;
                }

                case ZoneShapeKind.Sphere:
                    Finish(context, ZoneShape.CreateSphere(point + new float3(0f, session.SphereRadius, 0f), session.SphereRadius), addToSelected);
                    break;

                default:
                    if (_pending.Count < (session.DrawKind == ZoneShapeKind.Hull ? ZoneShape.MaxHullPoints : 256))
                    {
                        _pending.Add(point);
                        _pendingSelected = _pending.Count - 1;
                    }
                    else
                    {
                        Status = "No more points: the shape is full.";
                    }

                    break;
            }
        }

        private ZoneDefinition Finish(AuthoringContext context, ZoneShape shape, bool addToSelected)
        {
            ZoneSession session = ZoneSession.instance;
            ZoneDefinition target = addToSelected ? session.Primary(context.Zones) : null;
            ZoneDefinition result;
            if (target != null)
            {
                ZoneEditing.AddShape(context, target, shape);
                result = target;
            }
            else
            {
                result = ZoneEditing.AddZone(context, shape);
                session.Select(result);
            }

            CancelDraw();
            Status = target != null ? "Added a shape to " + target.Name + "." : "Created " + result.Name + ".";
            return result;
        }

        // ---------------------------------------------------------------- editing

        private void EditGUI(AuthoringContext context, ZoneSession session, Event e, int controlId)
        {
            ZoneDefinition zone = session.Primary(context.Zones);
            if (zone != null)
            {
                for (int s = 0; s < zone.Shapes.Count; s++)
                {
                    ShapeHandles(context, zone, s);
                }
            }

            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && GUIUtility.hotControl == 0 && HandleUtility.nearestControl == controlId)
            {
                if (PickPoint(context, e.mousePosition, out float3 point))
                {
                    ZoneDefinition under = PickIndex(context).GetZoneAt(point);
                    ZoneDefinition live = under != null ? context.Zones.Find(under.Id) : null;
                    if (live != null && e.shift && !session.IsSelected(live.Id))
                    {
                        var ids = new List<string>(session.Selected) { live.Id };
                        session.Select(ids);
                    }
                    else
                    {
                        session.Select(live);
                    }

                    _selectedVertex = -1;
                    _selectedShape = 0;
                }

                e.Use();
            }
        }

        private void ShapeHandles(AuthoringContext context, ZoneDefinition zone, int shapeIndex)
        {
            ZoneShape shape = zone.Shapes[shapeIndex];
            string key = zone.Id + ":" + shapeIndex;
            Handles.color = Color.white;
            switch (shape.Kind)
            {
                case ZoneShapeKind.Polygon:
                    PolygonHandles(context, zone, shapeIndex, shape, key);
                    break;

                case ZoneShapeKind.Box:
                {
                    EditorGUI.BeginChangeCheck();
                    Vector3 centre = Handles.PositionHandle((Vector3)shape.Center, Quaternion.Euler(0f, shape.YawDegrees, 0f));
                    Quaternion rotation = Handles.Disc(Quaternion.Euler(0f, shape.YawDegrees, 0f), (Vector3)shape.Center, Vector3.up, HandleUtility.GetHandleSize((Vector3)shape.Center) * 1.2f, false, 0f);
                    Matrix4x4 old = Handles.matrix;
                    Handles.matrix = Matrix4x4.TRS((Vector3)shape.Center, Quaternion.Euler(0f, shape.YawDegrees, 0f), Vector3.one);
                    var bounds = new UnityEditor.IMGUI.Controls.BoxBoundsHandle { center = Vector3.zero, size = (Vector3)shape.Size };
                    bounds.DrawHandle();
                    Handles.matrix = old;
                    if (EditorGUI.EndChangeCheck())
                    {
                        float3 newCentre = centre;
                        float3 localShift = (float3)bounds.center;
                        float yaw = rotation.eulerAngles.y;
                        float3 size = math.max((float3)bounds.size, 0.5f);
                        Mutate(context, zone, shapeIndex, key, "Edit Zone Box", sh =>
                        {
                            sh.Center = newCentre + RotateLocal(localShift, sh.YawDegrees);
                            sh.Size = size;
                            sh.YawDegrees = yaw;
                        });
                    }

                    break;
                }

                case ZoneShapeKind.Sphere:
                {
                    EditorGUI.BeginChangeCheck();
                    Vector3 centre = Handles.PositionHandle((Vector3)shape.Center, Quaternion.identity);
                    float radius = Handles.RadiusHandle(Quaternion.identity, centre, shape.Radius);
                    if (EditorGUI.EndChangeCheck())
                    {
                        float3 c = centre;
                        Mutate(context, zone, shapeIndex, key, "Edit Zone Sphere", sh =>
                        {
                            sh.Center = c;
                            sh.Radius = Mathf.Max(0.5f, radius);
                        });
                    }

                    break;
                }

                default:
                    HullHandles(context, zone, shapeIndex, shape, key);
                    break;
            }
        }

        private static float3 RotateLocal(float3 local, float yawDegrees)
        {
            float rad = math.radians(yawDegrees);
            float s = math.sin(rad), c = math.cos(rad);
            return new float3(c * local.x + s * local.z, local.y, -s * local.x + c * local.z);
        }

        private void PolygonHandles(AuthoringContext context, ZoneDefinition zone, int shapeIndex, ZoneShape shape, string key)
        {
            int n = shape.Points.Length;
            float3 centroid = float3.zero;
            float baseY = (shape.MinY + shape.MaxY) * 0.5f;
            var ground = new float[n];
            for (int i = 0; i < n; i++)
            {
                ground[i] = ZoneEditing.SurfaceHeight(context, _raycaster, shape.Points[i].x, shape.Points[i].y) ?? baseY;
                centroid += new float3(shape.Points[i].x, ground[i], shape.Points[i].y);
            }

            centroid /= math.max(1, n);
            for (int i = 0; i < n; i++)
            {
                float2 a = shape.Points[i], b = shape.Points[(i + 1) % n];
                var pa = new Vector3(a.x, ground[i] + 1f, a.y);
                var pb = new Vector3(b.x, ground[(i + 1) % n] + 1f, b.y);
                Vector3 mid = (pa + pb) * 0.5f;
                float msize = HandleUtility.GetHandleSize(mid) * 0.05f;
                Handles.color = new Color(1f, 1f, 1f, 0.6f);
                if (Handles.Button(mid, Quaternion.identity, msize, msize * 1.5f, Handles.DotHandleCap))
                {
                    float2 m = (a + b) * 0.5f;
                    int at = i + 1;
                    Mutate(context, zone, shapeIndex, null, "Insert Zone Vertex", sh =>
                    {
                        var list = new List<float2>(sh.Points);
                        list.Insert(at, m);
                        sh.Points = list.ToArray();
                    });
                    _selectedVertex = at;
                    _selectedShape = shapeIndex;
                    return;
                }
            }

            for (int i = 0; i < n; i++)
            {
                var p = new Vector3(shape.Points[i].x, ground[i] + 1f, shape.Points[i].y);
                float size = HandleUtility.GetHandleSize(p) * 0.09f;
                bool selected = i == _selectedVertex && shapeIndex == _selectedShape;
                Handles.color = selected ? Color.white : Color.yellow;
                if (!selected && Handles.Button(p, Quaternion.identity, size, size * 1.4f, Handles.SphereHandleCap))
                {
                    _selectedVertex = i;
                    _selectedShape = shapeIndex;
                }
            }

            if (_selectedShape == shapeIndex && _selectedVertex >= 0 && _selectedVertex < n)
            {
                int v = _selectedVertex;
                var p = new Vector3(shape.Points[v].x, ground[v] + 1f, shape.Points[v].y);
                EditorGUI.BeginChangeCheck();
                Vector3 moved = Handles.PositionHandle(p, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    var next = new float2(moved.x, moved.z);
                    Mutate(context, zone, shapeIndex, key, "Move Zone Vertex", sh => sh.Points[v] = next);
                }

                Event e = Event.current;
                if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Delete) && n > 3)
                {
                    Mutate(context, zone, shapeIndex, null, "Delete Zone Vertex", sh =>
                    {
                        var list = new List<float2>(sh.Points);
                        list.RemoveAt(v);
                        sh.Points = list.ToArray();
                    });
                    _selectedVertex = -1;
                    e.Use();
                }
            }

            // Y range: a slider above and one below the centroid.
            float3 topPos = new float3(centroid.x, shape.MaxY, centroid.z);
            float3 bottomPos = new float3(centroid.x, shape.MinY, centroid.z);
            Handles.color = Color.cyan;
            Handles.DrawDottedLine((Vector3)bottomPos, (Vector3)topPos, 3f);
            EditorGUI.BeginChangeCheck();
            Vector3 top = Handles.Slider((Vector3)topPos, Vector3.up, HandleUtility.GetHandleSize((Vector3)topPos) * 0.12f, Handles.CubeHandleCap, 0f);
            Vector3 bottom = Handles.Slider((Vector3)bottomPos, Vector3.up, HandleUtility.GetHandleSize((Vector3)bottomPos) * 0.12f, Handles.CubeHandleCap, 0f);
            if (EditorGUI.EndChangeCheck())
            {
                float maxY = top.y, minY = bottom.y;
                Mutate(context, zone, shapeIndex, key + ":y", "Edit Zone Height Range", sh =>
                {
                    sh.MaxY = math.max(maxY, minY + 0.5f);
                    sh.MinY = math.min(minY, sh.MaxY - 0.5f);
                });
            }
        }

        private void HullHandles(AuthoringContext context, ZoneDefinition zone, int shapeIndex, ZoneShape shape, string key)
        {
            for (int i = 0; i < shape.HullPoints.Length; i++)
            {
                var p = (Vector3)shape.HullPoints[i];
                float size = HandleUtility.GetHandleSize(p) * 0.09f;
                bool selected = i == _selectedVertex && shapeIndex == _selectedShape;
                Handles.color = selected ? Color.white : Color.yellow;
                if (!selected && Handles.Button(p, Quaternion.identity, size, size * 1.4f, Handles.SphereHandleCap))
                {
                    _selectedVertex = i;
                    _selectedShape = shapeIndex;
                }
            }

            if (_selectedShape == shapeIndex && _selectedVertex >= 0 && _selectedVertex < shape.HullPoints.Length)
            {
                int v = _selectedVertex;
                EditorGUI.BeginChangeCheck();
                Vector3 moved = Handles.PositionHandle((Vector3)shape.HullPoints[v], Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    float3 next = moved;
                    Mutate(context, zone, shapeIndex, key, "Move Zone Hull Point", sh => sh.HullPoints[v] = next);
                }
            }
        }

        private static void Mutate(AuthoringContext context, ZoneDefinition zone, int shapeIndex, string mergeKey, string undoName, Action<ZoneShape> change)
        {
            string id = zone.Id;
            ZoneUndoStack.Of(context).Edit(undoName, mergeKey, set =>
            {
                ZoneDefinition live = set.Find(id);
                if (live != null && shapeIndex < live.Shapes.Count)
                {
                    change(live.Shapes[shapeIndex]);
                    live.Shapes[shapeIndex].Prepare();
                }
            });
        }

        // ---------------------------------------------------------------- picking

        private bool PickPoint(AuthoringContext context, Vector2 mouse, out float3 point)
        {
            Ray ray = HandleUtility.GUIPointToWorldRay(mouse);
            if (_raycaster != null && _raycaster.Raycast(context.Field, ray.origin, ray.direction, 10000f, context.Extent, out FieldHit hit))
            {
                point = hit.Position;
                return true;
            }

            if (WorldTool.Brush.AirPlacement)
            {
                point = WorldTool.AirHit(ray, WorldTool.Brush.AirDistance).Position;
                return true;
            }

            Status = "The click hit no terrain (turn on air placement in the brush overlay to place in the air).";
            point = default;
            return false;
        }

        private ZoneIndex PickIndex(AuthoringContext context)
        {
            if (_pickIndex == null || _pickSet != context.Zones || _pickVersion != context.Zones.Version)
            {
                _pickIndex = new ZoneIndex(context.Zones);
                _pickSet = context.Zones;
                _pickVersion = context.Zones.Version;
            }

            return _pickIndex;
        }
    }
}
