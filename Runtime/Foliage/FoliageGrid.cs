using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>A reference to one instance of a <see cref="FoliageGrid"/>: its tile and index (valid until the tile changes).</summary>
    public readonly struct FoliageRef : IEquatable<FoliageRef>
    {
        /// <summary>Creates a reference.</summary>
        public FoliageRef(int2 tile, int index)
        {
            Tile = tile;
            Index = index;
        }

        /// <summary>Tile coordinate.</summary>
        public int2 Tile { get; }

        /// <summary>Index in the tile.</summary>
        public int Index { get; }

        /// <inheritdoc/>
        public bool Equals(FoliageRef other) => Tile.Equals(other.Tile) && Index == other.Index;

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is FoliageRef other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => (int)Hash.Hash32(new int3(Tile, Index), 0x4652u);

        /// <inheritdoc/>
        public override string ToString() => $"Foliage {Tile}#{Index}";
    }

    /// <summary>
    /// The foliage of a world in memory while authoring (T-23, FO-30): one <see cref="FoliageTile"/> per storage tile
    /// (the world's tile size, DECISIONS T23-1) with an 8 m cell index for edit queries, the world's
    /// <see cref="FoliageTypeTable"/> and a set of tiles changed since the last save. Holds no GameObjects.
    /// </summary>
    public sealed class FoliageGrid : IDisposable
    {
        /// <summary>Edge of the edit-query cells in metres.</summary>
        public const float CellSize = 8f;

        private readonly NativeScope _scope;
        private readonly Dictionary<int2, FoliageTile> _tiles = new Dictionary<int2, FoliageTile>();
        private readonly HashSet<int2> _dirty = new HashSet<int2>();
        private NativeList<int> _scratch;
        private bool _disposed;

        /// <summary>Creates an empty grid.</summary>
        /// <param name="scope">Native memory scope for leak tracking (may be null).</param>
        /// <param name="tileSize">Storage tile edge in metres (the world's <c>TileWorldSize</c>).</param>
        /// <param name="types">The world's type table; a new empty table if null.</param>
        public FoliageGrid(NativeScope scope, float tileSize, FoliageTypeTable types = null)
        {
            if (!(tileSize > 0f))
            {
                throw new ArgumentOutOfRangeException(nameof(tileSize));
            }

            _scope = scope;
            TileSize = tileSize;
            Types = types ?? new FoliageTypeTable();
            _scratch = new NativeList<int>(256, Allocator.Persistent);
        }

        /// <summary>Storage tile edge in metres.</summary>
        public float TileSize { get; }

        /// <summary>The world's foliage types by ID.</summary>
        public FoliageTypeTable Types { get; }

        /// <summary>Tiles that have a <see cref="FoliageTile"/> (possibly empty).</summary>
        public IReadOnlyCollection<int2> Tiles => _tiles.Keys;

        /// <summary>Tiles changed since <see cref="ClearDirty"/>.</summary>
        public IReadOnlyCollection<int2> DirtyTiles => _dirty;

        /// <summary>Total number of instances.</summary>
        public long Count
        {
            get
            {
                long n = 0;
                foreach (FoliageTile t in _tiles.Values)
                {
                    n += t.Count;
                }

                return n;
            }
        }

        /// <summary>Tile containing a world position.</summary>
        public int2 WorldToTile(float3 position) => (int2)math.floor(position.xz / TileSize);

        /// <summary>A tile, or null.</summary>
        public FoliageTile GetTile(int2 tile) => _tiles.TryGetValue(tile, out FoliageTile t) ? t : null;

        /// <summary>A tile, created empty if needed.</summary>
        public FoliageTile GetOrCreateTile(int2 tile, int capacity = 0)
        {
            ThrowIfDisposed();
            if (!_tiles.TryGetValue(tile, out FoliageTile t))
            {
                t = new FoliageTile(_scope, tile, TileSize, capacity);
                _tiles.Add(tile, t);
            }

            return t;
        }

        /// <summary>Tiles sorted by Z, then X (deterministic iteration).</summary>
        public List<int2> SortedTiles()
        {
            var list = new List<int2>(_tiles.Keys);
            list.Sort((a, b) => a.y != b.y ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));
            return list;
        }

        /// <summary>
        /// Adds an instance at a world position. Only <paramref name="instance"/>'s non-position fields are used; the
        /// seed is made unique within the tile.
        /// </summary>
        /// <returns>The new instance's reference; <see cref="FoliageRef.Index"/> is -1 if it could not be stored.</returns>
        public FoliageRef Add(float3 world, FoliageInstance instance)
        {
            int2 tile = WorldToTile(world);
            int index = GetOrCreateTile(tile).Add(world, instance);
            if (index >= 0)
            {
                _dirty.Add(tile);
            }

            return new FoliageRef(tile, index);
        }

        /// <summary>Builds an instance from unpacked values and adds it (see <see cref="Add(float3, FoliageInstance)"/>).</summary>
        public FoliageRef Add(float3 world, int typeId, int variant, quaternion rotation, float3 scale, float3 normal, uint seed, int groundMaterial = 0)
        {
            var instance = new FoliageInstance
            {
                Rotation = FoliagePacking.PackRotation(rotation),
                Seed = seed,
                PackedNormal = FoliagePacking.PackNormal(normal),
                TypeVariant = FoliageInstance.MakeTypeVariant(typeId, variant),
            };
            instance.SetScale(scale);
            instance.GroundMaterial = groundMaterial;
            return Add(world, instance);
        }

        /// <summary>World position of an instance.</summary>
        public float3 GetPosition(FoliageRef reference) => _tiles[reference.Tile].GetPosition(reference.Index);

        /// <summary>An instance.</summary>
        public FoliageInstance Get(FoliageRef reference) => _tiles[reference.Tile][reference.Index];

        /// <summary>Removes an instance (the tile's last instance takes its index).</summary>
        public void Remove(FoliageRef reference)
        {
            _tiles[reference.Tile].RemoveAtSwapBack(reference.Index);
            _dirty.Add(reference.Tile);
        }

        /// <summary>Adds every instance within <paramref name="radius"/> of <paramref name="center"/> to <paramref name="results"/>.</summary>
        public void QuerySphere(float3 center, float radius, List<FoliageRef> results)
        {
            int2 t0 = WorldToTile(center - radius), t1 = WorldToTile(center + radius);
            for (int z = t0.y; z <= t1.y; z++)
            {
                for (int x = t0.x; x <= t1.x; x++)
                {
                    var key = new int2(x, z);
                    if (!_tiles.TryGetValue(key, out FoliageTile tile))
                    {
                        continue;
                    }

                    _scratch.Clear();
                    tile.QuerySphere(center, radius, _scratch);
                    for (int i = 0; i < _scratch.Length; i++)
                    {
                        results.Add(new FoliageRef(key, _scratch[i]));
                    }
                }
            }
        }

        /// <summary>Adds every instance inside an axis-aligned box to <paramref name="results"/>.</summary>
        public void QueryBox(float3 min, float3 max, List<FoliageRef> results)
        {
            int2 t0 = WorldToTile(min), t1 = WorldToTile(max);
            for (int z = t0.y; z <= t1.y; z++)
            {
                for (int x = t0.x; x <= t1.x; x++)
                {
                    var key = new int2(x, z);
                    if (!_tiles.TryGetValue(key, out FoliageTile tile))
                    {
                        continue;
                    }

                    _scratch.Clear();
                    tile.QueryBox(min, max, _scratch);
                    for (int i = 0; i < _scratch.Length; i++)
                    {
                        results.Add(new FoliageRef(key, _scratch[i]));
                    }
                }
            }
        }

        /// <summary>Marks a tile as changed (bulk edits through <see cref="FoliageTile"/> call this).</summary>
        public void MarkDirty(int2 tile) => _dirty.Add(tile);

        /// <summary>Forgets all changes.</summary>
        public void ClearDirty() => _dirty.Clear();

        /// <summary>Removes a tile and its instances.</summary>
        public void RemoveTile(int2 tile)
        {
            if (_tiles.TryGetValue(tile, out FoliageTile t))
            {
                t.Dispose();
                _tiles.Remove(tile);
                _dirty.Add(tile);
            }
        }

        /// <summary>Frees every tile.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (FoliageTile t in _tiles.Values)
            {
                t.Dispose();
            }

            _tiles.Clear();
            _scratch.Dispose();
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(FoliageGrid));
            }
        }
    }
}
