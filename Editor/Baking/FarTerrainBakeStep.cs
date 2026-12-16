using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// Bakes the distant terrain proxy (T-20, TC-13): one merged ultra-coarse mesh per far tile, under
    /// <see cref="BakeLayers.FarTerrain"/>. The "chunk" coordinates of this step are far tile coordinates.
    /// </summary>
    public sealed class FarTerrainBakeStep : IBakeStep
    {
        private readonly int _slotCount;
        private readonly int _tileChunks;
        private FarTileBaker _baker;
        private Dictionary<int2, ChunkSummary> _summaries;
        private BakeContext _context;

        /// <summary>Creates the step for far tiles of <paramref name="tileChunks"/> × tileChunks chunks.</summary>
        public FarTerrainBakeStep(int tileChunks = FarTileSettings.DefaultTileChunks, int slotCount = 2)
        {
            _tileChunks = math.clamp(math.ceilpow2(math.max(1, tileChunks)), 1, 32);
            _slotCount = math.max(1, slotCount);
        }

        /// <inheritdoc/>
        public int LayerId => BakeLayers.FarTerrain(_tileChunks);

        /// <inheritdoc/>
        public string Name => "Distant terrain";

        /// <inheritdoc/>
        public int SlotCount => _slotCount;

        /// <inheritdoc/>
        public void Prepare(BakeContext context, Dictionary<ChunkCoord, ulong> chunkHashes)
        {
            DisposeData();
            _context = context;
            _baker = new FarTileBaker(FarTileSettings.Create(context.Grid, _tileChunks, rock: context.Rock), _slotCount);
            _summaries = _baker.SummarizeTiles(context.Field, context.Extent);
            ulong settings = _baker.SettingsHash();
            foreach (KeyValuePair<int2, ChunkSummary> tile in _summaries)
            {
                chunkHashes[new ChunkCoord(tile.Key)] = _baker.TileHash(tile.Value, tile.Key, settings);
            }
        }

        /// <inheritdoc/>
        public bool IsFree(int slot) => _baker.IsFree(slot);

        /// <inheritdoc/>
        public bool IsCompleted(int slot) => _baker.IsCompleted(slot);

        /// <inheritdoc/>
        public void Schedule(int slot, ChunkCoord chunk) =>
            _baker.Schedule(slot, _context.Field.Snapshot, _context.Extent, chunk.Value, _summaries[chunk.Value]);

        /// <inheritdoc/>
        public ChunkCoord SlotChunk(int slot) => new ChunkCoord(_baker.TileOfSlot(slot));

        /// <inheritdoc/>
        public NativeArray<byte> Complete(int slot, out ChunkBakeStats stats) => _baker.Complete(slot, out stats);

        /// <inheritdoc/>
        public void Cancel() => _baker?.CompleteAll();

        /// <inheritdoc/>
        public void Dispose() => DisposeData();

        private void DisposeData()
        {
            _baker?.Dispose();
            _baker = null;
            _summaries = null;
        }
    }
}
