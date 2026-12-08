using System.Collections.Generic;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// A small 3D path editor for tools (T-11; no Splines package): an ordered list of nodes with a position and a radius.
    /// <see cref="OnSceneGUI"/> draws the path, lets the user select a node (click its dot), move it (position handle),
    /// change its radius (radius handle, or a height slider with <see cref="RadiusIsHeight"/>), insert a node (click a segment's midpoint "+") and delete the selected node
    /// (Delete or Backspace). Segments steeper than a slope limit are drawn red. Adding nodes by clicking the terrain is
    /// left to the tool.
    /// </summary>
    public sealed class PathEditor
    {
        private static readonly Color s_PathColor = new Color(1f, 0.85f, 0.3f, 1f);
        private static readonly Color s_SteepColor = new Color(1f, 0.25f, 0.2f, 1f);
        private readonly List<Node> _nodes = new List<Node>();

        /// <summary>One path node.</summary>
        public struct Node
        {
            /// <summary>Position in metres.</summary>
            public float3 Position;

            /// <summary>Radius in metres.</summary>
            public float Radius;
        }

        /// <summary>Creates an empty path.</summary>
        /// <param name="maxNodes">Largest number of nodes.</param>
        public PathEditor(int maxNodes = 32)
        {
            MaxNodes = maxNodes;
        }

        /// <summary>Largest number of nodes.</summary>
        public int MaxNodes { get; }

        /// <summary>The nodes in path order.</summary>
        public IReadOnlyList<Node> Nodes => _nodes;

        /// <summary>Number of nodes.</summary>
        public int Count => _nodes.Count;

        /// <summary>Index of the selected node, or -1.</summary>
        public int Selected { get; set; } = -1;

        /// <summary>
        /// Shows each node's radius as a height (T-12): a vertical post from the node with a slider handle at its top,
        /// instead of a disc and a radius handle.
        /// </summary>
        public bool RadiusIsHeight { get; set; }

        /// <summary>Incremented by every change, so callers can tell when to rebuild a preview.</summary>
        public int Version { get; private set; }

        /// <summary>Appends a node and selects it. Returns false when the path is full.</summary>
        public bool Add(float3 position, float radius)
        {
            return Insert(_nodes.Count, position, radius);
        }

        /// <summary>Inserts a node before <paramref name="index"/> and selects it. Returns false when the path is full.</summary>
        public bool Insert(int index, float3 position, float radius)
        {
            if (_nodes.Count >= MaxNodes || index < 0 || index > _nodes.Count)
            {
                return false;
            }

            _nodes.Insert(index, new Node { Position = position, Radius = math.max(radius, 0.01f) });
            Selected = index;
            Version++;
            return true;
        }

        /// <summary>Inserts a node halfway along segment <paramref name="segment"/> (between nodes segment and segment + 1).</summary>
        public bool InsertAtSegment(int segment)
        {
            if (segment < 0 || segment >= _nodes.Count - 1)
            {
                return false;
            }

            Node a = _nodes[segment];
            Node b = _nodes[segment + 1];
            return Insert(segment + 1, math.lerp(a.Position, b.Position, 0.5f), 0.5f * (a.Radius + b.Radius));
        }

        /// <summary>Removes a node; the selection moves to its neighbour.</summary>
        public void RemoveAt(int index)
        {
            if (index < 0 || index >= _nodes.Count)
            {
                return;
            }

            _nodes.RemoveAt(index);
            Selected = _nodes.Count == 0 ? -1 : math.min(index, _nodes.Count - 1);
            Version++;
        }

        /// <summary>Moves a node.</summary>
        public void Move(int index, float3 position)
        {
            Node n = _nodes[index];
            n.Position = position;
            _nodes[index] = n;
            Version++;
        }

        /// <summary>Sets a node's radius.</summary>
        public void SetRadius(int index, float radius)
        {
            Node n = _nodes[index];
            n.Radius = math.max(radius, 0.01f);
            _nodes[index] = n;
            Version++;
        }

        /// <summary>Removes every node.</summary>
        public void Clear()
        {
            _nodes.Clear();
            Selected = -1;
            Version++;
        }

        /// <summary>Total path length in metres.</summary>
        public float Length
        {
            get
            {
                float length = 0f;
                for (int i = 1; i < _nodes.Count; i++)
                {
                    length += math.distance(_nodes[i - 1].Position, _nodes[i].Position);
                }

                return length;
            }
        }

        /// <summary>Slope of the segment from <paramref name="a"/> to <paramref name="b"/> in degrees (0 flat, 90 vertical).</summary>
        public static float SlopeDegrees(float3 a, float3 b)
        {
            float3 d = b - a;
            return math.degrees(math.atan2(math.abs(d.y), math.length(d.xz)));
        }

        /// <summary>Steepest segment slope in degrees (0 with fewer than two nodes).</summary>
        public float MaxSlopeDegrees
        {
            get
            {
                float max = 0f;
                for (int i = 1; i < _nodes.Count; i++)
                {
                    max = math.max(max, SlopeDegrees(_nodes[i - 1].Position, _nodes[i].Position));
                }

                return max;
            }
        }

        /// <summary>
        /// Draws the path and its handles and applies edits. Call from a tool's scene GUI for every event.
        /// </summary>
        /// <param name="slopeLimit">Segments steeper than this (degrees) are drawn red.</param>
        /// <returns>True if the path changed.</returns>
        public bool OnSceneGUI(float slopeLimit)
        {
            Event e = Event.current;
            int version = Version;
            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace) && Selected >= 0)
            {
                RemoveAt(Selected);
                e.Use();
                return true;
            }

            for (int i = 1; i < _nodes.Count; i++)
            {
                float3 a = _nodes[i - 1].Position;
                float3 b = _nodes[i].Position;
                Handles.color = SlopeDegrees(a, b) > slopeLimit ? s_SteepColor : s_PathColor;
                Handles.DrawLine(a, b, 3f);
                Vector3 mid = math.lerp(a, b, 0.5f);
                float size = HandleUtility.GetHandleSize(mid) * 0.06f;
                if (Handles.Button(mid, Quaternion.identity, size, size * 1.5f, Handles.DotHandleCap))
                {
                    InsertAtSegment(i - 1);
                }
            }

            for (int i = 0; i < _nodes.Count; i++)
            {
                Node n = _nodes[i];
                bool selected = i == Selected;
                Handles.color = selected ? Color.white : s_PathColor;
                float size = HandleUtility.GetHandleSize(n.Position) * 0.09f;
                if (!selected && Handles.Button(n.Position, Quaternion.identity, size, size * 1.3f, Handles.SphereHandleCap))
                {
                    Selected = i;
                }

                Handles.color = new Color(s_PathColor.r, s_PathColor.g, s_PathColor.b, 0.6f);
                if (RadiusIsHeight)
                {
                    Handles.DrawLine(n.Position, n.Position + new float3(0f, n.Radius, 0f), 2f);
                }
                else
                {
                    Handles.DrawWireDisc(n.Position, Vector3.up, n.Radius, 1.5f);
                }
            }

            if (Selected >= 0 && Selected < _nodes.Count)
            {
                Node n = _nodes[Selected];
                EditorGUI.BeginChangeCheck();
                Vector3 moved = Handles.PositionHandle(n.Position, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    Move(Selected, moved);
                }

                EditorGUI.BeginChangeCheck();
                Handles.color = Color.white;
                float radius;
                if (RadiusIsHeight)
                {
                    Vector3 top = n.Position + new float3(0f, n.Radius, 0f);
                    Vector3 slid = Handles.Slider(top, Vector3.up, HandleUtility.GetHandleSize(top) * 0.12f, Handles.CubeHandleCap, 0f);
                    radius = slid.y - n.Position.y;
                }
                else
                {
                    radius = Handles.RadiusHandle(Quaternion.identity, n.Position, n.Radius);
                }

                if (EditorGUI.EndChangeCheck())
                {
                    SetRadius(Selected, radius);
                }
            }

            return Version != version;
        }
    }
}
