using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Zones
{
    /// <summary>Kinds of zone shapes (ZN-03).</summary>
    public enum ZoneShapeKind
    {
        /// <summary>A polygon in the horizontal plane with a Y range (the default for regions and biomes).</summary>
        Polygon,

        /// <summary>A box, rotated around Y (caves, interiors).</summary>
        Box,

        /// <summary>A sphere.</summary>
        Sphere,

        /// <summary>The convex hull of up to <see cref="ZoneShape.MaxHullPoints"/> points.</summary>
        Hull,
    }

    /// <summary>
    /// One shape of a zone. <see cref="SignedDistance"/> is negative inside and positive outside, so feathering and
    /// hysteresis work for every kind. Call <see cref="Prepare"/> after changing a shape (the index does).
    /// </summary>
    public sealed class ZoneShape
    {
        /// <summary>Most points of a convex hull.</summary>
        public const int MaxHullPoints = 24;

        /// <summary>Shape kind.</summary>
        public ZoneShapeKind Kind;

        /// <summary>Polygon corners (x, z) in world metres.</summary>
        public float2[] Points = Array.Empty<float2>();

        /// <summary>Lowest Y of a polygon.</summary>
        public float MinY = -1000f;

        /// <summary>Highest Y of a polygon.</summary>
        public float MaxY = 1000f;

        /// <summary>Centre of a box or sphere.</summary>
        public float3 Center;

        /// <summary>Full size of a box.</summary>
        public float3 Size = new float3(10f);

        /// <summary>Rotation of a box around Y in degrees.</summary>
        public float YawDegrees;

        /// <summary>Radius of a sphere.</summary>
        public float Radius = 5f;

        /// <summary>Points of a convex hull.</summary>
        public float3[] HullPoints = Array.Empty<float3>();

        private float4[] _planes = Array.Empty<float4>();
        private float2 _sinCos = new float2(0f, 1f);
        private float3 _min;
        private float3 _max;

        /// <summary>The faces of a hull as planes (xyz = outward normal, w = offset), valid after <see cref="Prepare"/>.</summary>
        public IReadOnlyList<float4> HullPlanes => _planes;

        /// <summary>Rotation of a box as (sin, cos) of its yaw, valid after <see cref="Prepare"/>.</summary>
        public float2 BoxSinCos => _sinCos;

        /// <summary>Lower corner of the bounding box (valid after <see cref="Prepare"/>).</summary>
        public float3 BoundsMin => _min;

        /// <summary>Upper corner of the bounding box (valid after <see cref="Prepare"/>).</summary>
        public float3 BoundsMax => _max;

        /// <summary>A polygon with a Y range.</summary>
        public static ZoneShape CreatePolygon(IReadOnlyList<float2> points, float minY, float maxY)
        {
            var shape = new ZoneShape { Kind = ZoneShapeKind.Polygon, Points = new float2[points.Count], MinY = minY, MaxY = maxY };
            for (int i = 0; i < points.Count; i++)
            {
                shape.Points[i] = points[i];
            }

            shape.Prepare();
            return shape;
        }

        /// <summary>A box turned around Y.</summary>
        public static ZoneShape CreateBox(float3 center, float3 size, float yawDegrees)
        {
            var shape = new ZoneShape { Kind = ZoneShapeKind.Box, Center = center, Size = size, YawDegrees = yawDegrees };
            shape.Prepare();
            return shape;
        }

        /// <summary>A sphere.</summary>
        public static ZoneShape CreateSphere(float3 center, float radius)
        {
            var shape = new ZoneShape { Kind = ZoneShapeKind.Sphere, Center = center, Radius = radius };
            shape.Prepare();
            return shape;
        }

        /// <summary>The convex hull of points (at most <see cref="MaxHullPoints"/>).</summary>
        public static ZoneShape CreateHull(IReadOnlyList<float3> points)
        {
            var shape = new ZoneShape { Kind = ZoneShapeKind.Hull, HullPoints = new float3[points.Count] };
            for (int i = 0; i < points.Count; i++)
            {
                shape.HullPoints[i] = points[i];
            }

            shape.Prepare();
            return shape;
        }

        /// <summary>A deep copy.</summary>
        public ZoneShape Clone()
        {
            var copy = (ZoneShape)MemberwiseClone();
            copy.Points = (float2[])Points.Clone();
            copy.HullPoints = (float3[])HullPoints.Clone();
            copy.Prepare();
            return copy;
        }

        /// <summary>Computes bounds, the box rotation and the hull planes.</summary>
        public void Prepare()
        {
            switch (Kind)
            {
                case ZoneShapeKind.Polygon:
                {
                    float2 lo = new float2(float.MaxValue), hi = new float2(float.MinValue);
                    foreach (float2 p in Points)
                    {
                        lo = math.min(lo, p);
                        hi = math.max(hi, p);
                    }

                    if (Points.Length == 0)
                    {
                        lo = hi = float2.zero;
                    }

                    _min = new float3(lo.x, math.min(MinY, MaxY), lo.y);
                    _max = new float3(hi.x, math.max(MinY, MaxY), hi.y);
                    break;
                }

                case ZoneShapeKind.Box:
                {
                    float rad = math.radians(YawDegrees);
                    _sinCos = new float2(math.sin(rad), math.cos(rad));
                    float3 half = math.abs(Size) * 0.5f;
                    float ex = math.abs(_sinCos.y) * half.x + math.abs(_sinCos.x) * half.z;
                    float ez = math.abs(_sinCos.x) * half.x + math.abs(_sinCos.y) * half.z;
                    _min = Center - new float3(ex, half.y, ez);
                    _max = Center + new float3(ex, half.y, ez);
                    break;
                }

                case ZoneShapeKind.Sphere:
                    _min = Center - Radius;
                    _max = Center + Radius;
                    break;

                default:
                    PrepareHull();
                    break;
            }
        }

        /// <summary>
        /// Signed distance from <paramref name="p"/> to the shape's surface: negative inside, positive outside. Exact for
        /// spheres and boxes, a close bound for polygons with a Y range and for hulls (enough for feathering and hysteresis).
        /// </summary>
        public float SignedDistance(float3 p)
        {
            switch (Kind)
            {
                case ZoneShapeKind.Polygon:
                {
                    float dy = math.max(math.min(MinY, MaxY) - p.y, p.y - math.max(MinY, MaxY));
                    return math.max(PolygonDistance(new float2(p.x, p.z)), dy);
                }

                case ZoneShapeKind.Box:
                {
                    float3 d = p - Center;
                    float3 local = new float3(_sinCos.y * d.x - _sinCos.x * d.z, d.y, _sinCos.x * d.x + _sinCos.y * d.z);
                    float3 q = math.abs(local) - math.abs(Size) * 0.5f;
                    return math.length(math.max(q, 0f)) + math.min(math.max(q.x, math.max(q.y, q.z)), 0f);
                }

                case ZoneShapeKind.Sphere:
                    return math.distance(p, Center) - Radius;

                default:
                {
                    if (_planes.Length == 0)
                    {
                        return float.MaxValue;
                    }

                    float worst = float.MinValue;
                    for (int i = 0; i < _planes.Length; i++)
                    {
                        worst = math.max(worst, math.dot(_planes[i].xyz, p) - _planes[i].w);
                    }

                    return worst;
                }
            }
        }

        private float PolygonDistance(float2 p)
        {
            int n = Points.Length;
            if (n < 3)
            {
                return float.MaxValue;
            }

            float best = float.MaxValue;
            bool inside = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float2 a = Points[j];
                float2 b = Points[i];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                {
                    inside = !inside;
                }

                float2 e = b - a;
                float len2 = math.dot(e, e);
                float t = len2 > 1e-12f ? math.saturate(math.dot(p - a, e) / len2) : 0f;
                best = math.min(best, math.distancesq(p, a + e * t));
            }

            float d = math.sqrt(best);
            return inside ? -d : d;
        }

        private void PrepareHull()
        {
            int n = math.min(HullPoints.Length, MaxHullPoints);
            var planes = new List<float4>();
            _min = new float3(float.MaxValue);
            _max = new float3(float.MinValue);
            for (int i = 0; i < n; i++)
            {
                _min = math.min(_min, HullPoints[i]);
                _max = math.max(_max, HullPoints[i]);
            }

            if (n < 4)
            {
                _planes = Array.Empty<float4>();
                if (n == 0)
                {
                    _min = _max = float3.zero;
                }

                return;
            }

            float scale = math.max(1f, math.cmax(_max - _min));
            float eps = 1e-4f * scale;
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    for (int k = j + 1; k < n; k++)
                    {
                        float3 normal = math.cross(HullPoints[j] - HullPoints[i], HullPoints[k] - HullPoints[i]);
                        float len = math.length(normal);
                        if (len < 1e-8f * scale * scale)
                        {
                            continue;
                        }

                        normal /= len;
                        float d = math.dot(normal, HullPoints[i]);
                        bool above = false, below = false;
                        for (int m = 0; m < n && !(above && below); m++)
                        {
                            float s = math.dot(normal, HullPoints[m]) - d;
                            above |= s > eps;
                            below |= s < -eps;
                        }

                        if (above && below)
                        {
                            continue; // points on both sides: not a face
                        }

                        float4 plane = below || !above ? new float4(normal, d) : new float4(-normal, -d);
                        if (!below && above)
                        {
                            plane = new float4(-normal, -d); // all points above: flip so they are inside
                        }
                        else if (!above && !below)
                        {
                            // Flat set: keep both sides so the hull is a thin slab.
                            AddUnique(planes, new float4(-normal, -d), eps);
                        }

                        AddUnique(planes, plane, eps);
                    }
                }
            }

            _planes = planes.ToArray();
        }

        private static void AddUnique(List<float4> planes, float4 plane, float eps)
        {
            foreach (float4 p in planes)
            {
                if (math.all(math.abs(p - plane) < eps))
                {
                    return;
                }
            }

            planes.Add(plane);
        }
    }
}
