using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Maps;
using Unity.Collections;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// Copies the authored map markers (T-37, MM-04) into the archive as one always-resident section: the whole
    /// <see cref="MapMarkerSet"/> LZ4-compressed under <see cref="BakeLayers.Markers"/> at chunk
    /// (0, 0). The runtime reads it when the world loads. A world without markers gets no section.
    /// </summary>
    public sealed class MarkerBakeStep : IBakeStep
    {
        private MapMarkerSet _markers;
        private NativeArray<byte> _output;
        private ChunkCoord _chunk;
        private bool _busy;

        /// <inheritdoc/>
        public int LayerId => BakeLayers.Markers;

        /// <inheritdoc/>
        public string Name => "Markers";

        /// <inheritdoc/>
        public int SlotCount => 1;

        /// <inheritdoc/>
        public void Prepare(BakeContext context, Dictionary<ChunkCoord, ulong> chunkHashes)
        {
            _markers = context.Markers;
            if (_markers != null && _markers.Markers.Count > 0)
            {
                chunkHashes[MarkerArchive.Key] = _markers.ContentHash();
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
            byte[] blob = MarkerArchive.Compress(_markers, out int raw);
            if (_output.IsCreated)
            {
                _output.Dispose();
            }

            _output = new NativeArray<byte>(blob, Allocator.Persistent);
            stats = new ChunkBakeStats { RawBytes = raw, CompressedBytes = blob.Length };
            return _output;
        }

        /// <inheritdoc/>
        public void Cancel() => _busy = false;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (_output.IsCreated)
            {
                _output.Dispose();
            }
        }
    }
}
