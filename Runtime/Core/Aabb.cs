using System;
using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>Axis-aligned bounding box in world space (float). Burst compatible.</summary>
    [Serializable]
    public struct Aabb : IEquatable<Aabb>
    {
        /// <summary>Minimum corner.</summary>
        public float3 Min;

        /// <summary>Maximum corner.</summary>
        public float3 Max;

        /// <summary>Creates a box from its corners.</summary>
        public Aabb(float3 min, float3 max)
        {
            Min = min;
            Max = max;
        }

        /// <summary>An inverted box that contains nothing; encapsulating anything into it yields that thing.</summary>
        public static Aabb Empty => new Aabb(new float3(float.MaxValue), new float3(float.MinValue));

        /// <summary>Creates a box from a center and half extents.</summary>
        public static Aabb FromCenterExtents(float3 center, float3 extents) => new Aabb(center - extents, center + extents);

        /// <summary>True if Min is not greater than Max on any axis.</summary>
        public bool IsValid => math.all(Min <= Max);

        /// <summary>Center point.</summary>
        public float3 Center => (Min + Max) * 0.5f;

        /// <summary>Full size along each axis.</summary>
        public float3 Size => Max - Min;

        /// <summary>Half size along each axis.</summary>
        public float3 Extents => (Max - Min) * 0.5f;

        /// <summary>True if the point is inside or on the boundary.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Contains(float3 point) => math.all(point >= Min & point <= Max);

        /// <summary>True if <paramref name="other"/> lies completely inside this box.</summary>
        public bool Contains(Aabb other) => math.all(other.Min >= Min & other.Max <= Max);

        /// <summary>True if the boxes overlap or touch.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Intersects(Aabb other) => math.all(Min <= other.Max & Max >= other.Min);

        /// <summary>Smallest box containing this box and the point.</summary>
        public Aabb Encapsulate(float3 point) => new Aabb(math.min(Min, point), math.max(Max, point));

        /// <summary>Smallest box containing both boxes.</summary>
        public Aabb Encapsulate(Aabb other) => new Aabb(math.min(Min, other.Min), math.max(Max, other.Max));

        /// <summary>Box grown by <paramref name="amount"/> on every side (negative shrinks).</summary>
        public Aabb Expand(float amount) => new Aabb(Min - amount, Max + amount);

        /// <summary>Overlap of both boxes; invalid (see <see cref="IsValid"/>) when they do not overlap.</summary>
        public Aabb Intersection(Aabb other) => new Aabb(math.max(Min, other.Min), math.min(Max, other.Max));

        /// <summary>Squared distance from the point to the box (0 inside).</summary>
        public float DistanceSq(float3 point)
        {
            float3 d = math.max(Min - point, math.max(0f, point - Max));
            return math.lengthsq(d);
        }

        /// <inheritdoc/>
        public bool Equals(Aabb other) => Min.Equals(other.Min) && Max.Equals(other.Max);

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is Aabb other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => (int)math.hash(new float3x2(Min, Max));

        /// <inheritdoc/>
        public override string ToString() => $"Aabb({Min}, {Max})";
    }

    /// <summary>Axis-aligned integer box with inclusive bounds, for voxel and brick ranges. Burst compatible.</summary>
    [Serializable]
    public struct IntAabb : IEquatable<IntAabb>
    {
        /// <summary>Minimum corner (inclusive).</summary>
        public int3 Min;

        /// <summary>Maximum corner (inclusive).</summary>
        public int3 Max;

        /// <summary>Creates a box from inclusive corners.</summary>
        public IntAabb(int3 min, int3 max)
        {
            Min = min;
            Max = max;
        }

        /// <summary>An inverted box that contains nothing.</summary>
        public static IntAabb Empty => new IntAabb(new int3(int.MaxValue), new int3(int.MinValue));

        /// <summary>True if Min is not greater than Max on any axis.</summary>
        public bool IsValid => math.all(Min <= Max);

        /// <summary>Number of cells along each axis (0 when invalid).</summary>
        public int3 Size => math.select(int3.zero, Max - Min + 1, Min <= Max);

        /// <summary>Total number of cells, as a long to avoid overflow.</summary>
        public long Volume
        {
            get
            {
                int3 s = Size;
                return (long)s.x * s.y * s.z;
            }
        }

        /// <summary>True if the cell is inside.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Contains(int3 cell) => math.all(cell >= Min & cell <= Max);

        /// <summary>True if the boxes share at least one cell.</summary>
        public bool Intersects(IntAabb other) => math.all(Min <= other.Max & Max >= other.Min);

        /// <summary>Smallest box containing this box and the cell.</summary>
        public IntAabb Encapsulate(int3 cell) => new IntAabb(math.min(Min, cell), math.max(Max, cell));

        /// <summary>Smallest box containing both boxes.</summary>
        public IntAabb Encapsulate(IntAabb other) => new IntAabb(math.min(Min, other.Min), math.max(Max, other.Max));

        /// <summary>Box grown by <paramref name="amount"/> cells on every side.</summary>
        public IntAabb Expand(int amount) => new IntAabb(Min - amount, Max + amount);

        /// <summary>Overlap of both boxes; invalid when they do not overlap.</summary>
        public IntAabb Intersection(IntAabb other) => new IntAabb(math.max(Min, other.Min), math.min(Max, other.Max));

        /// <inheritdoc/>
        public bool Equals(IntAabb other) => Min.Equals(other.Min) && Max.Equals(other.Max);

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is IntAabb other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => (int)math.hash(new int3x2(Min, Max));

        /// <inheritdoc/>
        public override string ToString() => $"IntAabb({Min}, {Max})";
    }
}
