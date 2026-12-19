using System;
using LowPolyWorldbuilder.Core;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>Shape of a <see cref="RegionSelection"/>.</summary>
    public enum RegionShape : byte
    {
        /// <summary>Oriented box.</summary>
        Box = 0,

        /// <summary>Sphere.</summary>
        Sphere = 1,
    }

    /// <summary>A box or sphere that selects part of the world for the region operations (T-39, ST-14).</summary>
    public struct RegionSelection
    {
        /// <summary>Shape.</summary>
        public RegionShape Shape;

        /// <summary>Centre in metres.</summary>
        public float3 Center;

        /// <summary>Rotation of a box.</summary>
        public quaternion Rotation;

        /// <summary>Half extents of a box; the radius of a sphere in x.</summary>
        public float3 Extents;

        /// <summary>A box selection.</summary>
        public static RegionSelection Box(float3 center, float3 halfExtents, quaternion? rotation = null) =>
            new RegionSelection { Shape = RegionShape.Box, Center = center, Rotation = rotation ?? quaternion.identity, Extents = math.max(halfExtents, 0.01f) };

        /// <summary>A sphere selection.</summary>
        public static RegionSelection Sphere(float3 center, float radius) =>
            new RegionSelection { Shape = RegionShape.Sphere, Center = center, Rotation = quaternion.identity, Extents = math.max(radius, 0.01f) };

        /// <summary>Signed distance in metres from a point to the selection (negative inside).</summary>
        public float SignedDistance(float3 p)
        {
            if (Shape == RegionShape.Sphere)
            {
                return math.length(p - Center) - Extents.x;
            }

            float3 q = math.abs(math.mul(math.conjugate(Rotation), p - Center)) - Extents;
            return math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f);
        }

        /// <summary>True if the point is inside the selection.</summary>
        public bool Contains(float3 p) => SignedDistance(p) <= 0f;

        /// <summary>World-space box around the selection.</summary>
        public Aabb Bounds
        {
            get
            {
                if (Shape == RegionShape.Sphere)
                {
                    return new Aabb(Center - Extents.x, Center + Extents.x);
                }

                float3 r = math.abs(math.mul(Rotation, new float3(Extents.x, 0f, 0f))) + math.abs(math.mul(Rotation, new float3(0f, Extents.y, 0f)))
                    + math.abs(math.mul(Rotation, new float3(0f, 0f, Extents.z)));
                return new Aabb(Center - r, Center + r);
            }
        }
    }

    /// <summary>
    /// Where a copied selection lands: the selection's local frame is scaled by <see cref="Scale"/> (negative components
    /// mirror), rotated by <see cref="Rotation"/> and placed at <see cref="Center"/>.
    /// </summary>
    public struct RegionPlacement
    {
        /// <summary>Centre of the placed copy.</summary>
        public float3 Center;

        /// <summary>Rotation of the placed copy.</summary>
        public quaternion Rotation;

        /// <summary>Scale of the selection's local axes; negative mirrors that axis.</summary>
        public float3 Scale;

        /// <summary>The selection's own place (copy in place).</summary>
        public static RegionPlacement InPlace(in RegionSelection selection) =>
            new RegionPlacement { Center = selection.Center, Rotation = selection.Rotation, Scale = new float3(1f) };

        /// <summary>The selection moved by an offset (duplicate).</summary>
        public static RegionPlacement Offset(in RegionSelection selection, float3 offset)
        {
            RegionPlacement p = InPlace(selection);
            p.Center += offset;
            return p;
        }

        /// <summary>
        /// The mirror image of the selection across the face on the positive side of local <paramref name="axis"/> (0 x, 1 y,
        /// 2 z): the copy lies next to the selection.
        /// </summary>
        public static RegionPlacement Mirror(in RegionSelection selection, int axis)
        {
            RegionPlacement p = InPlace(selection);
            float3 a = default;
            a[axis] = 2f * selection.Extents[axis];
            p.Center = selection.Center + math.mul(selection.Rotation, a);
            p.Scale = new float3(1f);
            p.Scale[axis] = -1f;
            return p;
        }

        /// <summary>Smallest scale magnitude: the factor distances are multiplied by (a lower bound keeps them valid).</summary>
        public float DistanceScale => math.cmin(math.abs(Scale));

        /// <summary>Maps a world position inside the source selection to its place in the copy.</summary>
        public float3 Map(in RegionSelection source, float3 p)
        {
            float3 local = math.mul(math.conjugate(source.Rotation), p - source.Center);
            return Center + math.mul(Rotation, local * Scale);
        }

        /// <summary>Maps a position of the copy back to the source selection's space.</summary>
        public float3 Inverse(in RegionSelection source, float3 p)
        {
            float3 local = math.mul(math.conjugate(Rotation), p - Center) / Scale;
            return source.Center + math.mul(source.Rotation, local);
        }

        /// <summary>World-space box around the placed copy of a selection.</summary>
        public Aabb Bounds(in RegionSelection source)
        {
            Aabb b = Aabb.Empty;
            float3 e = source.Shape == RegionShape.Sphere ? new float3(source.Extents.x) : source.Extents;
            for (int i = 0; i < 8; i++)
            {
                float3 corner = new float3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
                float3 p = Center + math.mul(Rotation, corner * Scale);
                b = b.Encapsulate(new Aabb(p, p));
            }

            return b;
        }
    }

    /// <summary>
    /// A dense copy of the voxels around a selection (T-39), taken before an edit. It owns native memory: dispose it.
    /// </summary>
    public sealed class RegionClipboard : IDisposable
    {
        private readonly NativeScope _scope;
        private NativeArray<Voxel> _data;

        private RegionClipboard(NativeScope scope, in RegionSelection source, int3 min, int3 size, float voxelSize)
        {
            _scope = scope;
            Source = source;
            Min = min;
            Size = size;
            VoxelSize = voxelSize;
            _data = scope.AllocateArray<Voxel>(size.x * size.y * size.z, Allocator.Persistent, "Region.Clipboard", NativeArrayOptions.UninitializedMemory);
        }

        /// <summary>The selection that was copied.</summary>
        public RegionSelection Source { get; }

        /// <summary>First voxel of the copy.</summary>
        public int3 Min { get; }

        /// <summary>Size of the copy in voxels.</summary>
        public int3 Size { get; }

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize { get; }

        /// <summary>The voxels, x fastest.</summary>
        public NativeArray<Voxel> Data => _data;

        /// <summary>Copies the voxels around a selection (with a two voxel margin).</summary>
        public static RegionClipboard Capture(TerrainField field, in RegionSelection selection, NativeScope scope)
        {
            Aabb b = selection.Bounds;
            var min = (int3)math.floor(b.Min / field.VoxelSize) - 2;
            var max = (int3)math.ceil(b.Max / field.VoxelSize) + 2;
            field.EnsureResidentVoxels(min, max);
            int3 size = max - min + 1;
            var clip = new RegionClipboard(scope, selection, min, size, field.VoxelSize);
            int i = 0;
            for (int z = 0; z < size.z; z++)
            {
                for (int y = 0; y < size.y; y++)
                {
                    for (int x = 0; x < size.x; x++)
                    {
                        clip._data[i++] = field.GetVoxel(min + new int3(x, y, z));
                    }
                }
            }

            return clip;
        }

        /// <summary>Releases the copy.</summary>
        public void Dispose()
        {
            if (_data.IsCreated)
            {
                _scope.Free(ref _data);
            }
        }
    }

    /// <summary>
    /// Paste (T-39): writes a <see cref="RegionClipboard"/> into the terrain at a <see cref="RegionPlacement"/>. Inside the
    /// placed selection the terrain is replaced by the copy, resampled trilinearly (rotation and scale), with a half voxel
    /// blend at the border. The clipboard must stay alive while the op runs.
    /// </summary>
    public unsafe struct RegionPasteOp : IFieldOp
    {
        /// <summary>The copied selection.</summary>
        public RegionSelection Source;

        /// <summary>Where the copy lands.</summary>
        public RegionPlacement Placement;

        /// <summary>Pointer to the clipboard's voxels.</summary>
        [Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public Voxel* Data;

        /// <summary>First voxel of the clipboard.</summary>
        public int3 DataMin;

        /// <summary>Clipboard size in voxels.</summary>
        public int3 DataSize;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        private Aabb _bounds;

        /// <summary>Creates the op.</summary>
        public static RegionPasteOp Create(RegionClipboard clipboard, in RegionPlacement placement)
        {
            if (clipboard == null)
            {
                throw new ArgumentNullException(nameof(clipboard));
            }

            float margin = 3f * clipboard.VoxelSize;
            Aabb b = placement.Bounds(clipboard.Source);
            return new RegionPasteOp
            {
                Source = clipboard.Source,
                Placement = placement,
                Data = (Voxel*)clipboard.Data.GetUnsafeReadOnlyPtr(),
                DataMin = clipboard.Min,
                DataSize = clipboard.Size,
                VoxelSize = clipboard.VoxelSize,
                _bounds = new Aabb(b.Min - margin, b.Max + margin),
            };
        }

        /// <inheritdoc/>
        public Aabb Bounds => _bounds;

        /// <inheritdoc/>
        public int ReadMargin => 1;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
        }

        private float DistanceAt(int3 voxel)
        {
            int3 l = math.clamp(voxel - DataMin, 0, DataSize - 1);
            return Data[l.x + DataSize.x * (l.y + DataSize.y * l.z)].DistanceVoxels;
        }

        /// <inheritdoc/>
        public FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)
        {
            var result = new FieldSample { Distance = current.DistanceVoxels, MaterialBits = current.MaterialBits };
            float3 p = (float3)voxel * VoxelSize;
            float3 q = Placement.Inverse(Source, p);
            float scale = Placement.DistanceScale;
            float sd = Source.SignedDistance(q) * scale;
            float w = math.saturate(0.5f - sd / VoxelSize);
            if (w <= 0f)
            {
                return result;
            }

            float3 v = q / VoxelSize;
            float3 cell = math.floor(v);
            float3 f = v - cell;
            var c = (int3)cell;
            float x00 = math.lerp(DistanceAt(c), DistanceAt(c + new int3(1, 0, 0)), f.x);
            float x10 = math.lerp(DistanceAt(c + new int3(0, 1, 0)), DistanceAt(c + new int3(1, 1, 0)), f.x);
            float x01 = math.lerp(DistanceAt(c + new int3(0, 0, 1)), DistanceAt(c + new int3(1, 0, 1)), f.x);
            float x11 = math.lerp(DistanceAt(c + new int3(0, 1, 1)), DistanceAt(c + new int3(1, 1, 1)), f.x);
            float clip = math.lerp(math.lerp(x00, x10, f.y), math.lerp(x01, x11, f.y), f.z) * scale;
            result.Distance = math.lerp(result.Distance, clip, w);
            if (w >= 0.5f)
            {
                int3 n = math.clamp((int3)math.round(v) - DataMin, 0, DataSize - 1);
                Voxel nearest = Data[n.x + DataSize.x * (n.y + DataSize.y * n.z)];
                if (nearest.DistanceVoxels < 1f)
                {
                    result.MaterialBits = nearest.MaterialBits;
                }
            }

            return result;
        }
    }

    /// <summary>What a <see cref="RegionFillOp"/> does inside the selection.</summary>
    public enum RegionFillMode : byte
    {
        /// <summary>Removes the terrain (air).</summary>
        Delete = 0,

        /// <summary>Makes the whole selection solid.</summary>
        Fill = 1,
    }

    /// <summary>Delete or fill a selection (T-39): an exact signed distance difference or union with the selection's shape.</summary>
    public struct RegionFillOp : IFieldOp
    {
        /// <summary>The selection.</summary>
        public RegionSelection Selection;

        /// <summary>Delete or fill.</summary>
        public RegionFillMode Mode;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>Creates the op.</summary>
        public static RegionFillOp Create(in RegionSelection selection, RegionFillMode mode, float voxelSize) =>
            new RegionFillOp { Selection = selection, Mode = mode, VoxelSize = voxelSize };

        /// <inheritdoc/>
        public Aabb Bounds
        {
            get
            {
                Aabb b = Selection.Bounds;
                float m = 3f * VoxelSize;
                return new Aabb(b.Min - m, b.Max + m);
            }
        }

        /// <inheritdoc/>
        public int ReadMargin => 1;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
        }

        /// <inheritdoc/>
        public FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)
        {
            var result = new FieldSample { Distance = current.DistanceVoxels, MaterialBits = current.MaterialBits };
            float s = Selection.SignedDistance((float3)voxel * VoxelSize) / VoxelSize;
            result.Distance = Mode == RegionFillMode.Delete ? math.max(result.Distance, -s) : math.min(result.Distance, s);
            return result;
        }
    }
}
