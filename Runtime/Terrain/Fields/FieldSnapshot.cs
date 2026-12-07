using System;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>
    /// Read-only view of a <see cref="TerrainField"/> for jobs: the brick table and the field's dimensions as plain
    /// native containers. Obtain it from <see cref="TerrainField.Snapshot"/>; it stays valid until the field's brick
    /// table changes (adding or removing bricks), which the job safety system enforces.
    /// </summary>
    public struct FieldSnapshot
    {
        /// <summary>Brick coordinate to index into <see cref="Records"/>.</summary>
        [ReadOnly] public NativeParallelHashMap<int3, int> Lookup;

        /// <summary>Brick table.</summary>
        [ReadOnly] public NativeArray<BrickRecord> Records;

        /// <summary>log2 of the brick edge length in voxels.</summary>
        public int BrickShift;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>Brick edge length in voxels.</summary>
        public int BrickSize => 1 << BrickShift;

        /// <summary>Brick containing a voxel.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int3 VoxelToBrick(int3 voxel) => voxel >> BrickShift;

        /// <summary>Looks up a brick record.</summary>
        /// <returns>False if the brick is absent (all air).</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetRecord(int3 brick, out BrickRecord record)
        {
            if (Lookup.TryGetValue(brick, out int index))
            {
                record = Records[index];
                return true;
            }

            record = default;
            return false;
        }

        /// <summary>Reads one voxel. Space without data reads as <see cref="FieldConstants.Air"/>.</summary>
        public Voxel GetVoxel(int3 voxel)
        {
            if (!TryGetRecord(voxel >> BrickShift, out BrickRecord record))
            {
                return FieldConstants.Air;
            }

            return ReadFromRecord(record, voxel, BrickShift);
        }

        /// <summary>Reads a voxel from a known record.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static unsafe Voxel ReadFromRecord(in BrickRecord record, int3 voxel, int brickShift)
        {
            if (record.Dense == IntPtr.Zero)
            {
                return record.Uniform;
            }

            int mask = (1 << brickShift) - 1;
            int3 l = voxel & mask;
            return ((Voxel*)record.Dense)[l.x + (l.y << brickShift) + (l.z << (2 * brickShift))];
        }
    }

    /// <summary>
    /// Samples a <see cref="FieldSnapshot"/>: point reads, trilinear distance and gradient. Caches the last brick, so
    /// spatially coherent reads mostly skip the hash lookup. A mutable struct: create one per job iteration or thread.
    /// </summary>
    /// <remarks>Positions are in voxel coordinates (world position / voxel size) unless the method name says World.
    /// Distances and gradients are in voxel units.</remarks>
    public struct FieldSampler
    {
        private FieldSnapshot _snapshot;
        private int3 _cachedBrick;
        private BrickRecord _cachedRecord;
        private bool _cachedPresent;
        private bool _hasCache;

        /// <summary>Creates a sampler for a snapshot.</summary>
        public FieldSampler(FieldSnapshot snapshot)
        {
            _snapshot = snapshot;
            _cachedBrick = default;
            _cachedRecord = default;
            _cachedPresent = false;
            _hasCache = false;
        }

        /// <summary>The sampled snapshot.</summary>
        public FieldSnapshot Snapshot => _snapshot;

        /// <summary>Reads one voxel.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Voxel GetVoxel(int3 voxel)
        {
            int3 brick = voxel >> _snapshot.BrickShift;
            if (!_hasCache || !brick.Equals(_cachedBrick))
            {
                _cachedBrick = brick;
                _cachedPresent = _snapshot.TryGetRecord(brick, out _cachedRecord);
                _hasCache = true;
            }

            return _cachedPresent ? FieldSnapshot.ReadFromRecord(_cachedRecord, voxel, _snapshot.BrickShift) : FieldConstants.Air;
        }

        /// <summary>Signed distance of one voxel, in voxels.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Distance(int3 voxel) => GetVoxel(voxel).DistanceVoxels;

        /// <summary>Trilinearly interpolated signed distance at a voxel-space position, in voxels.</summary>
        public float Sample(float3 position)
        {
            float3 cell = math.floor(position);
            float3 f = position - cell;
            int3 c = (int3)cell;
            float d000 = Distance(c);
            float d100 = Distance(c + new int3(1, 0, 0));
            float d010 = Distance(c + new int3(0, 1, 0));
            float d110 = Distance(c + new int3(1, 1, 0));
            float d001 = Distance(c + new int3(0, 0, 1));
            float d101 = Distance(c + new int3(1, 0, 1));
            float d011 = Distance(c + new int3(0, 1, 1));
            float d111 = Distance(c + new int3(1, 1, 1));
            float x00 = math.lerp(d000, d100, f.x);
            float x10 = math.lerp(d010, d110, f.x);
            float x01 = math.lerp(d001, d101, f.x);
            float x11 = math.lerp(d011, d111, f.x);
            return math.lerp(math.lerp(x00, x10, f.y), math.lerp(x01, x11, f.y), f.z);
        }

        /// <summary>
        /// Gradient of the distance at a voxel-space position by central differences of <see cref="Sample"/> one voxel
        /// apart. Points away from solid; its length is about 1 near the surface.
        /// </summary>
        public float3 SampleGradient(float3 position)
        {
            return new float3(
                Sample(position + new float3(1f, 0f, 0f)) - Sample(position - new float3(1f, 0f, 0f)),
                Sample(position + new float3(0f, 1f, 0f)) - Sample(position - new float3(0f, 1f, 0f)),
                Sample(position + new float3(0f, 0f, 1f)) - Sample(position - new float3(0f, 0f, 1f))) * 0.5f;
        }

        /// <summary>Signed distance in metres at a world position.</summary>
        public float SampleWorld(float3 world) => Sample(world / _snapshot.VoxelSize) * _snapshot.VoxelSize;

        /// <summary>Unit surface normal (pointing out of the solid) at a world position; zero where the field is flat.</summary>
        public float3 SampleNormalWorld(float3 world) => math.normalizesafe(SampleGradient(world / _snapshot.VoxelSize));
    }
}
