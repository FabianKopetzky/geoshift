using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Zones;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Zones
{
    /// <summary>
    /// Scene view panel of the Zone tool (T-34): switch between editing and drawing a polygon, box, sphere or hull, set the
    /// defaults of new shapes, finish or cancel the shape being drawn and open the zone window.
    /// </summary>
    [Overlay(typeof(SceneView), OverlayId, "Zones", true)]
    public sealed class ZoneToolOverlay : Overlay, ITransientOverlay
    {
        /// <summary>Overlay identifier.</summary>
        public const string OverlayId = "lpw-zone-overlay";

        private static readonly string[] s_Modes = { "Edit", "Polygon", "Box", "Sphere", "Hull" };

        /// <inheritdoc/>
        public bool visible => !Windows.WorldWindow.IsOpen && ToolManager.activeToolType == typeof(ZoneTool);

        /// <inheritdoc/>
        public override VisualElement CreatePanelContent()
        {
            var root = new VisualElement { style = { minWidth = 280, maxWidth = 340 } };
            root.Add(new IMGUIContainer(DrawGUI));
            return root;
        }

        private static void DrawGUI()
        {
            ZoneSession session = ZoneSession.instance;
            ZoneTool tool = ZoneTool.Active;
            EditorGUIUtility.labelWidth = 130;
            int current = ZoneTool.Mode == ZoneToolMode.Edit ? 0 : 1 + (int)session.DrawKind;
            int picked = GUILayout.Toolbar(current, s_Modes);
            if (picked != current && tool != null)
            {
                if (picked == 0)
                {
                    ZoneTool.Mode = ZoneToolMode.Edit;
                    tool.CancelDraw();
                }
                else
                {
                    tool.BeginDraw((ZoneShapeKind)(picked - 1));
                }
            }

            if (ZoneTool.Mode == ZoneToolMode.Draw)
            {
                switch (session.DrawKind)
                {
                    case ZoneShapeKind.Polygon:
                        session.HeightBelow = EditorGUILayout.FloatField(new GUIContent("Height below (m)", "How far a new polygon reaches below its lowest point."), session.HeightBelow);
                        session.HeightAbove = EditorGUILayout.FloatField(new GUIContent("Height above (m)", "How far a new polygon reaches above its highest point."), session.HeightAbove);
                        break;
                    case ZoneShapeKind.Box:
                        session.BoxSize = EditorGUILayout.Vector3Field("Box size", session.BoxSize);
                        break;
                    case ZoneShapeKind.Sphere:
                        session.SphereRadius = EditorGUILayout.FloatField("Sphere radius", session.SphereRadius);
                        break;
                }

                if (tool != null && tool.Pending.Count > 0)
                {
                    EditorGUILayout.LabelField(tool.Pending.Count + " points");
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        AuthoringContext context = WorldTool.FindContext();
                        if (GUILayout.Button("New zone (Enter)") && context != null)
                        {
                            tool.Commit(context, false);
                        }

                        if (GUILayout.Button("Add to selected (Shift+Enter)") && context != null)
                        {
                            tool.Commit(context, true);
                        }
                    }

                    if (GUILayout.Button("Cancel (Esc)"))
                    {
                        tool.CancelDraw();
                    }
                }
            }

            if (tool != null && !string.IsNullOrEmpty(tool.Status))
            {
                EditorGUILayout.HelpBox(tool.Status, MessageType.None);
            }

            if (GUILayout.Button("Open zone window"))
            {
                ZoneWindow.Open();
            }
        }
    }
}
