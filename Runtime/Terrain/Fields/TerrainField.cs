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
    /// Sparse signed distance field of the terrain (TR-01): a hash map from brick coordinate to a brick whose distance
    /// and material channels are each either uniform or stored per voxel. Space without bricks has a default value:
    /// air, or solid ground below an optional ground level (DECISIONS.md T02-4). Writing anywhere simply creates data.
    /// </summary>
    /// <remarks>
    /// <para>Main-thread facade. Jobs read through <see cref="Snapshot"/>. Single-voxel writes expand uniform channels
    /// on demand; <see cref="CommitEdits"/> collapses channels that became uniform, removes bricks equal to the default
    /// and flushes the <see cref="Dirty"/> tracker.</para>
    /// <para>Storage (DECISIONS.md T02-3): distances as 16-bit values per voxel; materials as one value, a 16-entry
    /// palette with 4-bit indices, or raw 32-bit values. Blocks are allocated through the owner's
    /// <see cref="NativeScope"/> and recycled through small free lists.</para>
    /// </remarks>
    public sealed unsafe class TerrainField : IDisposable
    {
        private const string DistanceTag = "Field.Distances";
        private const string PaletteTag = "Field.MaterialPalette";
        private const string RawTag = "Field.MaterialRaw";
        private const int MaxPooledBlocks = 256;

        private readonly NativeScope _scope;
        private NativeParallelHashMap<int3, int> _lookup;
        private NativeList<BrickRecord> _records;
        private NativeParallelHashSet<int3> _collapseCandidates;
        private readonly Stack<IntPtr> _freeDistances = new Stack<IntPtr>();
        private readonly Stack<IntPtr> _freePalettes = new Stack<IntPtr>();
        private readonly Stack<IntPtr> _freeRaw = new Stack<IntPtr>();
        private readonly List<int3> _pendingRemoval = new List<int3>();
        private readonly IntPtr _containerToken;
        private int _denseCount;
        private int _distanceBlocks;
        private int _paletteBlocks;
        private int _rawBlocks;
        private IntAabb _denseBounds = IntAabb.Empty;
        private bool _boundsDirty;
        private bool _disposed;

        /// <summary>Creates an empty field.</summary>
        /// <param name="scope">Native memory owner used for brick data.</param>
        /// <param name="voxelSize">Voxel edge length in metres (target 1 m, DECISIONS.md P-3).</param>
        /// <param name="brickShift">log2 of the brick edge length (3 to 5). Defaults to <see cref="FieldConstants.BrickShift"/>;
        /// other values exist for benchmarks and tests.</param>
        /// <param name="initialCapacity">Expected number of bricks.</param>
        /// <param name="groundBrickY">Absent bricks with a smaller Y coordinate are solid ground;
        /// <see cref="FieldConstants.NoGround"/> (default) makes all absent space air.</param>
        /// <param name="groundMaterial">Material of the implicit ground.</param>
        public TerrainField(NativeScope scope, float voxelSize = 1f, int brickShift = FieldConstants.BrickShift, int initialCapacity = 1024,
            int groundBrickY = FieldConstants.NoGround, byte groundMaterial = FieldConstants.DefaultMaterial)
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
            GroundBrickY = groundBrickY;
            GroundValue = FieldConstants.Solid(groundMaterial);
            _lookup = new NativeParallelHashMap<int3, int>(initialCapacity, Allocator.Persistent);
            _records = new NativeList<BrickRecord>(initialCapacity, Allocator.Persistent);
            _collapseCandidates = new NativeParallelHashSet<int3>(64, Allocator.Persistent);
            Dirty = new DirtyTracker();
            _containerToken = _scope.TrackContainer("Field.Tables", 0);
        }

        /// <summary>
        /// Regions that no op may change (T-39). Set by the owner of the field (the authoring context); every runner that writes
        /// bricks tests it in its jobs, so no tool can bypass it. Null means no protection.
        /// </summary>
        public ProtectionList Protection { get; set; }

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize { get; }

        /// <summary>log2 of the brick edge length.</summary>
        public int BrickShift { get; }

        /// <summary>Brick edge length in voxels.</summary>
        public int BrickSize => 1 << BrickShift;

        /// <summary>Voxels per brick.</summary>
        public int BrickVolume => 1 << (3 * BrickShift);

        /// <summary>Bytes of one brick decoded into a <see cref="Voxel"/> array (staging buffers, <see cref="ReadBrick"/>).</summary>
        public int DecodedBrickBytes => BrickVolume * sizeof(Voxel);

        /// <summary>Bytes of a per-voxel distance block.</summary>
        public int DistanceBlockBytes => BrickVolume * sizeof(short);

        /// <summary>Bytes of a palette-encoded material block.</summary>
        public int PaletteBlockBytes => FieldConstants.PaletteHeaderBytes + BrickVolume / 2;

        /// <summary>Bytes of a raw material block.</summary>
        public int RawBlockBytes => BrickVolume * sizeof(uint);

        /// <summary>Absent bricks with a smaller Y coordinate are <see cref="GroundValue"/>; <see cref="FieldConstants.NoGround"/> if there is no ground.</summary>
        public int GroundBrickY { get; }

        /// <summary>Value of absent bricks below the ground level.</summary>
        public Voxel GroundValue { get; }

        /// <summary>Changed-brick tracker. Edits mark bricks here; consumers create channels.</summary>
        public DirtyTracker Dirty { get; }

        /// <summary>Number of stored bricks (uniform and dense).</summary>
        public int BrickCount => _records.Length;

        /// <summary>Number of bricks with at least one per-voxel channel.</summary>
        public int DenseBrickCount => _denseCount;

        /// <summary>Number of uniform bricks.</summary>
        public int UniformBrickCount => _records.Length - _denseCount;

        /// <summary>Number of per-voxel distance blocks in use.</summary>
        public int DistanceBlockCount => _distanceBlocks;

        /// <summary>Number of palette-encoded material blocks in use.</summary>
        public int PaletteBlockCount => _paletteBlocks;

        /// <summary>Number of raw material blocks in use.</summary>
        public int RawBlockCount => _rawBlocks;

        /// <summary>Bytes of all per-voxel blocks in use (excluding pooled ones and tables).</summary>
        public long DenseDataBytes => (long)_distanceBlocks * DistanceBlockBytes + (long)_paletteBlocks * PaletteBlockBytes + (long)_rawBlocks * RawBlockBytes;

        /// <summary>Read-only view for jobs. Valid until bricks are added or removed.</summary>
        public FieldSnapshot Snapshot => new FieldSnapshot
        {
            Lookup = _lookup,
            Records = _records.AsArray(),
            BrickShift = BrickShift,
            VoxelSize = VoxelSize,
            GroundBrickY = GroundBrickY,
            GroundValue = GroundValue,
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

        /// <summary>World-space bounds of all dense bricks; invalid when empty.</summary>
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

        /// <summary>
        /// Called with a brick range (inclusive) before an operation reads it, while the field is still being loaded
        /// lazily (T-43, NF-P06: the editor opens a world before every tile is in memory). The owner loads the tiles of
        /// the range at once. Null when the field is complete.
        /// </summary>
        public Action<int3, int3> ResidencyCallback { get; set; }

        /// <summary>Makes sure the bricks of a range (inclusive) are loaded before they are read (see <see cref="ResidencyCallback"/>).</summary>
        public void EnsureResident(int3 minBrick, int3 maxBrick) => ResidencyCallback?.Invoke(minBrick, maxBrick);

        /// <summary>Makes sure the bricks around a voxel range (inclusive) are loaded.</summary>
        public void EnsureResidentVoxels(int3 minVoxel, int3 maxVoxel)
        {
            if (ResidencyCallback != null)
            {
                ResidencyCallback(minVoxel >> BrickShift, maxVoxel >> BrickShift);
            }
        }

        /// <summary>Makes sure the bricks around a world-space box (plus <paramref name="margin"/> metres) are loaded.</summary>
        public void EnsureResidentWorld(float3 min, float3 max, float margin = 0f)
        {
            if (ResidencyCallback != null)
            {
                EnsureResidentVoxels((int3)math.floor((min - margin) / VoxelSize) - 1, (int3)math.ceil((max + margin) / VoxelSize) + 1);
            }
        }

        /// <summary>
        /// Makes sure the bricks along a ray are loaded: the columns it crosses, stepped one brick at a time (raycasts read
        /// the field in a job, so they cannot load on the way).
        /// </summary>
        public void EnsureResidentAlong(float3 origin, float3 direction, float maxDistance)
        {
            if (ResidencyCallback == null || !math.all(math.isfinite(origin)) || !math.all(math.isfinite(direction)))
            {
                return;
            }

            float3 dir = math.normalizesafe(direction);
            float step = BrickSize * VoxelSize * 0.5f;
            float length = math.min(maxDistance, 1e6f);
            int3 last = new int3(int.MinValue);
            for (float t = 0f; ; t = math.min(t + step, length))
            {
                var brick = (int3)math.floor((origin + dir * t) / VoxelSize) >> BrickShift;
                if (!brick.xz.Equals(last.xz))
                {
                    ResidencyCallback(new int3(brick.x, 0, brick.z), new int3(brick.x, 0, brick.z));
                    last = brick;
                }

                if (t >= length || ResidencyCallback == null)
                {
                    break;
                }
            }
        }

        /// <summary>Makes sure the whole field is loaded (whole-world consumers: bake, save, resample, validation).</summary>
        public void EnsureAllResident() => ResidencyCallback?.Invoke(new int3(int.MinValue), new int3(int.MaxValue));

        /// <summary>Value of every voxel of an absent brick: ground below the ground level, otherwise air.</summary>
        public Voxel DefaultValue(int3 brick) => brick.y < GroundBrickY ? GroundValue : FieldConstants.Air;

        /// <summary>Storage state of a brick.</summary>
        public BrickState GetBrickState(int3 brick)
        {
            return _lookup.TryGetValue(brick, out int index) ? _records[index].State : BrickState.Absent;
        }

        /// <summary>Material encoding of a stored brick; <see cref="MaterialEncoding.Uniform"/> for absent bricks.</summary>
        public MaterialEncoding GetMaterialEncoding(int3 brick)
        {
            return _lookup.TryGetValue(brick, out int index) ? _records[index].Encoding : MaterialEncoding.Uniform;
        }

        /// <summary>Reads one voxel.</summary>
        public Voxel GetVoxel(int3 voxel)
        {
            if (ResidencyCallback != null)
            {
                int3 brick = voxel >> BrickShift;
                ResidencyCallback(brick, brick);
            }

            return Snapshot.GetVoxel(voxel);
        }

        /// <summary>
        /// Writes one voxel, creating or expanding its brick as needed, and marks the brick dirty.
        /// For bulk edits use jobs (T-09) or <see cref="WriteBrick(int3, NativeArray{Voxel}, int)"/>.
        /// </summary>
        public void SetVoxel(int3 voxel, Voxel value)
        {
            int3 brick = voxel >> BrickShift;
            int mask = BrickSize - 1;
            int3 l = voxel & mask;
            int index = l.x + (l.y << BrickShift) + (l.z << (2 * BrickShift));

            bool exists = _lookup.TryGetValue(brick, out int recordIndex);
            BrickRecord record;
            if (exists)
            {
                record = _records[recordIndex];
                if (FieldSnapshot.ReadIndex(record, index).Equals(value))
                {
                    return;
                }
            }
            else
            {
                Voxel fill = DefaultValue(brick);
                if (fill.Equals(value))
                {
                    return;
                }

                record = new BrickRecord { Coord = brick, Uniform = fill };
            }

            if (record.Distances == IntPtr.Zero && record.Uniform.Distance != value.Distance)
            {
                record.Distances = AllocateDistances();
                FieldBurst.FillShort((short*)record.Distances, BrickVolume, record.Uniform.Distance);
            }

            if (record.Distances != IntPtr.Zero)
            {
                ((short*)record.Distances)[index] = value.Distance;
            }

            WriteMaterial(ref record, index, value.MaterialBits);

            if (exists)
            {
                Store(recordIndex, record);
            }
            else
            {
                AddRecord(record);
            }

            _collapseCandidates.Add(brick);
            Dirty.MarkDirty(brick);
        }

        /// <summary>Sets every voxel of a brick to one value. The brick's default value removes the brick.</summary>
        public void SetBrickUniform(int3 brick, Voxel value)
        {
            if (value.Equals(DefaultValue(brick)))
            {
                RemoveBrick(brick);
                return;
            }

            if (_lookup.TryGetValue(brick, out int index))
            {
                BrickRecord record = _records[index];
                if (record.State == BrickState.Uniform && record.Uniform.Equals(value))
                {
                    return;
                }

                ReleaseBlocks(ref record);
                record.Uniform = value;
                Store(index, record);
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
                FieldBurst.Fill(dst, BrickVolume, DefaultValue(brick));
                return;
            }

            BrickRecord record = _records[index];
            FieldBurst.Decode(&record, dst, BrickVolume);
        }

        /// <summary>
        /// Replaces a whole brick with BrickVolume voxels from <paramref name="source"/>. Each channel is stored in its
        /// most compact form and content equal to the default value removes the brick, so the result is always collapsed.
        /// </summary>
        public void WriteBrick(int3 brick, NativeArray<Voxel> source, int offset = 0)
        {
            CheckRange(source.Length, offset);
            WriteBrick(brick, (Voxel*)source.GetUnsafeReadOnlyPtr() + offset);
        }

        /// <summary>Pointer form of <see cref="WriteBrick(int3, NativeArray{Voxel}, int)"/>: BrickVolume voxels at <paramref name="source"/>.</summary>
        internal void WriteBrick(int3 brick, Voxel* source)
        {
            int volume = BrickVolume;
            short distance = source[0].Distance;
            bool distanceUniform = FieldBurst.IsDistanceUniform(source, volume) != 0;
            uint* palette = stackalloc uint[FieldConstants.PaletteCapacity];
            int paletteCount = FieldBurst.CollectPalette(source, volume, palette);
            if (distanceUniform && paletteCount == 1)
            {
                SetBrickUniform(brick, Voxel.FromBits(distance, palette[0]));
                return;
            }

            bool exists = _lookup.TryGetValue(brick, out int index);
            BrickRecord record = exists ? _records[index] : new BrickRecord { Coord = brick };
            ReleaseBlocks(ref record);

            if (!distanceUniform)
            {
                record.Distances = AllocateDistances();
                FieldBurst.ExtractDistances(source, (short*)record.Distances, volume);
            }

            if (paletteCount > FieldConstants.PaletteCapacity)
            {
                record.Materials = AllocateRaw();
                record.Encoding = MaterialEncoding.Raw;
                FieldBurst.ExtractMaterials(source, (uint*)record.Materials, volume);
            }
            else if (paletteCount > 1)
            {
                record.Materials = AllocatePalette();
                record.Encoding = MaterialEncoding.Palette;
                record.PaletteCount = (byte)paletteCount;
                FieldBurst.EncodePalette(source, volume, palette, paletteCount, (byte*)record.Materials);
            }

            record.Uniform = Voxel.FromBits(distance, palette[0]);
            if (exists)
            {
                Store(index, record);
            }
            else
            {
                AddRecord(record);
            }

            _collapseCandidates.Remove(brick);
            Dirty.MarkDirty(brick);
        }

        /// <summary>
        /// Stores a brick from its encoded channels as they are (loading, <see cref="FieldTileSerializer"/>). Null
        /// pointers mean a uniform channel; <paramref name="materials"/> must match <paramref name="encoding"/>.
        /// A brick equal to its default value is removed.
        /// </summary>
        internal void WriteEncodedBrick(int3 brick, Voxel uniform, short* distances, MaterialEncoding encoding, int paletteCount, byte* materials)
        {
            if (distances == null && encoding == MaterialEncoding.Uniform)
            {
                SetBrickUniform(brick, uniform);
                return;
            }

            bool exists = _lookup.TryGetValue(brick, out int index);
            BrickRecord record = exists ? _records[index] : new BrickRecord { Coord = brick };
            ReleaseBlocks(ref record);
            record.Uniform = uniform;
            if (distances != null)
            {
                record.Distances = AllocateDistances();
                UnsafeUtility.MemCpy((void*)record.Distances, distances, DistanceBlockBytes);
            }

            if (encoding == MaterialEncoding.Palette)
            {
                record.Materials = AllocatePalette();
                record.PaletteCount = (byte)paletteCount;
                UnsafeUtility.MemCpy((void*)record.Materials, materials, PaletteBlockBytes);
            }
            else if (encoding == MaterialEncoding.Raw)
            {
                record.Materials = AllocateRaw();
                UnsafeUtility.MemCpy((void*)record.Materials, materials, RawBlockBytes);
            }

            record.Encoding = encoding;
            if (exists)
            {
                Store(index, record);
            }
            else
            {
                AddRecord(record);
            }

            Dirty.MarkDirty(brick);
        }

        /// <summary>Removes a brick (its space takes the default value).</summary>
        public void RemoveBrick(int3 brick)
        {
            if (!_lookup.TryGetValue(brick, out int index))
            {
                return;
            }

            BrickRecord record = _records[index];
            if (record.State == BrickState.Dense)
            {
                _denseCount--;
                _boundsDirty = true;
            }

            ReleaseBlocks(ref record);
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

        /// <summary>
        /// Re-encodes bricks written by <see cref="SetVoxel"/> since the last call: channels whose values are all equal
        /// become uniform, palettes are compacted, raw materials with few values become palettes, and bricks equal to
        /// their default value are removed.
        /// </summary>
        /// <returns>Number of bricks that became uniform or absent.</returns>
        public int CollapseUniformBricks()
        {
            int collapsed = 0;
            int volume = BrickVolume;
            uint* palette = stackalloc uint[FieldConstants.PaletteCapacity];
            foreach (int3 brick in _collapseCandidates)
            {
                if (!_lookup.TryGetValue(brick, out int index))
                {
                    continue;
                }

                BrickRecord record = _records[index];
                if (record.State == BrickState.Uniform)
                {
                    continue;
                }

                if (record.Distances != IntPtr.Zero && FieldBurst.IsUniformShort((short*)record.Distances, volume) != 0)
                {
                    record.Uniform.Distance = *(short*)record.Distances;
                    ReleaseDistances(ref record);
                }

                if (record.Encoding == MaterialEncoding.Palette)
                {
                    record.PaletteCount = (byte)FieldBurst.CompactPalette((byte*)record.Materials, record.PaletteCount, volume);
                    if (record.PaletteCount == 1)
                    {
                        SetUniformMaterial(ref record, *(uint*)record.Materials);
                    }
                }
                else if (record.Encoding == MaterialEncoding.Raw)
                {
                    int count = FieldBurst.CollectPaletteRaw((uint*)record.Materials, volume, palette);
                    if (count == 1)
                    {
                        SetUniformMaterial(ref record, palette[0]);
                    }
                    else if (count <= FieldConstants.PaletteCapacity)
                    {
                        IntPtr block = AllocatePalette();
                        FieldBurst.EncodePaletteFromRaw((uint*)record.Materials, volume, palette, count, (byte*)block);
                        ReleaseMaterials(ref record);
                        record.Materials = block;
                        record.Encoding = MaterialEncoding.Palette;
                        record.PaletteCount = (byte)count;
                    }
                }

                Store(index, record);
                if (record.State == BrickState.Uniform)
                {
                    collapsed++;
                    if (record.Uniform.Equals(DefaultValue(brick)))
                    {
                        _pendingRemoval.Add(brick);
                    }
                }
            }

            _collapseCandidates.Clear();
            foreach (int3 brick in _pendingRemoval)
            {
                RemoveBrick(brick);
            }

            _pendingRemoval.Clear();
            return collapsed;
        }

        /// <summary>Finishes a batch of edits: collapses uniform bricks and flushes the dirty tracker.</summary>
        public void CommitEdits()
        {
            CollapseUniformBricks();
            Dirty.Flush();
        }

        /// <summary>
        /// Appends all stored brick coordinates to <paramref name="output"/> in table order. A lazily loaded field is
        /// loaded completely first (whole-field consumers); <see cref="GetLoadedBrickCoords"/> does not.
        /// </summary>
        public void GetBrickCoords(NativeList<int3> output)
        {
            EnsureAllResident();
            GetLoadedBrickCoords(output);
        }

        /// <summary>Appends the coordinates of the bricks in memory, without loading the rest of a lazily loaded field.</summary>
        public void GetLoadedBrickCoords(NativeList<int3> output)
        {
            for (int i = 0; i < _records.Length; i++)
            {
                output.Add(_records[i].Coord);
            }
        }

        /// <summary>
        /// Order-independent 64-bit hash of the field content (brick coordinates and decoded voxel values). Two fields
        /// with the same content hash equal regardless of edit order, provided both were committed (<see cref="CommitEdits"/>).
        /// </summary>
        public ulong ComputeContentHash()
        {
            EnsureAllResident();
            if (_records.Length == 0)
            {
                return 0UL;
            }

            var hashes = new NativeArray<ulong>(_records.Length, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            try
            {
                new BrickHashJob { Records = _records.AsArray(), Hashes = hashes, Volume = BrickVolume }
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

        /// <summary>
        /// Schedules a 64-bit hash of every stored brick (coordinate and decoded content, the same per-brick hash
        /// <see cref="ComputeContentHash"/> sums) into <paramref name="hashes"/>, in table order: entry i belongs to
        /// <c>Snapshot.Records[i]</c>. <paramref name="hashes"/> needs <see cref="BrickCount"/> entries. Used by the
        /// bake (T-16) to find changed chunks.
        /// </summary>
        public JobHandle ScheduleBrickHashes(NativeArray<ulong> hashes, JobHandle dependency = default)
        {
            EnsureAllResident();
            if (hashes.Length < _records.Length)
            {
                throw new ArgumentException("The array must hold BrickCount entries.", nameof(hashes));
            }

            return new BrickHashJob { Records = _records.AsArray(), Hashes = hashes, Volume = BrickVolume }
                .Schedule(_records.Length, 16, dependency);
        }

        /// <summary>Estimated native memory used by this field: blocks in use and pooled, and the tables.</summary>
        public long EstimateMemoryBytes()
        {
            long tables = (long)_lookup.Capacity * (sizeof(int3) + sizeof(int) + sizeof(int) + 2 * sizeof(int))
                          + (long)_records.Capacity * sizeof(BrickRecord);
            _scope.UpdateContainer(_containerToken, tables);
            return tables + DenseDataBytes + (long)_freeDistances.Count * DistanceBlockBytes
                   + (long)_freePalettes.Count * PaletteBlockBytes + (long)_freeRaw.Count * RawBlockBytes;
        }

        /// <summary>Removes all bricks.</summary>
        public void Clear()
        {
            for (int i = 0; i < _records.Length; i++)
            {
                BrickRecord record = _records[i];
                Dirty.MarkDirty(record.Coord);
                ReleaseBlocks(ref record);
            }

            _records.Clear();
            _lookup.Clear();
            _collapseCandidates.Clear();
            _denseCount = 0;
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
                FreeBlock(_records[i].Distances);
                FreeBlock(_records[i].Materials);
            }

            FreePool(_freeDistances);
            FreePool(_freePalettes);
            FreePool(_freeRaw);
            _scope.UntrackContainer(_containerToken);
            _lookup.Dispose();
            _records.Dispose();
            _collapseCandidates.Dispose();
            Dirty.Dispose();
        }

        private void WriteMaterial(ref BrickRecord record, int index, uint material)
        {
            switch (record.Encoding)
            {
                case MaterialEncoding.Uniform:
                {
                    uint current = record.Uniform.MaterialBits;
                    if (current == material)
                    {
                        return;
                    }

                    record.Materials = AllocatePalette();
                    record.Encoding = MaterialEncoding.Palette;
                    record.PaletteCount = 2;
                    var palette = (uint*)record.Materials;
                    palette[0] = current;
                    palette[1] = material;
                    UnsafeUtility.MemClear((byte*)record.Materials + FieldConstants.PaletteHeaderBytes, BrickVolume / 2);
                    FieldBurst.SetNibble((byte*)record.Materials, index, 1);
                    return;
                }

                case MaterialEncoding.Palette:
                {
                    var block = (byte*)record.Materials;
                    int slot = FieldBurst.FindInPalette((uint*)block, record.PaletteCount, material);
                    if (slot < 0 && record.PaletteCount == FieldConstants.PaletteCapacity)
                    {
                        record.PaletteCount = (byte)FieldBurst.CompactPalette(block, record.PaletteCount, BrickVolume);
                    }

                    if (slot < 0 && record.PaletteCount < FieldConstants.PaletteCapacity)
                    {
                        slot = record.PaletteCount++;
                        ((uint*)block)[slot] = material;
                    }

                    if (slot >= 0)
                    {
                        FieldBurst.SetNibble(block, index, slot);
                        return;
                    }

                    // More than 16 distinct values: switch to raw storage.
                    IntPtr raw = AllocateRaw();
                    FieldBurst.DecodePalette(block, (uint*)raw, BrickVolume);
                    ReleaseMaterials(ref record);
                    record.Materials = raw;
                    record.Encoding = MaterialEncoding.Raw;
                    ((uint*)raw)[index] = material;
                    return;
                }

                default:
                    ((uint*)record.Materials)[index] = material;
                    return;
            }
        }

        private void SetUniformMaterial(ref BrickRecord record, uint material)
        {
            ReleaseMaterials(ref record);
            record.Uniform = Voxel.FromBits(record.Uniform.Distance, material);
        }

        private void Store(int index, in BrickRecord record)
        {
            BrickState old = _records[index].State;
            _records[index] = record;
            if (old != record.State)
            {
                _denseCount += record.State == BrickState.Dense ? 1 : -1;
                _boundsDirty = true;
            }
        }

        private void AddRecord(in BrickRecord record)
        {
            _lookup.Add(record.Coord, _records.Length);
            _records.Add(record);
            if (record.State == BrickState.Dense)
            {
                _denseCount++;
                _boundsDirty = true;
            }
        }

        private IntPtr AllocateDistances()
        {
            _distanceBlocks++;
            return Allocate(_freeDistances, DistanceBlockBytes, DistanceTag);
        }

        private IntPtr AllocatePalette()
        {
            _paletteBlocks++;
            return Allocate(_freePalettes, PaletteBlockBytes, PaletteTag);
        }

        private IntPtr AllocateRaw()
        {
            _rawBlocks++;
            return Allocate(_freeRaw, RawBlockBytes, RawTag);
        }

        private IntPtr Allocate(Stack<IntPtr> pool, int bytes, string tag)
        {
            return pool.Count > 0 ? pool.Pop() : (IntPtr)_scope.Malloc(bytes, 16, Allocator.Persistent, tag);
        }

        private void ReleaseBlocks(ref BrickRecord record)
        {
            ReleaseDistances(ref record);
            ReleaseMaterials(ref record);
        }

        private void ReleaseDistances(ref BrickRecord record)
        {
            if (record.Distances == IntPtr.Zero)
            {
                return;
            }

            Release(_freeDistances, record.Distances);
            record.Distances = IntPtr.Zero;
            _distanceBlocks--;
        }

        private void ReleaseMaterials(ref BrickRecord record)
        {
            if (record.Materials != IntPtr.Zero)
            {
                if (record.Encoding == MaterialEncoding.Palette)
                {
                    Release(_freePalettes, record.Materials);
                    _paletteBlocks--;
                }
                else
                {
                    Release(_freeRaw, record.Materials);
                    _rawBlocks--;
                }
            }

            record.Materials = IntPtr.Zero;
            record.Encoding = MaterialEncoding.Uniform;
            record.PaletteCount = 0;
        }

        private void Release(Stack<IntPtr> pool, IntPtr block)
        {
            if (pool.Count < MaxPooledBlocks)
            {
                pool.Push(block);
            }
            else
            {
                _scope.Free((void*)block);
            }
        }

        private void FreeBlock(IntPtr block)
        {
            if (block != IntPtr.Zero)
            {
                _scope.Free((void*)block);
            }
        }

        private void FreePool(Stack<IntPtr> pool)
        {
            while (pool.Count > 0)
            {
                _scope.Free((void*)pool.Pop());
            }
        }

        private void RecomputeBounds()
        {
            IntAabb bounds = IntAabb.Empty;
            for (int i = 0; i < _records.Length; i++)
            {
                if (_records[i].State == BrickState.Dense)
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
            public int Volume;

            public void Execute(int index)
            {
                // One-shot xxHash3 per block, chained through SplitMix. (xxHash3.StreamingState crashed the Burst AOT
                // compiler of player builds with a stack overflow, DECISIONS T22-9.)
                BrickRecord r = Records[index];
                const int chunk = 64;
                uint* buffer = stackalloc uint[chunk + 8];
                int flags = (r.Distances != IntPtr.Zero ? 1 : 0) | (r.Encoding != MaterialEncoding.Uniform ? 2 : 0);
                buffer[0] = (uint)r.Coord.x;
                buffer[1] = (uint)r.Coord.y;
                buffer[2] = (uint)r.Coord.z;
                buffer[3] = (uint)flags;
                buffer[4] = r.Distances == IntPtr.Zero ? (uint)(ushort)r.Uniform.Distance : 0u;
                buffer[5] = r.Encoding == MaterialEncoding.Uniform ? r.Uniform.MaterialBits : 0u;
                ulong h = Combine(0x1DUL, xxHash3.Hash64(buffer, 6 * sizeof(uint), 0x1D));
                if (r.Distances != IntPtr.Zero)
                {
                    h = Combine(h, xxHash3.Hash64((void*)r.Distances, Volume * sizeof(short), 0x2D));
                }

                if (r.Encoding == MaterialEncoding.Raw)
                {
                    var raw = (uint*)r.Materials;
                    for (int start = 0; start < Volume; start += chunk)
                    {
                        h = Combine(h, xxHash3.Hash64(raw + start, chunk * sizeof(uint), 0x3D));
                    }
                }
                else if (r.Encoding == MaterialEncoding.Palette)
                {
                    // Decoded values (the same blocks as the raw case), so the palette order does not matter.
                    var palette = (uint*)r.Materials;
                    byte* indices = (byte*)r.Materials + FieldConstants.PaletteHeaderBytes;
                    for (int start = 0; start < Volume; start += chunk)
                    {
                        for (int i = 0; i < chunk; i += 2)
                        {
                            byte b = indices[(start + i) >> 1];
                            buffer[i] = palette[b & 15];
                            buffer[i + 1] = palette[b >> 4];
                        }

                        h = Combine(h, xxHash3.Hash64(buffer, chunk * sizeof(uint), 0x3D));
                    }
                }

                Hashes[index] = SplitMix(h);
            }

            private static ulong Combine(ulong h, uint2 v) => SplitMix(h ^ (((ulong)v.y << 32) | v.x));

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

        /// <summary>Returns 1 if all voxels have the distance of the first one.</summary>
        [BurstCompile]
        public static int IsDistanceUniform(Voxel* voxels, int count)
        {
            short first = voxels[0].Distance;
            for (int i = 1; i < count; i++)
            {
                if (voxels[i].Distance != first)
                {
                    return 0;
                }
            }

            return 1;
        }

        /// <summary>Returns 1 if all values equal the first one.</summary>
        [BurstCompile]
        public static int IsUniformShort(short* values, int count)
        {
            short first = values[0];
            for (int i = 1; i < count; i++)
            {
                if (values[i] != first)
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

        /// <summary>Sets <paramref name="count"/> values to <paramref name="value"/>.</summary>
        [BurstCompile]
        public static void FillShort(short* values, int count, short value)
        {
            for (int i = 0; i < count; i++)
            {
                values[i] = value;
            }
        }

        /// <summary>Copies the distance channel of voxels.</summary>
        [BurstCompile]
        public static void ExtractDistances(Voxel* source, short* destination, int count)
        {
            for (int i = 0; i < count; i++)
            {
                destination[i] = source[i].Distance;
            }
        }

        /// <summary>Copies the packed material channel of voxels.</summary>
        [BurstCompile]
        public static void ExtractMaterials(Voxel* source, uint* destination, int count)
        {
            for (int i = 0; i < count; i++)
            {
                destination[i] = source[i].MaterialBits;
            }
        }

        /// <summary>
        /// Collects the distinct material values of voxels into <paramref name="palette"/> (capacity
        /// <see cref="FieldConstants.PaletteCapacity"/>) in order of first appearance.
        /// </summary>
        /// <returns>The number of distinct values, or PaletteCapacity + 1 if there are more.</returns>
        [BurstCompile]
        public static int CollectPalette(Voxel* source, int count, uint* palette)
        {
            int n = 0;
            uint last = 0;
            for (int i = 0; i < count; i++)
            {
                uint m = source[i].MaterialBits;
                if (n > 0 && m == last)
                {
                    continue;
                }

                last = m;
                if (FindInPalette(palette, n, m) >= 0)
                {
                    continue;
                }

                if (n == FieldConstants.PaletteCapacity)
                {
                    return n + 1;
                }

                palette[n++] = m;
            }

            return n;
        }

        /// <summary>Like <see cref="CollectPalette"/> for raw packed materials.</summary>
        [BurstCompile]
        public static int CollectPaletteRaw(uint* source, int count, uint* palette)
        {
            int n = 0;
            uint last = 0;
            for (int i = 0; i < count; i++)
            {
                uint m = source[i];
                if (n > 0 && m == last)
                {
                    continue;
                }

                last = m;
                if (FindInPalette(palette, n, m) >= 0)
                {
                    continue;
                }

                if (n == FieldConstants.PaletteCapacity)
                {
                    return n + 1;
                }

                palette[n++] = m;
            }

            return n;
        }

        /// <summary>Index of a value in a palette, or -1.</summary>
        public static int FindInPalette(uint* palette, int count, uint value)
        {
            for (int i = 0; i < count; i++)
            {
                if (palette[i] == value)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Sets the 4-bit palette index of a voxel in a palette block.</summary>
        public static void SetNibble(byte* block, int index, int slot)
        {
            byte* b = block + FieldConstants.PaletteHeaderBytes + (index >> 1);
            int shift = (index & 1) << 2;
            *b = (byte)((*b & ~(15 << shift)) | (slot << shift));
        }

        /// <summary>Writes a palette block (header and indices) for voxels whose materials are all in <paramref name="palette"/>.</summary>
        [BurstCompile]
        public static void EncodePalette(Voxel* source, int count, uint* palette, int paletteCount, byte* block)
        {
            UnsafeUtility.MemCpy(block, palette, paletteCount * sizeof(uint));
            byte* indices = block + FieldConstants.PaletteHeaderBytes;
            for (int i = 0; i < count; i += 2)
            {
                int a = FindInPalette(palette, paletteCount, source[i].MaterialBits);
                int b = FindInPalette(palette, paletteCount, source[i + 1].MaterialBits);
                indices[i >> 1] = (byte)(a | (b << 4));
            }
        }

        /// <summary>Like <see cref="EncodePalette"/> for raw packed materials.</summary>
        [BurstCompile]
        public static void EncodePaletteFromRaw(uint* source, int count, uint* palette, int paletteCount, byte* block)
        {
            UnsafeUtility.MemCpy(block, palette, paletteCount * sizeof(uint));
            byte* indices = block + FieldConstants.PaletteHeaderBytes;
            for (int i = 0; i < count; i += 2)
            {
                int a = FindInPalette(palette, paletteCount, source[i]);
                int b = FindInPalette(palette, paletteCount, source[i + 1]);
                indices[i >> 1] = (byte)(a | (b << 4));
            }
        }

        /// <summary>Expands a palette block into raw packed materials.</summary>
        [BurstCompile]
        public static void DecodePalette(byte* block, uint* destination, int count)
        {
            var palette = (uint*)block;
            byte* indices = block + FieldConstants.PaletteHeaderBytes;
            for (int i = 0; i < count; i += 2)
            {
                byte b = indices[i >> 1];
                destination[i] = palette[b & 15];
                destination[i + 1] = palette[b >> 4];
            }
        }

        /// <summary>Removes unused palette entries and renumbers the indices, keeping the order of the used entries.</summary>
        /// <returns>The new palette count.</returns>
        [BurstCompile]
        public static int CompactPalette(byte* block, int paletteCount, int count)
        {
            byte* indices = block + FieldConstants.PaletteHeaderBytes;
            int used = 0;
            for (int i = 0; i < count / 2; i++)
            {
                used |= (1 << (indices[i] & 15)) | (1 << (indices[i] >> 4));
            }

            int full = (1 << paletteCount) - 1;
            if ((used & full) == full)
            {
                return paletteCount;
            }

            var palette = (uint*)block;
            byte* remap = stackalloc byte[FieldConstants.PaletteCapacity];
            int n = 0;
            for (int i = 0; i < paletteCount; i++)
            {
                if ((used & (1 << i)) != 0)
                {
                    remap[i] = (byte)n;
                    palette[n++] = palette[i];
                }
            }

            for (int i = 0; i < count / 2; i++)
            {
                byte b = indices[i];
                indices[i] = (byte)(remap[b & 15] | (remap[b >> 4] << 4));
            }

            return n;
        }

        /// <summary>Decodes a stored brick into voxels.</summary>
        [BurstCompile]
        public static void Decode(BrickRecord* record, Voxel* destination, int count)
        {
            for (int i = 0; i < count; i++)
            {
                destination[i] = FieldSnapshot.ReadIndex(*record, i);
            }
        }
    }
}
