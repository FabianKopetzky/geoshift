using System;
using LowPolyWorldbuilder.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// The foliage of one storage tile in memory (T-23): a flat array of <see cref="FoliageInstance"/>s quantised over
    /// the tile's footprint, plus an 8 m cell index for edit queries and a seed set that keeps instance IDs unique.
    /// Owned by a <see cref="FoliageGrid"/>. Not thread-safe; jobs may read <see cref="Instances"/> between edits.
    /// </summary>
    /// <remarks>
    /// The cell index is a counting sort of instance indices by cell (DECISIONS T23-4), rebuilt in a Burst job on the
    /// first query after a change. The height base moves in whole metres when an instance falls outside the 1,024 m
    /// height window (T23-2); existing instances are re-offset exactly.
    /// </remarks>
    public sealed class FoliageTile : IDisposable
    {
        private readonly NativeScope _scope;
        private readonly IntPtr _token;
        private NativeList<FoliageInstance> _instances;
        private NativeArray<int> _cellStart;
        private NativeList<int> _cellItems;
        private NativeParallelHashSet<uint> _seeds;
        private bool _indexValid;
        private bool _seedsValid;
        private FoliageQuantizer _quantizer;

        internal FoliageTile(NativeScope scope, int2 coord, float size, int capacity = 0)
        {
            _scope = scope;
            Coord = coord;
            Size = size;
            CellsPerAxis = math.max(1, (int)math.ceil(size / FoliageGrid.CellSize - 1e-4f));
            _quantizer = new FoliageQuantizer(new float3(coord.x * size, 0f, coord.y * size), size);
            _instances = new NativeList<FoliageInstance>(math.max(16, capacity), Allocator.Persistent);
            _cellStart = new NativeArray<int>(CellsPerAxis * CellsPerAxis + 1, Allocator.Persistent);
            _cellItems = new NativeList<int>(math.max(16, capacity), Allocator.Persistent);
            _token = scope != null ? scope.TrackContainer("Foliage.Tile", 0) : IntPtr.Zero;
            UpdateTracking();
        }

        /// <summary>Tile coordinate (X, Z).</summary>
        public int2 Coord { get; }

        /// <summary>Edge length of the tile in metres.</summary>
        public float Size { get; }

        /// <summary>Index cells per tile edge (8 m cells, the last one may be smaller).</summary>
        public int CellsPerAxis { get; }

        /// <summary>Number of instances.</summary>
        public int Count => _instances.Length;

        /// <summary>The instances (valid until the next edit).</summary>
        public NativeArray<FoliageInstance> Instances => _instances.AsArray();

        /// <summary>Position quantisation of this tile.</summary>
        public FoliageQuantizer Quantizer => _quantizer;

        /// <summary>Lowest height the tile can store (the quantiser's base).</summary>
        public float BaseHeight => _quantizer.Origin.y;

        /// <summary>Incremented on every change.</summary>
        public int Version { get; private set; }

        /// <summary>One instance.</summary>
        public FoliageInstance this[int index] => _instances[index];

        /// <summary>World position of an instance.</summary>
        public float3 GetPosition(int index) => _quantizer.Decode(_instances[index]);

        /// <summary>True if the world position lies in the tile's footprint (X and Z).</summary>
        public bool ContainsXZ(float3 world)
        {
            float2 local = world.xz - _quantizer.Origin.xz;
            return math.all(local >= 0f) && math.all(local < Size);
        }

        /// <summary>
        /// Adds an instance at a world position; position fields of <paramref name="instance"/> are overwritten. A seed
        /// already used in the tile is replaced by the next free one (the ID must be unique).
        /// </summary>
        /// <returns>The index, or -1 if the position is outside the footprint or the height window cannot cover it.</returns>
        public int Add(float3 world, FoliageInstance instance)
        {
            if (!ContainsXZ(world) || !EnsureHeight(world.y))
            {
                return -1;
            }

            EnsureSeeds();
            while (!_seeds.Add(instance.Seed))
            {
                instance.Seed = Hash.Hash32(instance.Seed + 0x9E3779B9u);
            }

            instance.QuantizedPosition = _quantizer.Encode(world);
            _instances.Add(instance);
            Changed();
            return _instances.Length - 1;
        }

        /// <summary>
        /// Adds many instances at world positions in one Burst pass (painting): like <see cref="Add"/> for each, with the
        /// height window widened once for all of them. Positions outside the footprint are skipped. If the window cannot
        /// cover the batch, instances are added one by one and those that do not fit are skipped.
        /// </summary>
        /// <returns>Number of instances added.</returns>
        public int AddRange(NativeArray<float3> world, NativeArray<FoliageInstance> instances)
        {
            if (world.Length == 0)
            {
                return 0;
            }

            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < world.Length; i++)
            {
                lo = math.min(lo, world[i].y);
                hi = math.max(hi, world[i].y);
            }

            int before = _instances.Length;
            if (!EnsureHeight(lo, hi))
            {
                for (int i = 0; i < world.Length; i++)
                {
                    Add(world[i], instances[i]);
                }

                return _instances.Length - before;
            }

            EnsureSeeds();
            int needed = _instances.Length + world.Length;
            if (_seeds.Capacity < needed + needed / 4)
            {
                _seeds.Capacity = math.max(needed * 2, _seeds.Capacity * 2); // grow geometrically: no rehash per dab
            }

            new AddRangeJob { World = world, Source = instances, Quantizer = _quantizer, Size = Size, Seeds = _seeds, Instances = _instances }.Run();
            Changed();
            UpdateTracking();
            return _instances.Length - before;
        }

        /// <summary>
        /// Adds instances whose positions are already quantised for this tile (loading, bulk generation). Seeds are not
        /// checked here; the seed set is rebuilt on the next <see cref="Add"/>.
        /// </summary>
        public void AddQuantized(NativeArray<FoliageInstance> instances)
        {
            _instances.AddRange(instances);
            _seedsValid = false;
            Changed();
        }

        /// <summary>Sets the height base without moving instances (empty tiles and loading only).</summary>
        public void SetBaseHeight(float baseHeight)
        {
            if (_instances.Length > 0)
            {
                throw new InvalidOperationException("Set the base height of an empty tile only; use Add to move it with instances.");
            }

            _quantizer.Origin.y = math.floor(baseHeight);
        }

        /// <summary>Replaces an instance; the position fields are kept unless <paramref name="world"/> is given.</summary>
        public bool Set(int index, FoliageInstance instance, float3? world = null)
        {
            FoliageInstance old = _instances[index];
            if (world.HasValue)
            {
                if (!ContainsXZ(world.Value) || !EnsureHeight(world.Value.y))
                {
                    return false;
                }

                instance.QuantizedPosition = _quantizer.Encode(world.Value);
            }
            else
            {
                instance.QuantizedPosition = old.QuantizedPosition;
            }

            if (instance.Seed != old.Seed)
            {
                _seedsValid = false;
            }

            _instances[index] = instance;
            Changed();
            return true;
        }

        /// <summary>
        /// Overwrites the instances at <paramref name="indices"/> with <paramref name="values"/>, whose positions are
        /// already quantised for this tile and whose seeds are unchanged (T-26: conformed instances that stay in the tile).
        /// </summary>
        public void SetRange(NativeArray<int> indices, NativeArray<FoliageInstance> values)
        {
            if (indices.Length != values.Length)
            {
                throw new ArgumentException("One value per index is needed.");
            }

            if (indices.Length == 0)
            {
                return;
            }

            new SetRangeJob { Indices = indices, Values = values, Instances = _instances.AsArray() }.Run();
            Changed();
        }

        /// <summary>Removes an instance; the last instance takes its index.</summary>
        public void RemoveAtSwapBack(int index)
        {
            if (_seedsValid)
            {
                _seeds.Remove(_instances[index].Seed);
            }

            _instances.RemoveAtSwapBack(index);
            Changed();
        }

        /// <summary>
        /// Removes the instances at ascending <paramref name="sortedIndices"/> in one pass. The remaining instances keep
        /// their order (unlike <see cref="RemoveAtSwapBack"/>).
        /// </summary>
        public void RemoveRange(NativeArray<int> sortedIndices)
        {
            if (sortedIndices.Length == 0)
            {
                return;
            }

            if (!_seeds.IsCreated)
            {
                _seeds = new NativeParallelHashSet<uint>(64, Allocator.Persistent);
            }

            new RemoveRangeJob { Indices = sortedIndices, Instances = _instances, Seeds = _seeds, UpdateSeeds = _seedsValid }.Run();
            Changed();
        }

        /// <summary>Removes every instance.</summary>
        public void Clear()
        {
            _instances.Clear();
            _seedsValid = false;
            Changed();
        }

        /// <summary>Index of the instance with a seed (its ID), or -1.</summary>
        public int IndexOfSeed(uint seed)
        {
            for (int i = 0; i < _instances.Length; i++)
            {
                if (_instances[i].Seed == seed)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Adds the indices of instances within <paramref name="radius"/> of <paramref name="center"/>.</summary>
        public void QuerySphere(float3 center, float radius, NativeList<int> results)
        {
            Query(center - radius, center + radius, center, radius * radius, true, results);
        }

        /// <summary>Adds the indices of instances inside an axis-aligned box.</summary>
        public void QueryBox(float3 min, float3 max, NativeList<int> results)
        {
            Query(min, max, default, 0f, false, results);
        }

        /// <summary>The index range of one cell after <see cref="EnsureIndex"/>: items <c>CellItems[start .. start + count)</c>.</summary>
        public void GetCell(int2 cell, out int start, out int count)
        {
            EnsureIndex();
            int c = cell.y * CellsPerAxis + cell.x;
            start = _cellStart[c];
            count = _cellStart[c + 1] - start;
        }

        /// <summary>Instance indices sorted by cell (see <see cref="GetCell"/>).</summary>
        public NativeArray<int> CellItems
        {
            get
            {
                EnsureIndex();
                return _cellItems.AsArray();
            }
        }

        /// <summary>Rebuilds the cell index if instances changed since the last build.</summary>
        public void EnsureIndex()
        {
            if (_indexValid)
            {
                return;
            }

            _cellItems.ResizeUninitialized(_instances.Length);
            new BuildCellIndexJob
            {
                Instances = _instances.AsArray(),
                CellStart = _cellStart,
                Items = _cellItems.AsArray(),
                CellsPerAxis = CellsPerAxis,
                CellFactor = _quantizer.StepXZ / FoliageGrid.CellSize,
            }.Run();
            _indexValid = true;
            UpdateTracking();
        }

        /// <summary>Frees native memory.</summary>
        public void Dispose()
        {
            if (_instances.IsCreated)
            {
                _instances.Dispose();
                _cellStart.Dispose();
                _cellItems.Dispose();
                if (_seeds.IsCreated)
                {
                    _seeds.Dispose();
                }

                if (_token != IntPtr.Zero)
                {
                    _scope.UntrackContainer(_token);
                }
            }
        }

        internal void UpdateTracking()
        {
            if (_token != IntPtr.Zero)
            {
                long bytes = (long)_instances.Capacity * FoliageInstance.Size + _cellStart.Length * 4L + _cellItems.Capacity * 4L +
                             (_seeds.IsCreated ? _seeds.Capacity * 8L : 0L);
                _scope.UpdateContainer(_token, bytes);
            }
        }

        private void Changed()
        {
            _indexValid = false;
            Version++;
        }

        private void EnsureSeeds()
        {
            if (_seedsValid)
            {
                return;
            }

            if (!_seeds.IsCreated)
            {
                _seeds = new NativeParallelHashSet<uint>(math.max(64, _instances.Length * 2), Allocator.Persistent);
            }

            _seeds.Clear();
            if (_seeds.Capacity < _instances.Length * 2)
            {
                _seeds.Capacity = _instances.Length * 2;
            }

            new FillSeedsJob { Instances = _instances.AsArray(), Seeds = _seeds }.Run();
            _seedsValid = true;
            UpdateTracking();
        }

        // Moves the height window (whole metres, so stored steps shift exactly) to include y; false if the tile's
        // instances and y together span more than the window.
        private bool EnsureHeight(float y) => EnsureHeight(y, y);

        // The same for a range of heights [yMin, yMax].
        private bool EnsureHeight(float yMin, float yMax)
        {
            float range = _quantizer.HeightRange;
            if (_instances.Length == 0)
            {
                if (yMax - yMin > range - 2f)
                {
                    return false;
                }

                _quantizer.Origin.y = math.floor((yMin + yMax - range) * 0.5f);
                return true;
            }

            float baseY = _quantizer.Origin.y;
            if (yMin >= baseY && yMax <= baseY + range - 1f)
            {
                return true;
            }

            int minQ = int.MaxValue, maxQ = int.MinValue;
            for (int i = 0; i < _instances.Length; i++)
            {
                minQ = math.min(minQ, _instances[i].PositionY);
                maxQ = math.max(maxQ, _instances[i].PositionY);
            }

            float lo = math.min(yMin, baseY + minQ * _quantizer.StepY);
            float hi = math.max(yMax, baseY + maxQ * _quantizer.StepY);
            if (hi - lo > range - 2f)
            {
                return false;
            }

            float newBase = math.floor((lo + hi - range) * 0.5f);
            int shift = (int)math.round((baseY - newBase) / _quantizer.StepY);
            for (int i = 0; i < _instances.Length; i++)
            {
                FoliageInstance inst = _instances[i];
                inst.PositionY = (ushort)(inst.PositionY + shift);
                _instances[i] = inst;
            }

            _quantizer.Origin.y = newBase;
            Changed();
            return true;
        }

        private void Query(float3 min, float3 max, float3 center, float radiusSq, bool sphere, NativeList<int> results)
        {
            if (_instances.Length == 0)
            {
                return;
            }

            EnsureIndex();
            float2 lo = (min.xz - _quantizer.Origin.xz) / FoliageGrid.CellSize;
            float2 hi = (max.xz - _quantizer.Origin.xz) / FoliageGrid.CellSize;
            int2 c0 = math.max((int2)math.floor(lo), 0);
            int2 c1 = math.min((int2)math.floor(hi), CellsPerAxis - 1);
            for (int z = c0.y; z <= c1.y; z++)
            {
                for (int x = c0.x; x <= c1.x; x++)
                {
                    int c = z * CellsPerAxis + x;
                    for (int k = _cellStart[c], end = _cellStart[c + 1]; k < end; k++)
                    {
                        int index = _cellItems[k];
                        float3 p = _quantizer.Decode(_instances[index]);
                        bool inside = sphere ? math.distancesq(p, center) <= radiusSq : math.all(p >= min) && math.all(p <= max);
                        if (inside)
                        {
                            results.Add(index);
                        }
                    }
                }
            }
        }

        [BurstCompile]
        private struct BuildCellIndexJob : IJob
        {
            [ReadOnly] public NativeArray<FoliageInstance> Instances;
            public NativeArray<int> CellStart;
            public NativeArray<int> Items;
            public int CellsPerAxis;
            public float CellFactor;

            public void Execute()
            {
                for (int i = 0; i < CellStart.Length; i++)
                {
                    CellStart[i] = 0;
                }

                // Count per cell (shifted by one), prefix sum, then place.
                for (int i = 0; i < Instances.Length; i++)
                {
                    CellStart[CellOf(Instances[i]) + 1]++;
                }

                for (int i = 1; i < CellStart.Length; i++)
                {
                    CellStart[i] += CellStart[i - 1];
                }

                var fill = new NativeArray<int>(CellStart.Length, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                NativeArray<int>.Copy(CellStart, fill);
                for (int i = 0; i < Instances.Length; i++)
                {
                    int c = CellOf(Instances[i]);
                    Items[fill[c]++] = i;
                }

                fill.Dispose();
            }

            private int CellOf(in FoliageInstance f)
            {
                int x = math.min((int)(f.PositionX * CellFactor), CellsPerAxis - 1);
                int z = math.min((int)(f.PositionZ * CellFactor), CellsPerAxis - 1);
                return z * CellsPerAxis + x;
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct AddRangeJob : IJob
        {
            [ReadOnly] public NativeArray<float3> World;
            [ReadOnly] public NativeArray<FoliageInstance> Source;
            public FoliageQuantizer Quantizer;
            public float Size;
            public NativeParallelHashSet<uint> Seeds;
            public NativeList<FoliageInstance> Instances;

            public void Execute()
            {
                for (int i = 0; i < World.Length; i++)
                {
                    float2 local = World[i].xz - Quantizer.Origin.xz;
                    if (!math.all(local >= 0f) || !math.all(local < Size))
                    {
                        continue;
                    }

                    FoliageInstance instance = Source[i];
                    while (!Seeds.Add(instance.Seed))
                    {
                        instance.Seed = Hash.Hash32(instance.Seed + 0x9E3779B9u);
                    }

                    instance.QuantizedPosition = Quantizer.Encode(World[i]);
                    Instances.Add(instance);
                }
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct SetRangeJob : IJob
        {
            [ReadOnly] public NativeArray<int> Indices;
            [ReadOnly] public NativeArray<FoliageInstance> Values;
            public NativeArray<FoliageInstance> Instances;

            public void Execute()
            {
                for (int i = 0; i < Indices.Length; i++)
                {
                    Instances[Indices[i]] = Values[i];
                }
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct RemoveRangeJob : IJob
        {
            [ReadOnly] public NativeArray<int> Indices;
            public NativeList<FoliageInstance> Instances;
            public NativeParallelHashSet<uint> Seeds;
            public bool UpdateSeeds;

            public void Execute()
            {
                int write = Indices[0], next = 0;
                for (int read = Indices[0]; read < Instances.Length; read++)
                {
                    if (next < Indices.Length && Indices[next] == read)
                    {
                        if (UpdateSeeds)
                        {
                            Seeds.Remove(Instances[read].Seed);
                        }

                        next++;
                        continue;
                    }

                    Instances[write++] = Instances[read];
                }

                Instances.ResizeUninitialized(write);
            }
        }

        [BurstCompile]
        private struct FillSeedsJob : IJob
        {
            [ReadOnly] public NativeArray<FoliageInstance> Instances;
            public NativeParallelHashSet<uint> Seeds;

            public void Execute()
            {
                for (int i = 0; i < Instances.Length; i++)
                {
                    Seeds.Add(Instances[i].Seed);
                }
            }
        }
    }
}
