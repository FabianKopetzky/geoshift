using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>One type a paint dab places, with the palette overrides applied (FO-04).</summary>
    public struct FoliageBrushType
    {
        /// <summary>ID of the type in the grid's type table.</summary>
        public int TypeId;

        /// <summary>The type.</summary>
        public FoliageType Type;

        /// <summary>Target density in instances per square metre.</summary>
        public float Density;

        /// <summary>Alignment to the surface normal, 0 to 1.</summary>
        public float AlignToSurface;

        /// <summary>Use <see cref="ScaleRange"/> instead of the type's.</summary>
        public bool OverrideScale;

        /// <summary>Scale range override.</summary>
        public Vector2 ScaleRange;

        /// <summary>A brush type with the type's own settings.</summary>
        public static FoliageBrushType Of(FoliageType type, int typeId) => new FoliageBrushType
        {
            TypeId = typeId, Type = type, Density = type.Density, AlignToSurface = type.Variation.AlignToNormal, ScaleRange = type.Variation.ScaleRange,
        };

        /// <summary>A brush type with a palette entry's overrides.</summary>
        public static FoliageBrushType Of(FoliageType type, int typeId, FoliagePaletteEntry entry)
        {
            FoliageBrushType b = Of(type, typeId);
            if (entry != null)
            {
                b.Density = entry.EffectiveDensity(type);
                b.AlignToSurface = entry.OverrideAlign ? entry.AlignToSurface : b.AlignToSurface;
                b.OverrideScale = entry.OverrideScale;
                b.ScaleRange = entry.OverrideScale ? entry.ScaleRange : b.ScaleRange;
            }

            return b;
        }
    }

    /// <summary>A selected foliage instance: its tile and its seed (the stable ID; indices change on removal).</summary>
    public readonly struct FoliageSelectionItem : IEquatable<FoliageSelectionItem>
    {
        /// <summary>Creates an item.</summary>
        public FoliageSelectionItem(int2 tile, uint seed)
        {
            Tile = tile;
            Seed = seed;
        }

        /// <summary>The instance's tile.</summary>
        public int2 Tile { get; }

        /// <summary>The instance's seed.</summary>
        public uint Seed { get; }

        /// <inheritdoc/>
        public bool Equals(FoliageSelectionItem other) => Tile.Equals(other.Tile) && Seed == other.Seed;

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is FoliageSelectionItem other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => (int)Hash.Hash32(new int3(Tile, (int)Seed), 0x5E1u);
    }

    /// <summary>
    /// The foliage tool operations (T-25, FO-10, FO-11) on a <see cref="FoliageGrid"/>, without any scene view code, so
    /// tools and tests share them: Paint, Erase, Replace, Modify, Re-randomise, and Select/Move/Delete. Every change goes
    /// through <see cref="Recorder"/> first (undo). Brush operations take a placed <see cref="BrushShape"/> and weight
    /// each instance by its falloff.
    /// </summary>
    public sealed class FoliagePainter : IDisposable
    {
        /// <summary>Largest scale Modify grows instances to.</summary>
        public const float MaxScale = 15f;

        /// <summary>Smallest scale Modify shrinks instances to.</summary>
        public const float MinScale = 0.07f;

        /// <summary>Instances the last <see cref="Modify"/> could not scale further (at <see cref="MinScale"/> or <see cref="MaxScale"/>).</summary>
        public int LastScaleLimitHits { get; private set; }

        private readonly NativeScope _scope;
        private readonly IntPtr _token;
        private readonly FieldRaycaster _raycaster;
        private readonly List<int> _remove = new List<int>();
        private readonly Dictionary<uint, int> _bySeed = new Dictionary<uint, int>();
        private NativeList<FoliageCandidate> _candidates;
        private NativeList<float3> _existing;
        private NativeParallelHashSet<uint> _seeds;
        private NativeList<int> _accepted;
        private NativeList<int> _query;
        private NativeList<float3> _positions;
        private NativeList<int> _selected;
        private NativeList<float> _weights;
        private NativeList<byte> _mask;
        private NativeList<FoliageInstance> _instances;
        private NativeList<float3> _tilePositions;
        private NativeList<FoliageInstance> _tileInstances;
        private readonly List<int2> _tiles = new List<int2>();
        private readonly Dictionary<int2, int> _tileBucket = new Dictionary<int2, int>();
        private readonly List<int> _bucketCounts = new List<int>();
        private readonly FoliageVolumeBuffer _exclusions;
        private readonly FoliageVolumeBuffer _region;
        private NativeList<int3> _bricks;
        private NativeList<FoliageScatterBlock> _blocks;

        /// <summary>Creates a painter with its own native memory.</summary>
        public FoliagePainter()
        {
            _scope = new NativeScope("FoliagePainter");
            _token = _scope.TrackContainer("FoliagePainter.Buffers", 0);
            _raycaster = new FieldRaycaster(_scope);
            _candidates = new NativeList<FoliageCandidate>(1024, Allocator.Persistent);
            _existing = new NativeList<float3>(1024, Allocator.Persistent);
            _seeds = new NativeParallelHashSet<uint>(1024, Allocator.Persistent);
            _accepted = new NativeList<int>(1024, Allocator.Persistent);
            _query = new NativeList<int>(1024, Allocator.Persistent);
            _positions = new NativeList<float3>(1024, Allocator.Persistent);
            _selected = new NativeList<int>(1024, Allocator.Persistent);
            _weights = new NativeList<float>(1024, Allocator.Persistent);
            _mask = new NativeList<byte>(64, Allocator.Persistent);
            _instances = new NativeList<FoliageInstance>(1024, Allocator.Persistent);
            _tilePositions = new NativeList<float3>(1024, Allocator.Persistent);
            _tileInstances = new NativeList<FoliageInstance>(1024, Allocator.Persistent);
            _bricks = new NativeList<int3>(256, Allocator.Persistent);
            _blocks = new NativeList<FoliageScatterBlock>(64, Allocator.Persistent);
            _exclusions = new FoliageVolumeBuffer(_scope);
            _region = new FoliageVolumeBuffer(_scope);
        }

        /// <summary>
        /// Exclusion volumes (FO-15, T-28): painting and scatter place nothing inside them. Callers fill it (usually from
        /// the scene's <see cref="FoliageExclusion"/> components, <see cref="Editor.Painting.FoliageScatterCommands.CollectExclusions"/>) before an operation.
        /// </summary>
        public FoliageVolumeBuffer Exclusions => _exclusions;

        /// <summary>Edge length in metres of the parallel blocks of <see cref="ScatterRegion"/>.</summary>
        public const float ScatterBlockSize = 32f;

        /// <summary>Instances removed by the replace step of the last <see cref="ScatterRegion"/>.</summary>
        public int LastScatterRemoved { get; private set; }

        /// <summary>Milliseconds of the last <see cref="ScatterRegion"/>.</summary>
        public float LastScatterMilliseconds { get; private set; }

        /// <summary>Told before a tile changes (undo); may be null.</summary>
        public IFoliageEditRecorder Recorder { get; set; }

        /// <summary>World part of the candidate grid seed (<see cref="SeedOf"/>).</summary>
        public uint WorldSeed { get; set; }

        /// <summary>The candidate-grid seed of a world: fixed for the world, so painting is reproducible.</summary>
        public static uint SeedOf(WorldAsset asset) => asset != null ? Hash.Combine(asset.MeshSeed, 0xF0116E5Du) : 0xF0116E5Du;

        /// <summary>Grid salt of a type: world seed and type GUID (stable, unlike table IDs).</summary>
        public static uint TypeSalt(uint worldSeed, FoliageType type)
        {
            uint h = worldSeed;
            foreach (char c in type.Guid ?? string.Empty)
            {
                h = Hash.Combine(h, c);
            }

            return h;
        }

        /// <summary>Milliseconds of the last <see cref="Paint"/>: candidate scatter, occupancy (gather and check), and placing.</summary>
        public float3 LastPaintMilliseconds { get; private set; }

        /// <summary>
        /// Paint (FO-10): tops each type up towards its density × <paramref name="strength"/> inside the brush. Repeated
        /// calls with the same brush add nothing.
        /// </summary>
        /// <returns>Instances added.</returns>
        public int Paint(TerrainField field, FoliageGrid grid, in BrushShape shape, float strength, IReadOnlyList<FoliageBrushType> types)
        {
            int added = 0;
            strength = math.saturate(strength);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double scatter = 0, occupancy = 0, place = 0;
            foreach (FoliageBrushType bt in types)
            {
                if (bt.Type == null || bt.Density <= 0f || bt.Type.Variants.Count == 0)
                {
                    continue;
                }

                float radius = math.max(FoliageScatterJob.OccupancyRadius(bt.Density), bt.Type.MinSpacing);
                Aabb bounds = shape.WorldBounds;
                Gather(grid, bounds.Min - radius - 1f, bounds.Max + radius + 1f, bt.TypeId);
                occupancy += clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                _candidates.Clear();
                new FoliageScatterJob
                {
                    Field = field.Snapshot, Shape = shape, Density = bt.Density, Strength = strength, Salt = TypeSalt(WorldSeed, bt.Type),
                    Filter = FoliageScatterFilter.For(bt.Type), ExistingSeeds = _seeds, Candidates = _candidates, Exclusions = _exclusions.AsSet(),
                }.Run();
                scatter += clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                if (_candidates.Length == 0)
                {
                    continue;
                }

                _accepted.Clear();
                new FoliageOccupancyJob { Existing = _existing.AsArray(), ExistingSeeds = _seeds, Candidates = _candidates.AsArray(), Radius = radius, Accepted = _accepted }.Run();
                occupancy += clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                added += Place(grid, bt);
                place += clock.Elapsed.TotalMilliseconds;
                clock.Restart();
            }

            LastPaintMilliseconds = new float3((float)scatter, (float)occupancy, (float)place);
            UpdateTracking();
            return added;
        }

        /// <summary>
        /// Scatter by rules (FO-14, T-28) over a region: first removes the instances of <paramref name="types"/> inside it,
        /// then places each type at its density × <see cref="FoliageScatterRules.DensityScale"/> (× its share for sets,
        /// already in <see cref="FoliageBrushType.Density"/>), with the rules' filters, clumping and seed, outside every
        /// <see cref="Exclusions"/> volume. The same rules over the same terrain give the same instances, so running it
        /// again changes nothing. Instances of other types stay.
        /// </summary>
        /// <param name="field">The terrain.</param>
        /// <param name="grid">The foliage.</param>
        /// <param name="region">The region shape and its placement; null scatters over <paramref name="worldBounds"/>.</param>
        /// <param name="regionToWorld">Local to world matrix of <paramref name="region"/>.</param>
        /// <param name="worldBounds">The world's bounds (limits every scatter).</param>
        /// <param name="extent">The world's tiles: blocks outside them are skipped (implicit ground continues beyond the
        /// tiles). A default (not created) extent skips nothing.</param>
        /// <param name="types">The types and their densities.</param>
        /// <param name="rules">Filters, density scale, clumping and seed.</param>
        /// <returns>Instances added.</returns>
        public int ScatterRegion(TerrainField field, FoliageGrid grid, FoliageVolumeShape region, Matrix4x4 regionToWorld, Aabb worldBounds,
            in TileExtent extent, IReadOnlyList<FoliageBrushType> types, FoliageScatterRules rules)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            rules ??= new FoliageScatterRules();
            _region.Clear();
            if (region != null)
            {
                _region.Add(region, regionToWorld);
            }
            else
            {
                _region.AddBox(worldBounds);
            }

            if (_region.Count == 0)
            {
                LastScatterRemoved = 0;
                return 0;
            }

            Aabb bounds = _region[0].WorldBounds;
            bounds = new Aabb(math.max(bounds.Min, worldBounds.Min), math.min(bounds.Max, worldBounds.Max));
            if (!bounds.IsValid)
            {
                LastScatterRemoved = 0;
                return 0;
            }

            // Replace: the types' instances inside the region go first (FO-14 re-runnable, product owner 2026-12-12).
            var ids = new HashSet<int>();
            foreach (FoliageBrushType bt in types)
            {
                if (bt.Type != null)
                {
                    ids.Add(bt.TypeId);
                }
            }

            LastScatterRemoved = RemoveInside(grid, _region.AsSet(), 0, bounds, ids);
            BuildBlocks(field, bounds, extent);
            uint rulesSeed = Hash.Hash32(new int2(rules.Seed, 0x5CA7), 0x7E57u);
            int added = 0;
            foreach (FoliageBrushType bt in types)
            {
                float density = bt.Density * math.max(0f, rules.DensityScale);
                if (bt.Type == null || density <= 0f || bt.Type.Variants.Count == 0 || _blocks.Length == 0)
                {
                    continue;
                }

                float radius = math.max(FoliageScatterJob.OccupancyRadius(density), bt.Type.MinSpacing);
                Gather(grid, bounds.Min - radius - 1f, bounds.Max + radius + 1f, bt.TypeId);
                var stream = new NativeStream(_blocks.Length, Allocator.TempJob);
                try
                {
                    new FoliageRegionScatterJob
                    {
                        Field = field.Snapshot, Blocks = _blocks.AsArray(), Density = density, Salt = Hash.Combine(TypeSalt(WorldSeed, bt.Type), rulesSeed),
                        Filter = rules.FilterFor(bt.Type), Region = _region.AsSet(), Exclusions = _exclusions.AsSet(), Clumping = rules.Clumping,
                        ClumpSize = rules.ClumpSize, ClumpSeed = rules.ClumpSeed, Output = stream.AsWriter(),
                    }.Schedule(_blocks.Length, 1).Complete();

                    _candidates.Clear();
                    NativeStream.Reader reader = stream.AsReader();
                    for (int b = 0; b < _blocks.Length; b++)
                    {
                        int n = reader.BeginForEachIndex(b);
                        for (int i = 0; i < n; i++)
                        {
                            _candidates.Add(reader.Read<FoliageCandidate>());
                        }

                        reader.EndForEachIndex();
                    }
                }
                finally
                {
                    stream.Dispose();
                }

                if (_candidates.Length == 0)
                {
                    continue;
                }

                _accepted.Clear();
                new FoliageOccupancyJob { Existing = _existing.AsArray(), ExistingSeeds = _seeds, Candidates = _candidates.AsArray(), Radius = radius, Accepted = _accepted }.Run();
                FoliageBrushType placed = bt;
                placed.Density = density;
                added += Place(grid, placed);
            }

            UpdateTracking();
            LastScatterMilliseconds = (float)clock.Elapsed.TotalMilliseconds;
            return added;
        }

        /// <summary>
        /// Removes the instances of <paramref name="types"/> (null: every type) inside volume <paramref name="index"/> of
        /// <paramref name="volumes"/> (-1: inside any), for example under an exclusion volume (FO-15 <i>Clear</i>).
        /// </summary>
        /// <param name="grid">The foliage.</param>
        /// <param name="volumes">The volumes.</param>
        /// <param name="index">The volume, or -1 for all.</param>
        /// <param name="bounds">World box enclosing the volumes tested (limits the tiles visited).</param>
        /// <param name="types">Type IDs to remove; null removes every type.</param>
        /// <returns>Instances removed.</returns>
        public int RemoveInside(FoliageGrid grid, FoliageVolumeSet volumes, int index, Aabb bounds, ICollection<int> types)
        {
            if (!BuildMask(types) || volumes.Count == 0)
            {
                return 0;
            }

            int removed = 0;
            int2 min = grid.WorldToTile(bounds.Min), max = grid.WorldToTile(bounds.Max);
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    var coord = new int2(x, z);
                    FoliageTile tile = grid.GetTile(coord);
                    if (tile == null || tile.Count == 0)
                    {
                        continue;
                    }

                    _selected.Clear();
                    new FoliageVolumeSelectJob { Instances = tile.Instances, Quantizer = tile.Quantizer, Volumes = volumes, Index = index, TypeMask = _mask.AsArray(), Indices = _selected }.Run();
                    if (_selected.Length == 0)
                    {
                        continue;
                    }

                    Recorder?.BeforeTileWrite(grid, coord);
                    tile.RemoveRange(_selected.AsArray());
                    grid.MarkDirty(coord);
                    removed += _selected.Length;
                }
            }

            return removed;
        }

        // Blocks of ScatterBlockSize over the region's XZ; each spans the stored bricks of its column (plus the implicit
        // ground level), so empty sky and deep rock are not scanned.
        private void BuildBlocks(TerrainField field, Aabb bounds, in TileExtent extent)
        {
            _blocks.Clear();
            float s = ScatterBlockSize;
            var bmin = (int2)math.floor(bounds.Min.xz / s);
            var bmax = (int2)math.floor(bounds.Max.xz / s);
            int2 size = bmax - bmin + 1;
            int count = size.x * size.y;
            if (count <= 0 || count > 1 << 22)
            {
                return;
            }

            var low = new int[count];
            var high = new int[count];
            for (int i = 0; i < count; i++)
            {
                low[i] = int.MaxValue;
                high[i] = int.MinValue;
            }

            float brick = field.BrickSize * field.VoxelSize;
            _bricks.Clear();
            field.GetBrickCoords(_bricks);
            for (int i = 0; i < _bricks.Length; i++)
            {
                int3 b = _bricks[i];
                float2 lo = new float2(b.x, b.z) * brick, hi = lo + brick;
                var first = (int2)math.floor(lo / s) - bmin;
                var last = (int2)math.floor((hi - 1e-4f) / s) - bmin;
                first = math.max(first, 0);
                last = math.min(last, size - 1);
                for (int z = first.y; z <= last.y; z++)
                {
                    for (int x = first.x; x <= last.x; x++)
                    {
                        int k = z * size.x + x;
                        low[k] = math.min(low[k], b.y);
                        high[k] = math.max(high[k], b.y);
                    }
                }
            }

            bool ground = field.GroundBrickY != FieldConstants.NoGround;
            for (int z = 0; z < size.y; z++)
            {
                for (int x = 0; x < size.x; x++)
                {
                    int k = z * size.x + x;
                    int lo = low[k], hi = high[k];
                    if (ground)
                    {
                        lo = math.min(lo, field.GroundBrickY - 1);
                        hi = math.max(hi, field.GroundBrickY);
                    }

                    if (lo > hi)
                    {
                        continue; // nothing stored and no ground: all air
                    }

                    float2 xz0 = (new float2(x, z) + bmin) * s, xz1 = xz0 + s;
                    if (extent.IsCreated && !extent.ContainsColumn((int2)math.floor((xz0 + 0.5f * s) / field.VoxelSize), field.BrickShift))
                    {
                        continue;
                    }

                    float y0 = (lo - 1) * brick, y1 = (hi + 2) * brick;
                    var min = new float3(math.max(xz0.x, bounds.Min.x), math.max(y0, bounds.Min.y), math.max(xz0.y, bounds.Min.z));
                    var max = new float3(math.min(xz1.x, bounds.Max.x), math.min(y1, bounds.Max.y), math.min(xz1.y, bounds.Max.z));
                    if (math.all(min < max))
                    {
                        _blocks.Add(new FoliageScatterBlock { Min = min, Max = max });
                    }
                }
            }
        }

        /// <summary>
        /// Erase (FO-11): removes instances of <paramref name="types"/> (null: every type) inside the brush. Each
        /// instance goes with probability strength × brush weight, drawn from its seed and <paramref name="salt"/>: give
        /// every dab its own salt so that repeated dabs keep thinning until the area is empty (the same salt repeats the
        /// same choice).
        /// </summary>
        /// <returns>Instances removed.</returns>
        public int Erase(FoliageGrid grid, in BrushShape shape, float strength, ICollection<int> types, uint salt = 0x3C6EF372u)
        {
            int removed = 0;
            if (!BuildMask(types))
            {
                return 0;
            }

            ForTiles(grid, shape, out int2 min, out int2 max);
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    var coord = new int2(x, z);
                    FoliageTile tile = grid.GetTile(coord);
                    if (!SelectInTile(tile, shape, true, strength, salt))
                    {
                        continue;
                    }

                    Recorder?.BeforeTileWrite(grid, coord);
                    tile.RemoveRange(_selected.AsArray());
                    grid.MarkDirty(coord);
                    removed += _selected.Length;
                }
            }

            return removed;
        }

        /// <summary>
        /// Replace (FO-11): turns instances of <paramref name="from"/> (null: every type) inside the brush into
        /// <paramref name="toType"/>, keeping position, normal and seed; variant, rotation and scale come from the new type.
        /// Strength thins like <see cref="Erase"/> (a new <paramref name="salt"/> per dab keeps replacing more).
        /// </summary>
        /// <returns>Instances replaced.</returns>
        public int Replace(FoliageGrid grid, in BrushShape shape, float strength, ICollection<int> from, int toTypeId, FoliageType toType, uint salt = 0x7F4A7C15u)
        {
            if (toType == null || toType.Variants.Count == 0 || !BuildMask(from))
            {
                return 0;
            }

            int changed = 0;
            ForTiles(grid, shape, out int2 min, out int2 max);
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    var coord = new int2(x, z);
                    FoliageTile tile = grid.GetTile(coord);
                    if (!SelectInTile(tile, shape, true, strength, salt))
                    {
                        continue;
                    }

                    bool recorded = false;
                    for (int i = 0; i < _selected.Length; i++)
                    {
                        int index = _selected[i];
                        FoliageInstance inst = tile[index];
                        if (inst.TypeId == toTypeId)
                        {
                            continue;
                        }

                        Record(grid, coord, ref recorded);
                        int variant = math.max(0, toType.PickVariant(Hash.ToFloat01(Hash.Hash32(inst.Seed ^ 0x9A11u))));
                        VariedTransform vt = toType.VariationFor(variant).Evaluate(inst.Seed, inst.GetNormal());
                        inst.TypeVariant = FoliageInstance.MakeTypeVariant(toTypeId, variant);
                        inst.Rotation = FoliagePacking.PackRotation(vt.Rotation);
                        inst.SetScale(vt.Scale);
                        tile.Set(index, inst);
                        changed++;
                    }

                    if (recorded)
                    {
                        grid.MarkDirty(coord);
                    }
                }
            }

            return changed;
        }

        /// <summary>
        /// Modify (FO-11): scales (up to 10 % per dab at full weight) or turns (up to 15° per dab about the instance's up
        /// axis) instances of <paramref name="types"/> inside the brush. A negative <paramref name="amount"/> shrinks or
        /// turns the other way. Scale is stored in steps of about 2.2 % (<see cref="FoliagePacking.PackScale"/>); smaller
        /// changes round up or down at random (from the seed and <paramref name="salt"/>), so that weak dabs still add up.
        /// Scale stays between <see cref="MinScale"/> and <see cref="MaxScale"/>; <see cref="LastScaleLimitHits"/> counts
        /// the instances the last call could not grow or shrink further.
        /// </summary>
        /// <returns>Instances changed.</returns>
        public int Modify(FoliageGrid grid, in BrushShape shape, float amount, FoliageModifyMode mode, ICollection<int> types, uint salt = 0x2545F491u)
        {
            LastScaleLimitHits = 0;
            if (!BuildMask(types))
            {
                return 0;
            }

            int changed = 0;
            ForTiles(grid, shape, out int2 min, out int2 max);
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    var coord = new int2(x, z);
                    FoliageTile tile = grid.GetTile(coord);
                    if (!SelectInTile(tile, shape, false, 1f, 0u))
                    {
                        continue;
                    }

                    Recorder?.BeforeTileWrite(grid, coord);
                    for (int i = 0; i < _selected.Length; i++)
                    {
                        int index = _selected[i];
                        float w = _weights[i];
                        FoliageInstance inst = tile[index];
                        if (mode == FoliageModifyMode.Scale)
                        {
                            ScaleStep(ref inst, math.log2(math.max(1e-3f, 1f + 0.1f * amount * w)) * 32f, salt);
                        }
                        else
                        {
                            inst.Rotation = FoliagePacking.PackRotation(math.mul(inst.GetRotation(), quaternion.RotateY(math.radians(15f * amount * w))));
                        }

                        tile.Set(index, inst);
                    }

                    grid.MarkDirty(coord);
                    changed += _selected.Length;
                }
            }

            return changed;
        }

        /// <summary>
        /// Re-randomise (FO-11): draws variant, rotation and scale again for instances of <paramref name="types"/> inside
        /// the brush, from the seed combined with <paramref name="salt"/> (a new salt per stroke). Positions stay.
        /// </summary>
        /// <returns>Instances changed.</returns>
        public int Rerandomize(FoliageGrid grid, in BrushShape shape, float strength, ICollection<int> types, uint salt)
        {
            if (!BuildMask(types))
            {
                return 0;
            }

            int changed = 0;
            ForTiles(grid, shape, out int2 min, out int2 max);
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    var coord = new int2(x, z);
                    FoliageTile tile = grid.GetTile(coord);
                    if (!SelectInTile(tile, shape, true, strength, salt))
                    {
                        continue;
                    }

                    bool recorded = false;
                    for (int i = 0; i < _selected.Length; i++)
                    {
                        int index = _selected[i];
                        FoliageInstance inst = tile[index];
                        FoliageType type = grid.Types?.TypeOf(inst.TypeId);
                        if (type == null || type.Variants.Count == 0)
                        {
                            continue;
                        }

                        Record(grid, coord, ref recorded);
                        uint seed = Hash.Combine(inst.Seed, salt);
                        int variant = math.max(0, type.PickVariant(Hash.ToFloat01(Hash.Hash32(seed ^ 0x9A11u))));
                        VariedTransform vt = type.VariationFor(variant).Evaluate(seed, inst.GetNormal());
                        inst.TypeVariant = FoliageInstance.MakeTypeVariant(inst.TypeId, variant);
                        inst.Rotation = FoliagePacking.PackRotation(vt.Rotation);
                        inst.SetScale(vt.Scale);
                        tile.Set(index, inst);
                        changed++;
                    }

                    if (recorded)
                    {
                        grid.MarkDirty(coord);
                    }
                }
            }

            return changed;
        }

        /// <summary>Adds the instances of <paramref name="types"/> inside the brush to <paramref name="selection"/>.</summary>
        /// <returns>Instances added to the selection.</returns>
        public int SelectInBrush(FoliageGrid grid, in BrushShape shape, ICollection<int> types, ISet<FoliageSelectionItem> selection)
        {
            if (!BuildMask(types))
            {
                return 0;
            }

            int added = 0;
            ForTiles(grid, shape, out int2 min, out int2 max);
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    var coord = new int2(x, z);
                    FoliageTile tile = grid.GetTile(coord);
                    if (!SelectInTile(tile, shape, false, 1f, 0u))
                    {
                        continue;
                    }

                    for (int i = 0; i < _selected.Length; i++)
                    {
                        added += selection.Add(new FoliageSelectionItem(coord, tile[_selected[i]].Seed)) ? 1 : 0;
                    }
                }
            }

            return added;
        }

        // Moves each packed scale byte by `steps` (fractional parts rounded at random by seed and salt), within the limits.
        private void ScaleStep(ref FoliageInstance inst, float steps, uint salt)
        {
            int whole = (int)math.floor(steps);
            int delta = whole + (Hash.ToFloat01(Hash.Hash32(inst.Seed ^ salt ^ 0x51ED270Bu)) < steps - whole ? 1 : 0);
            if (delta == 0)
            {
                return;
            }

            int lo = FoliagePacking.PackScale(MinScale), hi = FoliagePacking.PackScale(MaxScale);
            bool limited = false;
            inst.ScaleX = Step(inst.ScaleX, delta, lo, hi, ref limited);
            inst.ScaleY = Step(inst.ScaleY, delta, lo, hi, ref limited);
            inst.ScaleZ = Step(inst.ScaleZ, delta, lo, hi, ref limited);
            LastScaleLimitHits += limited ? 1 : 0;
        }

        private static byte Step(byte packed, int delta, int lo, int hi, ref bool limited)
        {
            int v = packed + delta;
            if (v > hi || v < lo)
            {
                limited = true;
                v = math.clamp(v, math.min(lo, packed), math.max(hi, packed)); // never pull an outside value inwards
            }

            return (byte)v;
        }

        // Type mask for the selection job; false if no type is allowed at all (an empty, non-null set).
        private bool BuildMask(ICollection<int> types)
        {
            _mask.Clear();
            if (types == null)
            {
                return true;
            }

            int max = -1;
            foreach (int t in types)
            {
                max = math.max(max, t);
            }

            if (max < 0)
            {
                return false;
            }

            _mask.Resize(max + 1, NativeArrayOptions.ClearMemory);
            foreach (int t in types)
            {
                if (t >= 0)
                {
                    _mask[t] = 1;
                }
            }

            return true;
        }

        private bool SelectInTile(FoliageTile tile, in BrushShape shape, bool thin, float strength, uint salt)
        {
            _selected.Clear();
            _weights.Clear();
            if (tile == null || tile.Count == 0)
            {
                return false;
            }

            new FoliageBrushSelectJob
            {
                Instances = tile.Instances, Quantizer = tile.Quantizer, Shape = shape, TypeMask = _mask.AsArray(), Thin = thin, Strength = strength, Salt = salt,
                Indices = _selected, Weights = _weights,
            }.Run();
            return _selected.Length > 0;
        }

        /// <summary>
        /// The instance of <paramref name="types"/> nearest to a ray within <paramref name="radius"/> metres of
        /// <paramref name="near"/> (usually the terrain hit under the mouse). Instances are aimed at half their height.
        /// </summary>
        public bool Pick(FoliageGrid grid, Ray ray, float3 near, float radius, ICollection<int> types, out FoliageSelectionItem item)
        {
            item = default;
            float best = float.MaxValue;
            float3 origin = ray.origin, direction = math.normalizesafe((float3)ray.direction);
            int2 min = grid.WorldToTile(near - radius), max = grid.WorldToTile(near + radius);
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    var coord = new int2(x, z);
                    FoliageTile tile = grid.GetTile(coord);
                    if (tile == null)
                    {
                        continue;
                    }

                    _query.Clear();

                    tile.QuerySphere(near, radius, _query);
                    for (int i = 0; i < _query.Length; i++)
                    {
                        FoliageInstance inst = tile[_query[i]];
                        if (!Matches(types, inst.TypeId))
                        {
                            continue;
                        }

                        float height = inst.GetScale().y;
                        float3 aim = tile.GetPosition(_query[i]) + math.mul(inst.GetRotation(), new float3(0f, 0.5f * height, 0f));
                        float t = math.max(0f, math.dot(aim - origin, direction));
                        float d = math.distance(origin + direction * t, aim);
                        if (d <= math.max(0.5f, 0.5f * height) && d < best)
                        {
                            best = d;
                            item = new FoliageSelectionItem(coord, inst.Seed);
                        }
                    }
                }
            }

            return best < float.MaxValue;
        }

        /// <summary>World position of a selected instance; false if it no longer exists.</summary>
        public static bool TryGetPosition(FoliageGrid grid, FoliageSelectionItem item, out float3 position, out FoliageInstance instance)
        {
            position = default;
            instance = default;
            FoliageTile tile = grid.GetTile(item.Tile);
            int index = tile != null ? tile.IndexOfSeed(item.Seed) : -1;
            if (index < 0)
            {
                return false;
            }

            position = tile.GetPosition(index);
            instance = tile[index];
            return true;
        }

        /// <summary>
        /// Moves and turns the selected instances about <paramref name="pivot"/>: new position = pivot + rotation ·
        /// (position − pivot) + delta; each instance's rotation is turned too. Instances that cross into another tile move
        /// there. <paramref name="items"/> is updated (an instance's seed changes only if the new tile already used it).
        /// </summary>
        /// <returns>Instances moved.</returns>
        public int Transform(FoliageGrid grid, List<FoliageSelectionItem> items, float3 pivot, float3 delta, quaternion rotation, TerrainField snapField = null)
        {
            int moved = 0;
            var leaving = new List<(int Item, FoliageInstance Instance, float3 Position)>();
            foreach (TileGroup group in GroupByTile(items))
            {
                FoliageTile tile = grid.GetTile(group.Tile);
                if (tile == null)
                {
                    continue;
                }

                IndexSeeds(tile);
                _remove.Clear();
                foreach (int itemIndex in group.Items)
                {
                    if (!_bySeed.TryGetValue(items[itemIndex].Seed, out int index))
                    {
                        continue;
                    }

                    FoliageInstance inst = tile[index];
                    float3 p = pivot + math.mul(rotation, tile.GetPosition(index) - pivot) + delta;
                    inst.Rotation = FoliagePacking.PackRotation(math.mul(rotation, inst.GetRotation()));
                    if (snapField != null)
                    {
                        p = Snap(snapField, p, inst.GetNormal());
                    }

                    Recorder?.BeforeTileWrite(grid, group.Tile);
                    if (grid.WorldToTile(p).Equals(group.Tile) && tile.Set(index, inst, p))
                    {
                        moved++;
                        continue;
                    }

                    leaving.Add((itemIndex, inst, p));
                    _remove.Add(index);
                }

                _remove.Sort();
                for (int i = _remove.Count - 1; i >= 0; i--)
                {
                    tile.RemoveAtSwapBack(_remove[i]);
                }

                grid.MarkDirty(group.Tile);
            }

            foreach ((int itemIndex, FoliageInstance inst, float3 p) in leaving)
            {
                Recorder?.BeforeTileWrite(grid, grid.WorldToTile(p));
                FoliageRef r = grid.Add(p, inst);
                if (r.Index >= 0)
                {
                    items[itemIndex] = new FoliageSelectionItem(r.Tile, grid.Get(r).Seed);
                    moved++;
                }
            }

            return moved;
        }

        /// <summary>
        /// Looks up the selected instances that still exist (one pass per tile, not one search per item) and appends their
        /// positions and data.
        /// </summary>
        public void Resolve(FoliageGrid grid, IEnumerable<FoliageSelectionItem> items, List<float3> positions, List<FoliageInstance> instances)
        {
            var list = new List<FoliageSelectionItem>(items);
            foreach (TileGroup group in GroupByTile(list))
            {
                FoliageTile tile = grid.GetTile(group.Tile);
                if (tile == null)
                {
                    continue;
                }

                IndexSeeds(tile);
                foreach (int itemIndex in group.Items)
                {
                    if (_bySeed.TryGetValue(list[itemIndex].Seed, out int index))
                    {
                        positions.Add(tile.GetPosition(index));
                        instances?.Add(tile[index]);
                    }
                }
            }
        }

        /// <summary>Removes the selected instances.</summary>
        /// <returns>Instances removed.</returns>
        public int Delete(FoliageGrid grid, IEnumerable<FoliageSelectionItem> items)
        {
            var list = new List<FoliageSelectionItem>(items);
            int removed = 0;
            foreach (TileGroup group in GroupByTile(list))
            {
                FoliageTile tile = grid.GetTile(group.Tile);
                if (tile == null)
                {
                    continue;
                }

                IndexSeeds(tile);
                _remove.Clear();
                foreach (int itemIndex in group.Items)
                {
                    if (_bySeed.TryGetValue(list[itemIndex].Seed, out int index))
                    {
                        _remove.Add(index);
                    }
                }

                if (_remove.Count == 0)
                {
                    continue;
                }

                Recorder?.BeforeTileWrite(grid, group.Tile);
                _remove.Sort();
                for (int i = _remove.Count - 1; i >= 0; i--)
                {
                    tile.RemoveAtSwapBack(_remove[i]);
                }

                grid.MarkDirty(group.Tile);
                removed += _remove.Count;
            }

            return removed;
        }

        /// <summary>Frees native memory.</summary>
        public void Dispose()
        {
            _candidates.Dispose();
            _existing.Dispose();
            _seeds.Dispose();
            _accepted.Dispose();
            _query.Dispose();
            _positions.Dispose();
            _selected.Dispose();
            _weights.Dispose();
            _mask.Dispose();
            _instances.Dispose();
            _tilePositions.Dispose();
            _tileInstances.Dispose();
            _bricks.Dispose();
            _blocks.Dispose();
            _exclusions.Dispose();
            _region.Dispose();
            _raycaster.Dispose();
            _scope.UntrackContainer(_token);
            _scope.Dispose();
        }

        private struct TileGroup
        {
            public int2 Tile;
            public List<int> Items;
        }

        private static List<TileGroup> GroupByTile(List<FoliageSelectionItem> items)
        {
            var map = new Dictionary<int2, List<int>>();
            for (int i = 0; i < items.Count; i++)
            {
                if (!map.TryGetValue(items[i].Tile, out List<int> list))
                {
                    map.Add(items[i].Tile, list = new List<int>());
                }

                list.Add(i);
            }

            var groups = new List<TileGroup>(map.Count);
            foreach (KeyValuePair<int2, List<int>> pair in map)
            {
                groups.Add(new TileGroup { Tile = pair.Key, Items = pair.Value });
            }

            return groups;
        }

        private void IndexSeeds(FoliageTile tile)
        {
            _bySeed.Clear();
            NativeArray<FoliageInstance> instances = tile.Instances;
            for (int i = 0; i < instances.Length; i++)
            {
                _bySeed[instances[i].Seed] = i;
            }
        }

        private float3 Snap(TerrainField field, float3 p, float3 normal)
        {
            float3 n = math.normalizesafe(normal, new float3(0f, 1f, 0f));
            return _raycaster.Raycast(field, p + n * 2f, -n, 6f, out FieldHit hit) ? hit.Position : p;
        }

        private int Place(FoliageGrid grid, in FoliageBrushType bt)
        {
            FoliageType type = bt.Type;
            int variants = math.min(type.Variants.Count, FoliageInstance.MaxVariants);
            var weights = new NativeArray<float>(variants, Allocator.TempJob);
            var variations = new NativeArray<TransformVariation>(variants, Allocator.TempJob);
            try
            {
                for (int i = 0; i < variants; i++)
                {
                    weights[i] = type.Variants[i] != null ? type.Variants[i].Weight : 0f;
                    TransformVariation v = type.VariationFor(i);
                    v.AlignToNormal = bt.AlignToSurface;
                    v.PositionJitter = 0f; // the candidate grid is already jittered
                    if (bt.OverrideScale)
                    {
                        v.ScaleRange = bt.ScaleRange;
                    }

                    variations[i] = v;
                }

                _positions.Clear();
                _instances.Clear();
                new FoliagePlaceJob
                {
                    Candidates = _candidates.AsArray(), Accepted = _accepted.AsArray(), VariantWeights = weights, Variations = variations, TypeId = bt.TypeId,
                    Positions = _positions, Instances = _instances,
                }.Run();
            }
            finally
            {
                weights.Dispose();
                variations.Dispose();
            }

            // Bulk add per tile: bucket the outputs by tile (a dab touches a few tiles, a region scatter many).
            int added = 0;
            _tiles.Clear();
            _tileBucket.Clear();
            _bucketCounts.Clear();
            var bucketOf = new int[_positions.Length];
            for (int i = 0; i < _positions.Length; i++)
            {
                int2 t = grid.WorldToTile(_positions[i]);
                if (!_tileBucket.TryGetValue(t, out int b))
                {
                    b = _tiles.Count;
                    _tileBucket.Add(t, b);
                    _tiles.Add(t);
                    _bucketCounts.Add(0);
                }

                bucketOf[i] = b;
                _bucketCounts[b]++;
            }

            var order = new int[_positions.Length];
            var start = new int[_tiles.Count + 1];
            for (int b = 0; b < _tiles.Count; b++)
            {
                start[b + 1] = start[b] + _bucketCounts[b];
            }

            var fill = (int[])start.Clone();
            for (int i = 0; i < _positions.Length; i++)
            {
                order[fill[bucketOf[i]]++] = i;
            }

            for (int b = 0; b < _tiles.Count; b++)
            {
                int2 t = _tiles[b];
                _tilePositions.Clear();
                _tileInstances.Clear();
                for (int j = start[b]; j < start[b + 1]; j++)
                {
                    _tilePositions.Add(_positions[order[j]]);
                    _tileInstances.Add(_instances[order[j]]);
                }

                Recorder?.BeforeTileWrite(grid, t);
                int n = grid.GetOrCreateTile(t).AddRange(_tilePositions.AsArray(), _tileInstances.AsArray());
                if (n > 0)
                {
                    grid.MarkDirty(t);
                }

                added += n;
            }

            return added;
        }

        private void Gather(FoliageGrid grid, float3 min, float3 max, int typeId)
        {
            _existing.Clear();
            _seeds.Clear();
            int2 tmin = grid.WorldToTile(min), tmax = grid.WorldToTile(max);
            int total = 0;
            for (int z = tmin.y; z <= tmax.y; z++)
            {
                for (int x = tmin.x; x <= tmax.x; x++)
                {
                    total += grid.GetTile(new int2(x, z))?.Count ?? 0;
                }
            }

            if (_seeds.Capacity < total)
            {
                _seeds.Capacity = total;
            }

            for (int z = tmin.y; z <= tmax.y; z++)
            {
                for (int x = tmin.x; x <= tmax.x; x++)
                {
                    FoliageTile tile = grid.GetTile(new int2(x, z));
                    if (tile != null && tile.Count > 0)
                    {
                        new FoliageGatherJob { Instances = tile.Instances, Quantizer = tile.Quantizer, Min = min, Max = max, TypeId = typeId, Positions = _existing, Seeds = _seeds }.Run();
                    }
                }
            }
        }

        private static void ForTiles(FoliageGrid grid, in BrushShape shape, out int2 min, out int2 max)
        {
            Aabb b = shape.WorldBounds;
            min = grid.WorldToTile(b.Min);
            max = grid.WorldToTile(b.Max);
        }

        private void Record(FoliageGrid grid, int2 coord, ref bool recorded)
        {
            if (!recorded)
            {
                Recorder?.BeforeTileWrite(grid, coord);
                recorded = true;
            }
        }

        private static bool Matches(ICollection<int> types, int typeId) => types == null || types.Contains(typeId);


        private void UpdateTracking()
        {
            long bytes = (long)_candidates.Capacity * 32 + _existing.Capacity * 12L + _accepted.Capacity * 4L + _query.Capacity * 4L + _seeds.Capacity * 8L +
                         (_positions.Capacity + _tilePositions.Capacity) * 12L + (_instances.Capacity + _tileInstances.Capacity) * (long)FoliageInstance.Size;
            _scope.UpdateContainer(_token, bytes);
        }
    }
}
