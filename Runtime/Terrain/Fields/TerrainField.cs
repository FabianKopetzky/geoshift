using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>
    /// Sparse signed distance field of the terrain (TR-01): a hash map from brick coordinate to a brick that is either
    /// uniform (one voxel value) or dense (BrickSize³ voxels in one native block). Space without bricks is air, so
    /// writing anywhere simply creates data and the world has no bounds (WA-03).
    /// </summary>
    /// <remarks>
    /// <para>Main-thread facade. Jobs read through <see cref="Snapshot"/>. Single-voxel writes expand uniform bricks
    /// on demand; <see cref="CommitEdits"/> collapses bricks that became uniform and flushes the
    /// <see cref="Dirty"/> tracker.</para>
    /// <para>Dense blocks are allocated through the owner's <see cref="NativeScope"/> and recycled through a small
    /// free list.</para>
    /// </remarks>
    public sealed unsafe class TerrainField : IDisposable
    {
        private const string DenseTag = "Field.DenseBrick";
        private const int MaxPooledBlocks = 256;

        private readonly NativeScope _scope;
        private NativeParallelHashMap<int3, int> _lookup;
        private NativeList<BrickRecord> _records;
        private NativeParallelHashSet<int3> _collapseCandidates;
        private readonly Stack<IntPtr> _freeBlocks = new Stack<IntPtr>();
        private readonly IntPtr _containerToken;
        private int _denseCount;
        private IntAabb _denseBounds = IntAabb.Empty;
        private bool _boundsDirty;
        private bool _disposed;

        /// <summary>Creates an empty field.</summary>
        /// <param name="scope">Native memory owner used for dense bricks.</param>
        /// <param name="voxelSize">Voxel edge length in metres.</param>
        /// <param name="brickShift">log2 of the brick edge length (3 to 5). Defaults to <see cref="FieldConstants.BrickShift"/>;
        /// other values exist for benchmarks and tests.</param>
        /// <param name="initialCapacity">Expected number of bricks.</param>
        public TerrainField(NativeScope scope, float voxelSize = 2f, int brickShift = FieldConstants.BrickShift, int initialCapacity = 1024)
        {
            if (brickShift < 3 || brickShift > 5)
            {
                throw new ArgumentOutOfRangeException(nameof(brickShift), "Brick size must be 8, 16 or 32 voxels.");
            }

            if (!(voxelSize > 0f))
            {
                throw new ArgumentOutOfRangeException(nameof(voxelSize));
            }

            _scope = scope ?? throw new ArgumentNullException(nameof(scope));
            VoxelSize = voxelSize;
            BrickShift = brickShift;
            _lookup = new NativeParallelHashMap<int3, int>(initialCapacity, Allocator.Persistent);
            _records = new NativeList<BrickRecord>(initialCapacity, Allocator.Persistent);
            _collapseCandidates = new NativeParallelHashSet<int3>(64, Allocator.Persistent);
            Dirty = new DirtyTracker();
            _containerToken = _scope.TrackContainer("Field.Tables", 0);
        }

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize { get; }

        /// <summary>log2 of the brick edge length.</summary>
        public int BrickShift { get; }

        /// <summary>Brick edge length in voxels.</summary>
        public int BrickSize => 1 << BrickShift;

        /// <summary>Voxels per brick.</summary>
        public int BrickVolume => 1 << (3 * BrickShift);

        /// <summary>Bytes of one dense brick.</summary>
        public int DenseBrickBytes => BrickVolume * sizeof(Voxel);

        /// <summary>Changed-brick tracker. Edits mark bricks here; consumers create channels.</summary>
        public DirtyTracker Dirty { get; }

        /// <summary>Number of stored bricks (uniform and dense).</summary>
        public int BrickCount => _records.Length;

        /// <summary>Number of dense bricks.</summary>
        public int DenseBrickCount => _denseCount;

        /// <summary>Number of uniform bricks.</summary>
        public int UniformBrickCount => _records.Length - _denseCount;

        /// <summary>Read-only view for jobs. Valid until bricks are added or removed.</summary>
        public FieldSnapshot Snapshot => new FieldSnapshot
        {
            Lookup = _lookup,
            Records = _records.AsArray(),
            BrickShift = BrickShift,
            VoxelSize = VoxelSize,
        };

        /// <summary>Inclusive brick range covering all dense (surface-carrying) bricks; invalid when there are none.</summary>
        public IntAabb DenseBrickBounds
        {
            get
            {
                if (_boundsDirty)
                {
                    RecomputeBounds();
                }

                return _denseBounds;
            }
        }

        /// <summary>World-space bounds of all dense bricks (the authored extent, WA-03); invalid when empty.</summary>
        public Aabb WorldBounds
        {
            get
            {
                IntAabb b = DenseBrickBounds;
                if (!b.IsValid)
                {
                    return Aabb.Empty;
                }

                float brickWorld = BrickSize * VoxelSize;
                return new Aabb((float3)b.Min * brickWorld, (float3)(b.Max + 1) * brickWorld);
            }
        }

        /// <summary>Storage state of a brick.</summary>
        public BrickState GetBrickState(int3 brick)
        {
            return _lookup.TryGetValue(brick, out int index) ? _records[index].State : BrickState.Absent;
        }

        /// <summary>Reads one voxel.</summary>
        public Voxel GetVoxel(int3 voxel) => Snapshot.GetVoxel(voxel);

        /// <summary>
        /// Writes one voxel, creating or expanding its brick as needed, and marks the brick dirty.
        /// For bulk edits use jobs (T-09) or <see cref="WriteBrick"/>.
        /// </summary>
        public void SetVoxel(int3 voxel, Voxel value)
        {
            int3 brick = voxel >> BrickShift;
            int mask = BrickSize - 1;
            int3 l = voxel & mask;
            int index = l.x + (l.y << BrickShift) + (l.z << (2 * BrickShift));

            if (_lookup.TryGetValue(brick, out int recordIndex))
            {
                BrickRecord record = _records[recordIndex];
                if (record.Dense == IntPtr.Zero)
                {
                    if (record.Uniform.Equals(value))
                    {
                        return;
                    }

                    record.Dense = AllocateDense(record.Uniform);
                    _records[recordIndex] = record;
                    _denseCount++;
                    _boundsDirty = true;
                }

                ((Voxel*)record.Dense)[index] = value;
            }
            else
            {
                if (value.Equals(FieldConstants.Air))
                {
                    return;
                }

                IntPtr dense = AllocateDense(FieldConstants.Air);
                ((Voxel*)dense)[index] = value;
                AddRecord(new BrickRecord { Coord = brick, Uniform = FieldConstants.Air, Dense = dense });
            }

            _collapseCandidates.Add(brick);
            Dirty.MarkDirty(brick);
        }

        /// <summary>Sets every voxel of a brick to one value. Air removes the brick.</summary>
        public void SetBrickUniform(int3 brick, Voxel value)
        {
            if (value.Equals(FieldConstants.Air))
            {
                RemoveBrick(brick);
                return;
            }

            if (_lookup.TryGetValue(brick, out int index))
            {
                BrickRecord record = _records[index];
                if (record.Dense == IntPtr.Zero && record.Uniform.Equals(value))
                {
                    return;
                }

                ReleaseDense(ref record);
                record.Uniform = value;
                _records[index] = record;
            }
            else
            {
                AddRecord(new BrickRecord { Coord = brick, Uniform = value });
            }

            Dirty.MarkDirty(brick);
        }

        /// <summary>Copies a whole brick into <paramref name="destination"/> starting at <paramref name="offset"/> (BrickVolume voxels).</summary>
        public void ReadBrick(int3 brick, NativeArray<Voxel> destination, int offset = 0)
        {
            CheckRange(destination.Length, offset);
            var dst = (Voxel*)destination.GetUnsafePtr() + offset;
            if (!_lookup.TryGetValue(brick, out int index))
            {
                FieldBurst.Fill(dst, BrickVolume, FieldConstants.Air);
                return;
            }

            BrickRecord record = _records[index];
            if (record.Dense == IntPtr.Zero)
            {
                FieldBurst.Fill(dst, BrickVolume, record.Uniform);
            }
            else
            {
                UnsafeUtility.MemCpy(dst, (void*)record.Dense, DenseBrickBytes);
            }
        }

        /// <summary>
        /// Replaces a whole brick with BrickVolume voxels from <paramref name="source"/>. Uniform content is stored
        /// as a uniform brick (or removed if it is air), so the result is always collapsed.
        /// </summary>
        public void WriteBrick(int3 brick, NativeArray<Voxel> source, int offset = 0)
        {
            CheckRange(source.Length, offset);
            var src = (Voxel*)source.GetUnsafeReadOnlyPtr() + offset;
            if (FieldBurst.IsUniform(src, BrickVolume) != 0)
            {
                SetBrickUniform(brick, src[0]);
                return;
            }

            WriteDenseUnchecked(brick, src);
        }

        /// <summary>Writes dense content without the uniform check. The caller guarantees the content is not uniform.</summary>
        internal void WriteDenseUnchecked(int3 brick, Voxel* source)
        {
            if (_lookup.TryGetValue(brick, out int index))
            {
                BrickRecord record = _records[index];
                if (record.Dense == IntPtr.Zero)
                {
                    record.Dense = AllocateDenseUninitialized();
                    _records[index] = record;
                    _denseCount++;
                    _boundsDirty = true;
                }

                UnsafeUtility.MemCpy((void*)record.Dense, source, DenseBrickBytes);
            }
            else
            {
                IntPtr dense = AllocateDenseUninitialized();
                UnsafeUtility.MemCpy((void*)dense, source, DenseBrickBytes);
                AddRecord(new BrickRecord { Coord = brick, Uniform = FieldConstants.Air, Dense = dense });
            }

            Dirty.MarkDirty(brick);
        }

        /// <summary>Removes a brick (its space becomes air).</summary>
        public void RemoveBrick(int3 brick)
        {
            if (!_lookup.TryGetValue(brick, out int index))
            {
                return;
            }

            BrickRecord record = _records[index];
            ReleaseDense(ref record);
            int last = _records.Length - 1;
            if (index != last)
            {
                BrickRecord moved = _records[last];
                _records[index] = moved;
                _lookup[moved.Coord] = index;
            }

            _records.RemoveAt(last);
            _lookup.Remove(brick);
            _collapseCandidates.Remove(brick);
            Dirty.MarkDirty(brick);
        }

        /// <summary>Converts dense bricks written since the last call whose voxels are all equal into uniform bricks.</summary>
        /// <returns>Number of bricks collapsed.</returns>
        public int CollapseUniformBricks()
        {
            int collapsed = 0;
            foreach (int3 brick in _collapseCandidates)
            {
                if (!_lookup.TryGetValue(brick, out int index))
                {
                    continue;
                }

                BrickRecord record = _records[index];
                if (record.Dense == IntPtr.Zero || FieldBurst.IsUniform((Voxel*)record.Dense, BrickVolume) == 0)
                {
                    continue;
                }

                Voxel value = *(Voxel*)record.Dense;
                // Deferred: removing while iterating the set is not allowed, and SetBrickUniform may remove.
                _pendingUniform.Add((brick, value));
                collapsed++;
            }

            _collapseCandidates.Clear();
            foreach ((int3 brick, Voxel value) in _pendingUniform)
            {
                SetBrickUniform(brick, value);
            }

            _pendingUniform.Clear();
            return collapsed;
        }

        private readonly List<(int3, Voxel)> _pendingUniform = new List<(int3, Voxel)>();

        /// <summary>Finishes a batch of edits: collapses uniform bricks and flushes the dirty tracker.</summary>
        public void CommitEdits()
        {
            CollapseUniformBricks();
            Dirty.Flush();
        }

        /// <summary>Appends all stored brick coordinates to <paramref name="output"/> in table order.</summary>
        public void GetBrickCoords(NativeList<int3> output)
        {
            for (int i = 0; i < _records.Length; i++)
            {
                output.Add(_records[i].Coord);
            }
        }

        /// <summary>
        /// Order-independent 64-bit hash of the field content (brick coordinates, states and voxels). Two fields with
        /// the same content hash equal regardless of edit order, provided both were committed (<see cref="CommitEdits"/>).
        /// </summary>
        public ulong ComputeContentHash()
        {
            if (_records.Length == 0)
            {
                return 0UL;
            }

            var hashes = new NativeArray<ulong>(_records.Length, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            try
            {
                new BrickHashJob { Records = _records.AsArray(), Hashes = hashes, DenseBytes = DenseBrickBytes }
                    .Schedule(_records.Length, 16).Complete();
                ulong sum = 0UL;
                for (int i = 0; i < hashes.Length; i++)
                {
                    sum += hashes[i];
                }

                return sum;
            }
            finally
            {
                hashes.Dispose();
            }
        }

        /// <summary>Estimated native memory used by this field: dense blocks (including pooled ones) and tables.</summary>
        public long EstimateMemoryBytes()
        {
            long tables = (long)_lookup.Capacity * (sizeof(int3) + sizeof(int) + sizeof(int) + 2 * sizeof(int))
                          + (long)_records.Capacity * sizeof(BrickRecord);
            _scope.UpdateContainer(_containerToken, tables);
            return tables + (long)(_denseCount + _freeBlocks.Count) * DenseBrickBytes;
        }

        /// <summary>Removes all bricks.</summary>
        public void Clear()
        {
            for (int i = 0; i < _records.Length; i++)
            {
                BrickRecord record = _records[i];
                Dirty.MarkDirty(record.Coord);
                ReleaseDense(ref record);
            }

            _records.Clear();
            _lookup.Clear();
            _collapseCandidates.Clear();
            _boundsDirty = true;
        }

        /// <summary>Frees all native memory. The field cannot be used afterwards.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            for (int i = 0; i < _records.Length; i++)
            {
                if (_records[i].Dense != IntPtr.Zero)
                {
                    _scope.Free((void*)_records[i].Dense);
                }
            }

            while (_freeBlocks.Count > 0)
            {
                _scope.Free((void*)_freeBlocks.Pop());
            }

            _scope.UntrackContainer(_containerToken);
            _lookup.Dispose();
            _records.Dispose();
            _collapseCandidates.Dispose();
            Dirty.Dispose();
        }

        private void AddRecord(BrickRecord record)
        {
            _lookup.Add(record.Coord, _records.Length);
            _records.Add(record);
            if (record.Dense != IntPtr.Zero)
            {
                _denseCount++;
                _boundsDirty = true;
            }
        }

        private IntPtr AllocateDenseUninitialized()
        {
            return _freeBlocks.Count > 0
                ? _freeBlocks.Pop()
                : (IntPtr)_scope.Malloc(DenseBrickBytes, 16, Allocator.Persistent, DenseTag);
        }

        private IntPtr AllocateDense(Voxel fill)
        {
            IntPtr block = AllocateDenseUninitialized();
            FieldBurst.Fill((Voxel*)block, BrickVolume, fill);
            return block;
        }

        private void ReleaseDense(ref BrickRecord record)
        {
            if (record.Dense == IntPtr.Zero)
            {
                return;
            }

            if (_freeBlocks.Count < MaxPooledBlocks)
            {
                _freeBlocks.Push(record.Dense);
            }
            else
            {
                _scope.Free((void*)record.Dense);
            }

            record.Dense = IntPtr.Zero;
            _denseCount--;
            _boundsDirty = true;
        }

        private void RecomputeBounds()
        {
            IntAabb bounds = IntAabb.Empty;
            for (int i = 0; i < _records.Length; i++)
            {
                if (_records[i].Dense != IntPtr.Zero)
                {
                    bounds = bounds.Encapsulate(_records[i].Coord);
                }
            }

            _denseBounds = bounds;
            _boundsDirty = false;
        }

        private void CheckRange(int length, int offset)
        {
            if (offset < 0 || offset + BrickVolume > length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset), "The array must hold BrickVolume voxels from the offset.");
            }
        }

        [BurstCompile]
        private struct BrickHashJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<BrickRecord> Records;
            [WriteOnly] public NativeArray<ulong> Hashes;
            public int DenseBytes;

            public void Execute(int index)
            {
                BrickRecord r = Records[index];
                uint2 h = r.Dense == IntPtr.Zero
                    ? xxHash3.Hash64(&r.Uniform, sizeof(Voxel), 0x55)
                    : xxHash3.Hash64((void*)r.Dense, DenseBytes, 0xDD);
                uint coordHash = Hash.Hash32(r.Coord, h.x);
                ulong combined = ((ulong)h.y << 32 | coordHash) ^ ((ulong)coordHash << 17);
                Hashes[index] = SplitMix(combined);
            }

            private static ulong SplitMix(ulong z)
            {
                z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
                z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
                return z ^ (z >> 31);
            }
        }
    }

    /// <summary>Burst-compiled helpers for bulk voxel work called from managed code.</summary>
    [BurstCompile]
    internal static unsafe class FieldBurst
    {
        /// <summary>Returns 1 if all <paramref name="count"/> voxels equal the first one.</summary>
        [BurstCompile]
        public static int IsUniform(Voxel* voxels, int count)
        {
            ulong first = voxels[0].Packed;
            for (int i = 1; i < count; i++)
            {
                if (voxels[i].Packed != first)
                {
                    return 0;
                }
            }

            return 1;
        }

        /// <summary>Sets <paramref name="count"/> voxels to <paramref name="value"/>.</summary>
        [BurstCompile]
        public static void Fill(Voxel* voxels, int count, in Voxel value)
        {
            for (int i = 0; i < count; i++)
            {
                voxels[i] = value;
            }
        }
    }
}
