using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Zones
{
    /// <summary>Layer toggle of the View overlay (T-15): shows or hides the zone overlay.</summary>
    public sealed class ZoneLayerToggle : IEditorLayerToggle
    {
        /// <inheritdoc/>
        public string Id => "lpw.zones";

        /// <inheritdoc/>
        public string DisplayName => "Zones";

        /// <inheritdoc/>
        public int Order => 50;

        /// <inheritdoc/>
        public bool HiddenByInteriorPreset => false;

        /// <inheritdoc/>
        public void Apply(bool visible) => ZoneOverlayDrawer.LayerVisible = visible;
    }

    /// <summary>
    /// Draws every zone of the open world in the Scene view (T-34, ZN-05): a tinted fence along polygon borders draped on
    /// the terrain, wire volumes for boxes, spheres and hulls, and name labels. The terrain heights are sampled once per
    /// zone version (refresh by editing a zone or toggling the overlay).
    /// </summary>
    [InitializeOnLoad]
    public static class ZoneOverlayDrawer
    {
        private const float FenceHeight = 6f;
        private const float SampleSpacing = 8f;
        private const float DrawDistance = 1500f;

        private sealed class Drape
        {
            public int Version;
            public readonly List<Vector3[]> Rings = new List<Vector3[]>();
        }

        private static readonly Dictionary<ZoneShape, Drape> s_Drapes = new Dictionary<ZoneShape, Drape>();
        private static NativeScopeHolder s_Native;

        static ZoneOverlayDrawer()
        {
            SceneView.duringSceneGui += OnSceneGUI;
            AssemblyReloadEvents.beforeAssemblyReload += () => s_Native?.Dispose();
        }

        /// <summary>Set by the layer toggle.</summary>
        public static bool LayerVisible { get; set; } = true;

        /// <summary>Forgets the sampled terrain heights (call after big terrain edits).</summary>
        public static void InvalidateHeights() => s_Drapes.Clear();

        private static void OnSceneGUI(SceneView view)
        {
            if (Event.current.type != EventType.Repaint || !LayerVisible)
            {
                return;
            }

            ZoneSession session = ZoneSession.instance;
            if (!session.ShowOverlay)
            {
                return;
            }

            AuthoringContext context = WorldTool.FindContext();
            if (context == null)
            {
                return;
            }

            Vector3 camera = view.camera.transform.position;
            foreach (ZoneDefinition zone in context.Zones.Zones)
            {
                bool selected = session.IsSelected(zone.Id);
                if ((session.Isolate && !selected) || session.IsHidden(zone.Id))
                {
                    continue;
                }

                if (ZoneEditing.TryGetBounds(zone, out Bounds b) && b.SqrDistance(camera) > DrawDistance * DrawDistance)
                {
                    continue;
                }

                DrawZone(context, zone, selected, session.ShowLabels, view);
            }
        }

        /// <summary>Draws one zone.</summary>
        public static void DrawZone(AuthoringContext context, ZoneDefinition zone, bool selected, bool label, SceneView view)
        {
            Color c = zone.Color;
            var fill = new Color(c.r, c.g, c.b, selected ? 0.30f : 0.16f);
            var line = new Color(c.r, c.g, c.b, selected ? 1f : 0.75f);
            float3 labelPosition = float3.zero;
            bool hasLabel = false;
            int count = 0;
            float3 sum = float3.zero;
            foreach (ZoneShape shape in zone.Shapes)
            {
                switch (shape.Kind)
                {
                    case ZoneShapeKind.Polygon:
                        DrawPolygon(context, shape, fill, line, ref sum, ref count);
                        break;
                    case ZoneShapeKind.Box:
                        DrawBox(shape, fill, line);
                        sum += shape.Center;
                        count++;
                        break;
                    case ZoneShapeKind.Sphere:
                        DrawSphere(shape, fill, line, view);
                        sum += shape.Center;
                        count++;
                        break;
                    default:
                        DrawHull(shape, fill, line);
                        sum += (shape.BoundsMin + shape.BoundsMax) * 0.5f;
                        count++;
                        break;
                }
            }

            if (count > 0)
            {
                labelPosition = sum / count;
                hasLabel = true;
            }

            if (label && hasLabel)
            {
                var style = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = line } };
                Handles.Label((Vector3)labelPosition, zone.Name + (zone.Priority != 0 ? "  (" + zone.Priority + ")" : ""), style);
            }
        }

        private static void DrawPolygon(AuthoringContext context, ZoneShape shape, Color fill, Color line, ref float3 sum, ref int count)
        {
            Drape drape = GetDrape(context, shape);
            foreach (Vector3[] ring in drape.Rings)
            {
                Handles.color = line;
                Handles.DrawAAPolyLine(3f, ring);
                for (int i = 0; i + 1 < ring.Length; i++)
                {
                    Vector3 a = ring[i], b = ring[i + 1];
                    Handles.DrawSolidRectangleWithOutline(new[] { a, b, b + Vector3.up * FenceHeight, a + Vector3.up * FenceHeight }, fill, Color.clear);
                }

                if (ring.Length > 0)
                {
                    float3 centre = float3.zero;
                    foreach (Vector3 v in ring)
                    {
                        centre += (float3)v;
                    }

                    sum += centre / ring.Length + new float3(0f, FenceHeight, 0f);
                    count++;
                }
            }
        }

        private static Drape GetDrape(AuthoringContext context, ZoneShape shape)
        {
            if (s_Drapes.TryGetValue(shape, out Drape d) && d.Version == context.Zones.Version)
            {
                return d;
            }

            d = new Drape { Version = context.Zones.Version };
            s_Native ??= new NativeScopeHolder();
            Vector2 centreXZ = default;
            int n = shape.Points.Length;
            var ring = new List<Vector3>(n * 4);
            float fallback = (shape.MinY + shape.MaxY) * 0.5f;
            foreach (float2 p in shape.Points)
            {
                centreXZ += new Vector2(p.x, p.y);
            }

            for (int i = 0; i < n; i++)
            {
                float2 a = shape.Points[i];
                float2 b = shape.Points[(i + 1) % n];
                int steps = Mathf.Max(1, Mathf.CeilToInt(math.distance(a, b) / SampleSpacing));
                for (int s = 0; s < steps; s++)
                {
                    float2 q = math.lerp(a, b, s / (float)steps);
                    float? h = ZoneEditing.SurfaceHeight(context, s_Native.Raycaster, q.x, q.y);
                    ring.Add(new Vector3(q.x, Mathf.Clamp(h ?? fallback, shape.MinY, shape.MaxY), q.y));
                }
            }

            if (n >= 3)
            {
                ring.Add(ring[0]);
            }

            d.Rings.Add(ring.ToArray());
            s_Drapes[shape] = d;
            return d;
        }

        private static void DrawBox(ZoneShape shape, Color fill, Color line)
        {
            float yaw = shape.YawDegrees;
            Matrix4x4 old = Handles.matrix;
            Handles.matrix = Matrix4x4.TRS((Vector3)shape.Center, Quaternion.Euler(0f, yaw, 0f), Vector3.one);
            Handles.color = line;
            Handles.DrawWireCube(Vector3.zero, (Vector3)shape.Size);
            Handles.color = fill;
            DrawCubeFaces((Vector3)shape.Size * 0.5f, fill);
            Handles.matrix = old;
        }

        private static void DrawCubeFaces(Vector3 h, Color fill)
        {
            Vector3[] c =
            {
                new Vector3(-h.x, -h.y, -h.z), new Vector3(h.x, -h.y, -h.z), new Vector3(h.x, h.y, -h.z), new Vector3(-h.x, h.y, -h.z),
                new Vector3(-h.x, -h.y, h.z), new Vector3(h.x, -h.y, h.z), new Vector3(h.x, h.y, h.z), new Vector3(-h.x, h.y, h.z),
            };
            int[][] faces = { new[] { 0, 1, 2, 3 }, new[] { 4, 5, 6, 7 }, new[] { 0, 1, 5, 4 }, new[] { 3, 2, 6, 7 }, new[] { 0, 3, 7, 4 }, new[] { 1, 2, 6, 5 } };
            foreach (int[] f in faces)
            {
                Handles.DrawSolidRectangleWithOutline(new[] { c[f[0]], c[f[1]], c[f[2]], c[f[3]] }, fill, Color.clear);
            }
        }

        private static void DrawSphere(ZoneShape shape, Color fill, Color line, SceneView view)
        {
            Handles.color = line;
            Vector3 centre = (Vector3)shape.Center;
            Handles.DrawWireDisc(centre, Vector3.up, shape.Radius);
            Handles.DrawWireDisc(centre, Vector3.right, shape.Radius);
            Handles.DrawWireDisc(centre, Vector3.forward, shape.Radius);
            Handles.color = fill;
            Handles.DrawSolidDisc(centre, view != null ? view.camera.transform.forward : Vector3.forward, shape.Radius);
        }

        private static void DrawHull(ZoneShape shape, Color fill, Color line)
        {
            Handles.color = line;
            float3[] pts = shape.HullPoints;
            IReadOnlyList<float4> planes = shape.HullPlanes;
            float eps = 1e-3f * math.max(1f, math.cmax(shape.BoundsMax - shape.BoundsMin));
            for (int i = 0; i < pts.Length; i++)
            {
                for (int j = i + 1; j < pts.Length; j++)
                {
                    int shared = 0;
                    foreach (float4 pl in planes)
                    {
                        if (math.abs(math.dot(pl.xyz, pts[i]) - pl.w) < eps && math.abs(math.dot(pl.xyz, pts[j]) - pl.w) < eps)
                        {
                            shared++;
                        }
                    }

                    if (shared >= 2)
                    {
                        Handles.DrawLine((Vector3)pts[i], (Vector3)pts[j], 2f);
                    }
                }
            }
        }

        private sealed class NativeScopeHolder : IDisposable
        {
            private readonly LowPolyWorldbuilder.Core.NativeScope _scope = new LowPolyWorldbuilder.Core.NativeScope("ZoneOverlay");

            public NativeScopeHolder()
            {
                Raycaster = new FieldRaycaster(_scope);
            }

            public FieldRaycaster Raycaster { get; }

            public void Dispose()
            {
                Raycaster.Dispose();
                _scope.Dispose();
            }
        }
    }
}
