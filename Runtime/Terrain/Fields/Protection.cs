using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Core;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>Shape of a <see cref="ProtectionVolume"/>.</summary>
    public enum ProtectionShape : byte
    {
        /// <summary>Oriented box (centre, rotation, half extents).</summary>
        Box = 0,

        /// <summary>Sphere (centre, radius in <see cref="ProtectionVolume.Extents"/> x).</summary>
        Sphere = 1,

        /// <summary>Convex volume: the intersection of up to <see cref="ProtectionVolume.MaxPlanes"/> half spaces.</summary>
        Convex = 2,
    }

    /// <summary>
    /// A region of the world that edits may not change (T-39, ST-23). Blittable, so jobs can test it. A voxel is protected if
    /// its sample position (voxel coordinate times voxel size) lies inside the volume, borders included.
    /// </summary>
    public unsafe struct ProtectionVolume
    {
        /// <summary>Largest number of planes of a convex volume.</summary>
        public const int MaxPlanes = 16;

        /// <summary>Shape.</summary>
        public ProtectionShape Shape;

        /// <summary>Centre in metres.</summary>
        public float3 Center;

        /// <summary>Rotation of a box.</summary>
        public quaternion Rotation;

        /// <summary>Box half extents, or the radius of a sphere in x; for a convex volume the half extents of its bounding box around the centre.</summary>
        public float3 Extents;

        /// <summary>Planes in use.</summary>
        public int PlaneCount;

        /// <summary>Planes of a convex volume: unit normal pointing out (x, y, z) and the offset d; inside means <c>dot(n, p) - d ≤ 0</c>.</summary>
        public fixed float Planes[MaxPlanes * 4];

        /// <summary>A box.</summary>
        public static ProtectionVolume Box(float3 center, quaternion rotation, float3 halfExtents) =>
            new ProtectionVolume { Shape = ProtectionShape.Box, Center = center, Rotation = rotation, Extents = math.max(halfExtents, 0f) };

        /// <summary>A sphere.</summary>
        public static ProtectionVolume Sphere(float3 center, float radius) =>
            new ProtectionVolume { Shape = ProtectionShape.Sphere, Center = center, Rotation = quaternion.identity, Extents = math.max(radius, 0f) };

        /// <summary>
        /// A vertical prism over a convex polygon (counter-clockwise seen from above, at most <see cref="MaxPlanes"/> - 2
        /// corners) between two heights.
        /// </summary>
        public static ProtectionVolume Prism(IReadOnlyList<float2> polygon, float minY, float maxY)
        {
            if (polygon == null || polygon.Count < 3 || polygon.Count > MaxPlanes - 2)
            {
                throw new ArgumentException($"A convex prism has 3 to {MaxPlanes - 2} corners.");
            }

            var v = new ProtectionVolume { Shape = ProtectionShape.Convex, Rotation = quaternion.identity };
            float2 lo = new float2(float.MaxValue);
            float2 hi = new float2(float.MinValue);
            for (int i = 0; i < polygon.Count; i++)
            {
                float2 a = polygon[i];
                float2 b = polygon[(i + 1) % polygon.Count];
                float2 edge = math.normalizesafe(b - a);
                var n = new float2(edge.y, -edge.x); // outward for a counter-clockwise polygon
                v.AddPlane(new float3(n.x, 0f, n.y), math.dot(n, a));
                lo = math.min(lo, a);
                hi = math.max(hi, a);
            }

            v.AddPlane(new float3(0f, 1f, 0f), maxY);
            v.AddPlane(new float3(0f, -1f, 0f), -minY);
            v.Center = new float3(0.5f * (lo.x + hi.x), 0.5f * (minY + maxY), 0.5f * (lo.y + hi.y));
            v.Extents = new float3(0.5f * (hi.x - lo.x), 0.5f * (maxY - minY), 0.5f * (hi.y - lo.y));
            return v;
        }

        /// <summary>Adds a half space to a convex volume.</summary>
        public void AddPlane(float3 normal, float offset)
        {
            if (PlaneCount >= MaxPlanes)
            {
                throw new InvalidOperationException($"A convex volume has at most {MaxPlanes} planes.");
            }

            float len = math.length(normal);
            if (!(len > 1e-9f))
            {
                throw new ArgumentException("The plane normal must not be zero.", nameof(normal));
            }

            float3 n = normal / len;
            Planes[PlaneCount * 4] = n.x;
            Planes[PlaneCount * 4 + 1] = n.y;
            Planes[PlaneCount * 4 + 2] = n.z;
            Planes[PlaneCount * 4 + 3] = offset / len;
            PlaneCount++;
        }

        /// <summary>World-space box around the volume.</summary>
        public Aabb Bounds
        {
            get
            {
                switch (Shape)
                {
                    case ProtectionShape.Sphere:
                        return new Aabb(Center - Extents.x, Center + Extents.x);
                    case ProtectionShape.Box:
                    {
                        float3 r = math.abs(math.mul(Rotation, new float3(Extents.x, 0f, 0f))) + math.abs(math.mul(Rotation, new float3(0f, Extents.y, 0f)))
                            + math.abs(math.mul(Rotation, new float3(0f, 0f, Extents.z)));
                        return new Aabb(Center - r, Center + r);
                    }

                    default:
                        return new Aabb(Center - Extents, Center + Extents);
                }
            }
        }

        /// <summary>True if the point is inside the volume (borders included).</summary>
        public bool Contains(float3 p)
        {
            switch (Shape)
            {
                case ProtectionShape.Sphere:
                    return math.lengthsq(p - Center) <= Extents.x * Extents.x;
                case ProtectionShape.Box:
                {
                    float3 l = math.abs(math.mul(math.conjugate(Rotation), p - Center));
                    return math.all(l <= Extents);
                }

                default:
                    for (int i = 0; i < PlaneCount; i++)
                    {
                        if (Planes[i * 4] * p.x + Planes[i * 4 + 1] * p.y + Planes[i * 4 + 2] * p.z - Planes[i * 4 + 3] > 1e-4f)
                        {
                            return false;
                        }
                    }

                    return PlaneCount > 0;
            }
        }

        /// <summary>True if the point lies in any of the first <paramref name="count"/> volumes.</summary>
        public static bool AnyContains(in NativeArray<ProtectionVolume> volumes, int count, float3 p)
        {
            for (int i = 0; i < count; i++)
            {
                if (volumes[i].Contains(p))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// The protection volumes of a world (T-39): edited by the Protection window and the Region tool, kept on the
    /// <see cref="TerrainField"/> (<see cref="TerrainField.Protection"/>) so every op runner respects them, and stored in
    /// <c>protection.lpwv</c> next to the tile folders.
    /// </summary>
    public sealed class ProtectionList
    {
        /// <summary>File name inside the world's data folder.</summary>
        public const string FileName = "protection.lpwv";

        private const string Magic = "LPWV1";
        private readonly List<Entry> _entries = new List<Entry>();

        /// <summary>One named volume that can be switched off.</summary>
        public struct Entry
        {
            /// <summary>Display name.</summary>
            public string Name;

            /// <summary>False to ignore the volume without deleting it.</summary>
            public bool Enabled;

            /// <summary>The volume.</summary>
            public ProtectionVolume Volume;
        }

        [Serializable]
        private sealed class Dto
        {
            public List<VolumeDto> Volumes = new List<VolumeDto>();
        }

        [Serializable]
        private sealed class VolumeDto
        {
            public string Name;
            public bool Enabled;
            public int Shape;
            public Vector3 Center;
            public Quaternion Rotation;
            public Vector3 Extents;
            public List<float> Planes = new List<float>();
        }

        /// <summary>Changes whenever the list changes.</summary>
        public int Version { get; private set; }

        /// <summary>True if the list differs from the saved file.</summary>
        public bool IsDirty { get; private set; }

        /// <summary>The volumes.</summary>
        public IReadOnlyList<Entry> Entries => _entries;

        /// <summary>Number of enabled volumes.</summary>
        public int EnabledCount
        {
            get
            {
                int n = 0;
                foreach (Entry e in _entries)
                {
                    n += e.Enabled ? 1 : 0;
                }

                return n;
            }
        }

        /// <summary>Adds an enabled volume.</summary>
        /// <returns>Its index.</returns>
        public int Add(string name, in ProtectionVolume volume)
        {
            _entries.Add(new Entry { Name = string.IsNullOrEmpty(name) ? "Protected area" : name, Enabled = true, Volume = volume });
            Touch();
            return _entries.Count - 1;
        }

        /// <summary>Removes a volume.</summary>
        public void RemoveAt(int index)
        {
            _entries.RemoveAt(index);
            Touch();
        }

        /// <summary>Turns a volume on or off.</summary>
        public void SetEnabled(int index, bool enabled)
        {
            Entry e = _entries[index];
            if (e.Enabled != enabled)
            {
                e.Enabled = enabled;
                _entries[index] = e;
                Touch();
            }
        }

        /// <summary>Renames a volume.</summary>
        public void Rename(int index, string name)
        {
            Entry e = _entries[index];
            e.Name = name;
            _entries[index] = e;
            Touch();
        }

        /// <summary>Removes every volume.</summary>
        public void Clear()
        {
            if (_entries.Count > 0)
            {
                _entries.Clear();
                Touch();
            }
        }

        /// <summary>True if a point lies in an enabled volume.</summary>
        public bool IsProtected(float3 point)
        {
            foreach (Entry e in _entries)
            {
                if (e.Enabled && e.Volume.Contains(point))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Marks the list as saved.</summary>
        public void MarkSaved() => IsDirty = false;

        private void Touch()
        {
            Version++;
            IsDirty = true;
        }

        /// <summary>
        /// Copies the enabled volumes that touch <paramref name="bounds"/> into a job array (always at least one element).
        /// </summary>
        /// <returns>The array and the number of volumes in it.</returns>
        public NativeArray<ProtectionVolume> CopyForJob(NativeScope scope, in Aabb bounds, out int count)
        {
            count = 0;
            foreach (Entry e in _entries)
            {
                if (e.Enabled && e.Volume.Bounds.Intersects(bounds))
                {
                    count++;
                }
            }

            NativeArray<ProtectionVolume> array = scope.AllocateArray<ProtectionVolume>(math.max(count, 1), Allocator.TempJob, "Protection.Volumes");
            int i = 0;
            foreach (Entry e in _entries)
            {
                if (e.Enabled && e.Volume.Bounds.Intersects(bounds))
                {
                    array[i++] = e.Volume;
                }
            }

            return array;
        }

        /// <summary>Serialises the list.</summary>
        public unsafe byte[] ToBytes()
        {
            var dto = new Dto();
            foreach (Entry e in _entries)
            {
                ProtectionVolume v = e.Volume;
                var d = new VolumeDto
                {
                    Name = e.Name,
                    Enabled = e.Enabled,
                    Shape = (int)v.Shape,
                    Center = v.Center,
                    Rotation = new Quaternion(v.Rotation.value.x, v.Rotation.value.y, v.Rotation.value.z, v.Rotation.value.w),
                    Extents = v.Extents,
                };
                for (int i = 0; i < v.PlaneCount * 4; i++)
                {
                    d.Planes.Add(v.Planes[i]);
                }

                dto.Volumes.Add(d);
            }

            return Encoding.UTF8.GetBytes(Magic + "\n" + JsonUtility.ToJson(dto));
        }

        /// <summary>Reads a list written by <see cref="ToBytes"/>.</summary>
        /// <exception cref="InvalidDataException">The data is not a protection file.</exception>
        public static unsafe ProtectionList FromBytes(byte[] bytes)
        {
            string text = bytes == null ? string.Empty : Encoding.UTF8.GetString(bytes);
            if (!text.StartsWith(Magic + "\n", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Not a protection file.");
            }

            Dto dto;
            try
            {
                dto = JsonUtility.FromJson<Dto>(text.Substring(Magic.Length + 1));
            }
            catch (ArgumentException e)
            {
                throw new InvalidDataException(e.Message);
            }

            var list = new ProtectionList();
            foreach (VolumeDto d in dto?.Volumes ?? new List<VolumeDto>())
            {
                var v = new ProtectionVolume
                {
                    Shape = (ProtectionShape)math.clamp(d.Shape, 0, 2),
                    Center = d.Center,
                    Rotation = new quaternion(d.Rotation.x, d.Rotation.y, d.Rotation.z, d.Rotation.w),
                    Extents = d.Extents,
                };
                int planes = math.min(d.Planes.Count / 4, ProtectionVolume.MaxPlanes);
                for (int i = 0; i < planes * 4; i++)
                {
                    v.Planes[i] = d.Planes[i];
                }

                v.PlaneCount = planes;
                list._entries.Add(new Entry { Name = d.Name, Enabled = d.Enabled, Volume = v });
            }

            list.IsDirty = false;
            return list;
        }
    }
}
