using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>Shape of a <see cref="FoliageVolumeShape"/>.</summary>
    public enum FoliageVolumeKind : byte
    {
        /// <summary>A box (rotated with its transform).</summary>
        Box = 0,

        /// <summary>A vertical prism: a polygon in the local XZ plane, extruded from <see cref="FoliageVolumeShape.MinY"/> to <see cref="FoliageVolumeShape.MaxY"/>.</summary>
        Polygon = 1,
    }

    /// <summary>
    /// A box or polygon prism in local space (T-28): the shape of exclusion volumes (FO-15) and of scatter regions (FO-14).
    /// Convert it to the blittable <see cref="FoliageVolume"/> with a transform through <see cref="FoliageVolumeBuffer.Add"/>.
    /// </summary>
    [Serializable]
    public sealed class FoliageVolumeShape
    {
        /// <summary>Box or polygon.</summary>
        public FoliageVolumeKind Kind = FoliageVolumeKind.Box;

        /// <summary>Box centre in local space.</summary>
        public Vector3 Center = Vector3.zero;

        /// <summary>Box size in local space.</summary>
        public Vector3 Size = new Vector3(10f, 10f, 10f);

        /// <summary>Polygon corners in the local XZ plane (at least 3; the polygon closes itself).</summary>
        public List<Vector2> Points = new List<Vector2> { new Vector2(-5f, -5f), new Vector2(5f, -5f), new Vector2(5f, 5f), new Vector2(-5f, 5f) };

        /// <summary>Bottom of the polygon prism in local space.</summary>
        public float MinY = -10f;

        /// <summary>Top of the polygon prism in local space.</summary>
        public float MaxY = 10f;

        /// <summary>True if the shape encloses any volume.</summary>
        public bool IsValid => Kind == FoliageVolumeKind.Box ? Size.x > 0f && Size.y > 0f && Size.z > 0f : Points != null && Points.Count >= 3 && MaxY > MinY;

        /// <summary>Local-space bounds.</summary>
        public Bounds LocalBounds
        {
            get
            {
                if (Kind == FoliageVolumeKind.Box)
                {
                    return new Bounds(Center, Size);
                }

                var min = new Vector2(float.MaxValue, float.MaxValue);
                var max = new Vector2(float.MinValue, float.MinValue);
                foreach (Vector2 p in Points)
                {
                    min = Vector2.Min(min, p);
                    max = Vector2.Max(max, p);
                }

                if (Points.Count == 0)
                {
                    min = max = Vector2.zero;
                }

                var b = new Bounds();
                b.SetMinMax(new Vector3(min.x, MinY, min.y), new Vector3(max.x, MaxY, max.y));
                return b;
            }
        }

        /// <summary>Copies another shape's values.</summary>
        public void CopyFrom(FoliageVolumeShape other)
        {
            Kind = other.Kind;
            Center = other.Center;
            Size = other.Size;
            Points = new List<Vector2>(other.Points ?? new List<Vector2>());
            MinY = other.MinY;
            MaxY = other.MaxY;
        }
    }

    /// <summary>
    /// A placed <see cref="FoliageVolumeShape"/> in blittable form for Burst jobs. Polygon corners live in a shared array
    /// (<see cref="FoliageVolumeSet.Points"/>) at <see cref="PointStart"/>.
    /// </summary>
    public struct FoliageVolume
    {
        /// <summary>World to local space.</summary>
        public float4x4 WorldToLocal;

        /// <summary>Local-space box (for polygons: the prism's bounds).</summary>
        public float3 LocalMin;

        /// <summary>Local-space box maximum.</summary>
        public float3 LocalMax;

        /// <summary>World-space bounds of the volume.</summary>
        public Aabb WorldBounds;

        /// <summary>Box or polygon.</summary>
        public FoliageVolumeKind Kind;

        /// <summary>First polygon corner in the shared corner array.</summary>
        public int PointStart;

        /// <summary>Number of polygon corners.</summary>
        public int PointCount;

        /// <summary>True if a world position lies inside (corners: the set's shared array).</summary>
        public bool Contains(float3 world, NativeArray<float2> points)
        {
            float3 q = math.transform(WorldToLocal, world);
            if (!math.all(q >= LocalMin & q <= LocalMax))
            {
                return false;
            }

            return Kind == FoliageVolumeKind.Box || InsidePolygon(q.xz, points, PointStart, PointCount);
        }

        /// <summary>Even-odd point in polygon test.</summary>
        public static bool InsidePolygon(float2 p, NativeArray<float2> points, int start, int count)
        {
            bool inside = false;
            for (int i = 0, j = count - 1; i < count; j = i++)
            {
                float2 a = points[start + i], b = points[start + j];
                if (a.y > p.y != b.y > p.y && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                {
                    inside = !inside;
                }
            }

            return inside;
        }
    }

    /// <summary>Volumes and their polygon corners, for jobs (read only).</summary>
    public struct FoliageVolumeSet
    {
        /// <summary>The volumes.</summary>
        [ReadOnly] public NativeArray<FoliageVolume> Volumes;

        /// <summary>Polygon corners of all volumes.</summary>
        [ReadOnly] public NativeArray<float2> Points;

        /// <summary>Number of volumes.</summary>
        public int Count => Volumes.Length;

        /// <summary>True if any volume contains the position.</summary>
        public bool ContainsAny(float3 world)
        {
            for (int i = 0; i < Volumes.Length; i++)
            {
                FoliageVolume v = Volumes[i];
                if (v.WorldBounds.Contains(world) && v.Contains(world, Points))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// True if any volume contains the position or a point <paramref name="margin"/> metres from it along X or Z (so a
        /// point just outside stays outside after its position is quantised).
        /// </summary>
        public bool ContainsAnyNear(float3 world, float margin)
        {
            return ContainsAny(world) || ContainsAny(world + new float3(margin, 0f, 0f)) || ContainsAny(world - new float3(margin, 0f, 0f)) ||
                   ContainsAny(world + new float3(0f, 0f, margin)) || ContainsAny(world - new float3(0f, 0f, margin));
        }

        /// <summary>True if volume <paramref name="index"/> contains the position.</summary>
        public bool Contains(int index, float3 world) => Volumes[index].Contains(world, Points);
    }

    /// <summary>
    /// Owns the native arrays of a <see cref="FoliageVolumeSet"/> (T-28). Fill it with <see cref="Add"/>, read it with
    /// <see cref="AsSet"/>. Its memory is tracked by the <see cref="NativeScope"/> it was created with.
    /// </summary>
    public sealed class FoliageVolumeBuffer : IDisposable
    {
        private readonly NativeScope _scope;
        private readonly IntPtr _token;
        private NativeList<FoliageVolume> _volumes;
        private NativeList<float2> _points;

        /// <summary>Creates an empty buffer tracked by <paramref name="scope"/>.</summary>
        public FoliageVolumeBuffer(NativeScope scope)
        {
            _scope = scope ?? throw new ArgumentNullException(nameof(scope));
            _volumes = new NativeList<FoliageVolume>(4, Allocator.Persistent);
            _points = new NativeList<float2>(16, Allocator.Persistent);
            _token = _scope.TrackContainer("FoliageVolumeBuffer", 0);
            Track();
        }

        /// <summary>Number of volumes.</summary>
        public int Count => _volumes.Length;

        /// <summary>The volume at an index.</summary>
        public FoliageVolume this[int index] => _volumes[index];

        /// <summary>Removes every volume.</summary>
        public void Clear()
        {
            _volumes.Clear();
            _points.Clear();
        }

        /// <summary>Adds a shape placed by <paramref name="localToWorld"/>; invalid shapes are skipped.</summary>
        /// <returns>The volume's index, or -1 if it was skipped.</returns>
        public int Add(FoliageVolumeShape shape, Matrix4x4 localToWorld)
        {
            if (shape == null || !shape.IsValid || Mathf.Abs(localToWorld.determinant) < 1e-12f)
            {
                return -1;
            }

            Bounds local = shape.LocalBounds;
            var volume = new FoliageVolume
            {
                WorldToLocal = localToWorld.inverse,
                LocalMin = local.min,
                LocalMax = local.max,
                Kind = shape.Kind,
                PointStart = _points.Length,
                PointCount = shape.Kind == FoliageVolumeKind.Polygon ? shape.Points.Count : 0,
                WorldBounds = TransformBounds(local, localToWorld),
            };

            if (shape.Kind == FoliageVolumeKind.Polygon)
            {
                foreach (Vector2 p in shape.Points)
                {
                    _points.Add(new float2(p.x, p.y));
                }
            }

            _volumes.Add(volume);
            Track();
            return _volumes.Length - 1;
        }

        /// <summary>Adds an axis-aligned world box.</summary>
        /// <returns>The volume's index.</returns>
        public int AddBox(Aabb box)
        {
            var shape = new FoliageVolumeShape { Kind = FoliageVolumeKind.Box, Center = box.Center, Size = box.Size };
            return Add(shape, Matrix4x4.identity);
        }

        /// <summary>The volumes for a job (valid until the buffer changes).</summary>
        public FoliageVolumeSet AsSet() => new FoliageVolumeSet { Volumes = _volumes.AsArray(), Points = _points.AsArray() };

        /// <summary>Frees the arrays.</summary>
        public void Dispose()
        {
            if (_volumes.IsCreated)
            {
                _volumes.Dispose();
                _points.Dispose();
                _scope.UntrackContainer(_token);
            }
        }

        /// <summary>World bounds of a local box under a transform.</summary>
        public static Aabb TransformBounds(Bounds local, Matrix4x4 m)
        {
            Aabb result = Aabb.Empty;
            Vector3 min = local.min, max = local.max;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) != 0 ? max.x : min.x, (i & 2) != 0 ? max.y : min.y, (i & 4) != 0 ? max.z : min.z);
                result = result.Encapsulate((float3)m.MultiplyPoint3x4(corner));
            }

            return result;
        }

        private void Track() => _scope.UpdateContainer(_token, _volumes.Capacity * (long)UnsafeSize + _points.Capacity * 8L);

        private static int UnsafeSize => Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<FoliageVolume>();
    }
}
