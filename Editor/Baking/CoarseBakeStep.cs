using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// Bakes the coarse surface lookup (T-33, TC-40) under <see cref="BakeLayers.Coarse"/>: per chunk, the top surface
    /// height on a 4 m grid and each cell's dominant material, with <see cref="CoarseChunkBaker"/>. A Burst job per chunk,
    /// run in one slot.
    /// </summary>
    public sealed class CoarseBakeStep : IBakeStep
    {
        private readonly float _cellSize;
        private NativeParallelHashMap<int2, ChunkSummary> _summaries;
        private NativeList<byte> _output;
        private BakeContext _context;
        private ChunkCoord _chunk;
        private bool _busy;

        /// <summary>Creates the step with a cell size in metres (default 4).</summary>
        public CoarseBakeStep(float cellSize = CoarseChunkBaker.DefaultCellSize)
        {
            _cellSize = math.max(0.5f, cellSize);
        }

        /// <inheritdoc/>
        public int LayerId => BakeLayers.Coarse;

        /// <inheritdoc/>
        public string Name => "Coarse lookup";

        /// <inheritdoc/>
        public int SlotCount => 1;

        /// <inheritdoc/>
        public void Prepare(BakeContext context, Dictionary<ChunkCoord, ulong> chunkHashes)
        {
            DisposeData();
            _context = context;
            _output = new NativeList<byte>(4096, Allocator.Persistent);
            _summaries = TerrainChunkBaker.SummarizeChunks(context.Field, context.Grid, Allocator.Persistent);
            using (NativeArray<int2> keys = _summaries.GetKeyArray(Allocator.Temp))
            {
                foreach (int2 chunk in keys)
                {
                    chunkHashes[new ChunkCoord(chunk)] = CoarseChunkBaker.ChunkHash(context.Field, context.Grid, _summaries[chunk], chunk, context.Extent, _cellSize);
                }
            }
        }

        /// <inheritdoc/>
        public bool IsFree(int slot) => !_busy;

        /// <inheritdoc/>
        public bool IsCompleted(int slot) => _busy;

        /// <inheritdoc/>
        public void Schedule(int slot, ChunkCoord chunk)
        {
            _chunk = chunk;
            _busy = true;
        }

        /// <inheritdoc/>
        public ChunkCoord SlotChunk(int slot) => _chunk;

        /// <inheritdoc/>
        public NativeArray<byte> Complete(int slot, out ChunkBakeStats stats)
        {
            _busy = false;
            CoarseChunkBaker.Bake(_context.Field.Snapshot, _context.Grid, _context.Extent, _chunk.Value, _summaries[_chunk.Value], _cellSize, _output, out stats);
            return _output.AsArray();
        }

        /// <inheritdoc/>
        public void Cancel() => _busy = false;

        /// <inheritdoc/>
        public void Dispose() => DisposeData();

        private void DisposeData()
        {
            if (_summaries.IsCreated)
            {
                _summaries.Dispose();
            }

            if (_output.IsCreated)
            {
                _output.Dispose();
            }
        }
    }
}
