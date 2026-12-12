using UnityEngine;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// A no-foliage volume (FO-15, T-28): a box or polygon prism that foliage painting and scatter-by-rules never place
    /// instances in. Instances already inside stay until <i>Clear Foliage Inside</i> (inspector button) removes them, as
    /// one undo step. Add it to any GameObject in the World Scene, for example a building or a road segment.
    /// </summary>
    [AddComponentMenu("Low Poly Worldbuilder/Foliage Exclusion")]
    [DisallowMultipleComponent]
    public sealed class FoliageExclusion : MonoBehaviour
    {
        /// <summary>The volume in the GameObject's local space.</summary>
        public FoliageVolumeShape Shape = new FoliageVolumeShape();

        /// <summary>Colour of the scene gizmo.</summary>
        public static readonly Color GizmoColor = new Color(1f, 0.35f, 0.2f, 0.9f);

        private void OnDrawGizmos()
        {
            DrawShape(Shape, transform.localToWorldMatrix, GizmoColor);
        }

        /// <summary>Draws a volume shape with gizmos (wire box or prism).</summary>
        public static void DrawShape(FoliageVolumeShape shape, Matrix4x4 localToWorld, Color color)
        {
            if (shape == null)
            {
                return;
            }

            Matrix4x4 previousMatrix = Gizmos.matrix;
            Color previousColor = Gizmos.color;
            Gizmos.matrix = localToWorld;
            Gizmos.color = color;
            if (shape.Kind == FoliageVolumeKind.Box)
            {
                Gizmos.DrawWireCube(shape.Center, shape.Size);
            }
            else if (shape.Points != null && shape.Points.Count >= 2)
            {
                int n = shape.Points.Count;
                for (int i = 0; i < n; i++)
                {
                    Vector2 a = shape.Points[i], b = shape.Points[(i + 1) % n];
                    var a0 = new Vector3(a.x, shape.MinY, a.y);
                    var a1 = new Vector3(a.x, shape.MaxY, a.y);
                    var b0 = new Vector3(b.x, shape.MinY, b.y);
                    var b1 = new Vector3(b.x, shape.MaxY, b.y);
                    Gizmos.DrawLine(a0, b0);
                    Gizmos.DrawLine(a1, b1);
                    Gizmos.DrawLine(a0, a1);
                }
            }

            Gizmos.matrix = previousMatrix;
            Gizmos.color = previousColor;
        }
    }
}
