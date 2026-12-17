using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming.Instancing;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// Draws the authoring foliage (<see cref="AuthoringContext.Foliage"/>) in the Scene view and in Play Mode through the
    /// same <see cref="InstanceBatchRenderer"/> as streamed foliage (T-24). Each foliage tile is one allocation; a tile is
    /// re-uploaded when its <see cref="FoliageTile.Version"/> changes (painting), tiles beyond the largest draw distance
    /// are dropped. Attached to the world as a service, so it lives and dies with the loaded world.
    /// </summary>
    public sealed class EditorFoliageView : IDisposable
    {
        /// <summary>Most milliseconds spent uploading changed tiles per update (at least one tile is uploaded).</summary>
        public const double UploadBudgetMilliseconds = 8.0;

        private readonly AuthoringContext _context;
        private readonly InstanceBatchRenderer _renderer;
        private readonly FoliageRenderSet _set;
        private readonly Dictionary<int2, TileState> _tiles = new Dictionary<int2, TileState>();
        private readonly List<int2> _scratch = new List<int2>(64);
        private readonly List<FoliageType> _types = new List<FoliageType>();
        private NativeList<InstanceCullData> _cull;
        private NativeList<PackedMatrix> _matrices;
        private NativeList<float4> _tints;
        private NativeArray<float> _range;
        private long _typeSignature = long.MinValue;
        private bool _visible = true;

        private sealed class TileState
        {
            public int Version = -1;
            public int SetVersion = -1;
            public int Allocation = -1;
        }

        /// <summary>Creates the view of a world's authoring foliage.</summary>
        public EditorFoliageView(AuthoringContext context)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _renderer = new InstanceBatchRenderer(16384);
            WorldResources resources = WorldResources.Load();
            _set = new FoliageRenderSet(_renderer, resources != null ? resources.FoliageShader : null);
            _cull = new NativeList<InstanceCullData>(4096, Allocator.Persistent);
            _matrices = new NativeList<PackedMatrix>(4096, Allocator.Persistent);
            _tints = new NativeList<float4>(4096, Allocator.Persistent);
            _range = new NativeArray<float>(2, Allocator.Persistent);
        }

        /// <summary>The renderer (statistics: drawn instances, draw commands).</summary>
        public InstanceBatchRenderer Renderer => _renderer;

        /// <summary>The draw groups of the world's foliage types.</summary>
        public FoliageRenderSet RenderSet => _set;

        /// <summary>Tiles currently uploaded.</summary>
        public int UploadedTileCount { get; private set; }

        /// <summary>Tile uploads so far (tests check that unchanged tiles are not re-uploaded).</summary>
        public int TotalUploads { get; private set; }

        /// <summary>
        /// False while the user hid the foliage layer (Foliage tab or View overlay, editor only). The host combines it with
        /// the Streaming Preview into <see cref="Visible"/>.
        /// </summary>
        public bool LayerVisible { get; set; } = true;

        /// <summary>False hides all foliage (the Streaming Preview shows the baked world instead).</summary>
        public bool Visible
        {
            get => _visible;
            set
            {
                if (_visible == value)
                {
                    return;
                }

                _visible = value;
                if (!value)
                {
                    FreeAll();
                }
            }
        }

        /// <summary>
        /// Rebuilds draw groups when foliage types changed, uploads changed tiles near <paramref name="viewer"/> and drops
        /// far ones. Returns true if anything visible changed (the caller repaints).
        /// </summary>
        public bool Update(float3 viewer)
        {
            _renderer.Update();
            if (!_visible)
            {
                return false;
            }

            bool changed = SyncTypes();
            FoliageGrid grid = _context.Foliage;
            float reach = _set.MaxDrawDistance + grid.TileSize * 0.75f;
            var clock = System.Diagnostics.Stopwatch.StartNew();

            // Tiles that were removed from the grid.
            _scratch.Clear();
            foreach (KeyValuePair<int2, TileState> pair in _tiles)
            {
                if (grid.GetTile(pair.Key) == null)
                {
                    _scratch.Add(pair.Key);
                }
            }

            foreach (int2 key in _scratch)
            {
                Free(_tiles[key]);
                _tiles.Remove(key);
                changed = true;
            }

            foreach (int2 coord in grid.Tiles)
            {
                FoliageTile tile = grid.GetTile(coord);
                float2 center = ((float2)coord + 0.5f) * grid.TileSize;
                bool near = math.distance(center, viewer.xz) <= reach && tile.Count > 0;
                if (!_tiles.TryGetValue(coord, out TileState state))
                {
                    if (!near)
                    {
                        continue;
                    }

                    state = new TileState();
                    _tiles.Add(coord, state);
                }

                if (!near)
                {
                    if (state.Allocation >= 0)
                    {
                        Free(state);
                        changed = true;
                    }

                    state.Version = -1;
                    continue;
                }

                if (state.Version == tile.Version && state.SetVersion == _set.Version)
                {
                    continue;
                }

                if (TotalUploads > 0 && clock.Elapsed.TotalMilliseconds > UploadBudgetMilliseconds)
                {
                    continue; // the rest next update
                }

                Upload(tile, state);
                changed = true;
            }

            return changed;
        }

        /// <summary>Applies runtime-style settings (density, draw distances) to the editor view.</summary>
        public void ApplySettings(in FoliageSettings settings) => _set.Apply(settings);

        /// <summary>Frees the renderer and its native memory.</summary>
        public void Dispose()
        {
            FreeAll();
            _set.Dispose();
            _renderer.Dispose();
            _cull.Dispose();
            _matrices.Dispose();
            _tints.Dispose();
            _range.Dispose();
        }

        private bool SyncTypes()
        {
            FoliageTypeTable table = _context.Foliage.Types;
            long signature = table.Count;
            for (int i = 0; i < table.Count; i++)
            {
                FoliageType type = table.TypeOf(i);
                signature = signature * 31 + (type != null ? type.GetHashCode() * 7919L + type.Revision : 0);
            }

            if (signature == _typeSignature)
            {
                return false;
            }

            _typeSignature = signature;
            _types.Clear();
            for (int i = 0; i < table.Count; i++)
            {
                _types.Add(table.TypeOf(i));
            }

            _set.Build(_types);
            return true;
        }

        private void Upload(FoliageTile tile, TileState state)
        {
            _cull.Clear();
            _matrices.Clear();
            _tints.Clear();
            new FoliageConvertJob
            {
                Instances = tile.Instances, Quantizer = tile.Quantizer, GroupOf = _set.GroupOf, Info = _set.Info, GroupDistance = _set.GroupDrawDistance,
                Cutoff = -1f, Cull = _cull, Matrices = _matrices, Tints = _tints, Range = _range,
            }.Run();
            if (_cull.Length == 0)
            {
                Free(state);
            }
            else
            {
                // Edits resize the tile's allocation in place; Write then uploads only the pages that changed.
                if (state.Allocation >= 0)
                {
                    _renderer.Resize(state.Allocation, _cull.Length);
                }
                else
                {
                    state.Allocation = _renderer.Allocate(_cull.Length);
                    UploadedTileCount++;
                }

                _renderer.Write(state.Allocation, _cull.AsArray(), _matrices.AsArray(), _tints.AsArray());
            }

            state.Version = tile.Version;
            state.SetVersion = _set.Version;
            TotalUploads++;
        }

        private void Free(TileState state)
        {
            if (state.Allocation >= 0)
            {
                _renderer.Free(state.Allocation);
                state.Allocation = -1;
                UploadedTileCount--;
            }
        }

        private void FreeAll()
        {
            foreach (TileState state in _tiles.Values)
            {
                Free(state);
            }

            _tiles.Clear();
        }
    }
}
