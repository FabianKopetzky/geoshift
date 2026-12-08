using System.Runtime.CompilerServices;
using LowPolyWorldbuilder.Core;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>New value of one voxel produced by an <see cref="IFieldOp"/>.</summary>
    public struct FieldSample
    {
        /// <summary>Signed distance in voxels (not yet quantised, so non-finite results can be detected).</summary>
        public float Distance;

        /// <summary>Packed material bytes (<see cref="Voxel.MaterialBits"/>).</summary>
        public uint MaterialBits;
    }

    /// <summary>
    /// An edit of the terrain field (T-09). <see cref="FieldOpRunner"/> calls <see cref="Prepare"/> once, then
    /// <see cref="Apply"/> for every voxel of the bricks inside <see cref="Bounds"/>, in parallel Burst jobs. Ops read the
    /// field as it was before the edit through a <see cref="FieldRegion"/>; they never touch bricks directly.
    /// </summary>
    public interface IFieldOp
    {
        /// <summary>World-space box outside which the op changes nothing.</summary>
        Aabb Bounds { get; }

        /// <summary>How many voxels beyond <see cref="Bounds"/> the op reads (neighbours, displacement).</summary>
        int ReadMargin { get; }

        /// <summary>Called once before <see cref="Apply"/> with the source region (averages, corrections).</summary>
        void Prepare(in FieldRegion source);

        /// <summary>New value of one voxel. Return the current distance and material to leave the voxel unchanged.</summary>
        /// <param name="voxel">Voxel coordinate.</param>
        /// <param name="current">Value before the edit.</param>
        /// <param name="source">The field before the edit, around the op.</param>
        FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source);
    }

    /// <summary>Notified before a brick is overwritten, so undo can keep its old content (T-09, Implementation Tickets 3.7).</summary>
    public interface IFieldEditRecorder
    {
        /// <summary>Called once per brick write, before the brick changes.</summary>
        void BeforeBrickWrite(TerrainField field, int3 brick);
    }

    /// <summary>
    /// Read-only dense copy of a box of voxels, taken before an op runs. Reads outside the box are clamped to its border.
    /// Positions are voxel coordinates; distances are in voxels.
    /// </summary>
    public struct FieldRegion
    {
        /// <summary>Voxels, x fastest, then y, then z.</summary>
        [ReadOnly] public NativeArray<Voxel> Voxels;

        /// <summary>Voxel coordinate of the first element.</summary>
        public int3 Min;

        /// <summary>Box size in voxels.</summary>
        public int3 Size;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>Largest voxel coordinate inside the box.</summary>
        public int3 Max => Min + Size - 1;

        /// <summary>Linear index of a voxel inside the box (no bounds check).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int IndexOf(int3 voxel)
        {
            int3 l = voxel - Min;
            return l.x + Size.x * (l.y + Size.y * l.z);
        }

        /// <summary>True if the voxel lies inside the box.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Contains(int3 voxel) => math.all(voxel >= Min & voxel < Min + Size);

        /// <summary>Voxel value, clamped to the box.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Voxel Get(int3 voxel) => Voxels[IndexOf(math.clamp(voxel, Min, Min + Size - 1))];

        /// <summary>Distance of a voxel, clamped to the box.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Distance(int3 voxel) => Get(voxel).DistanceVoxels;

        /// <summary>Trilinear distance at a voxel-space position.</summary>
        public float Sample(float3 position)
        {
            float3 cell = math.floor(position);
            float3 f = position - cell;
            var c = (int3)cell;
            float x00 = math.lerp(Distance(c), Distance(c + new int3(1, 0, 0)), f.x);
            float x10 = math.lerp(Distance(c + new int3(0, 1, 0)), Distance(c + new int3(1, 1, 0)), f.x);
            float x01 = math.lerp(Distance(c + new int3(0, 0, 1)), Distance(c + new int3(1, 0, 1)), f.x);
            float x11 = math.lerp(Distance(c + new int3(0, 1, 1)), Distance(c + new int3(1, 1, 1)), f.x);
            return math.lerp(math.lerp(x00, x10, f.y), math.lerp(x01, x11, f.y), f.z);
        }

        /// <summary>Central-difference gradient of the distance at a voxel (points out of the solid).</summary>
        public float3 Gradient(int3 v)
        {
            return 0.5f * new float3(
                Distance(v + new int3(1, 0, 0)) - Distance(v - new int3(1, 0, 0)),
                Distance(v + new int3(0, 1, 0)) - Distance(v - new int3(0, 1, 0)),
                Distance(v + new int3(0, 0, 1)) - Distance(v - new int3(0, 0, 1)));
        }

        /// <summary>Mean distance of the 3 × 3 × 3 neighbourhood of a voxel.</summary>
        public float BoxAverage(int3 v)
        {
            float sum = 0f;
            for (int z = -1; z <= 1; z++)
            {
                for (int y = -1; y <= 1; y++)
                {
                    for (int x = -1; x <= 1; x++)
                    {
                        sum += Distance(v + new int3(x, y, z));
                    }
                }
            }

            return sum * (1f / 27f);
        }
    }

    /// <summary>
    /// Signed distance combinations with a smooth blend (ST-16). <c>k</c> is the blend width in the units of the
    /// distances; 0 gives the hard result.
    /// </summary>
    public static class SdfCombine
    {
        /// <summary>Polynomial smooth minimum: equals <c>min(a, b)</c> where |a - b| ≥ k and never exceeds it.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float SmoothMin(float a, float b, float k)
        {
            if (!(k > 0f))
            {
                return math.min(a, b);
            }

            float h = math.max(k - math.abs(a - b), 0f) / k;
            return math.min(a, b) - h * h * k * 0.25f;
        }

        /// <summary>Smooth maximum, the mirror of <see cref="SmoothMin"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float SmoothMax(float a, float b, float k) => -SmoothMin(-a, -b, k);

        /// <summary>Smooth union of two solids (adds <paramref name="b"/> to <paramref name="a"/>).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float SmoothUnion(float a, float b, float k) => SmoothMin(a, b, k);

        /// <summary>Smooth difference: removes solid <paramref name="b"/> from <paramref name="a"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float SmoothDifference(float a, float b, float k) => SmoothMax(a, -b, k);

        /// <summary>Smooth intersection of two solids.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float SmoothIntersection(float a, float b, float k) => SmoothMax(a, b, k);
    }
}
