using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Zones;
using Unity.Collections;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// Copies the world's zones (T-34, ZN-06) into the archive as one always-resident section: the whole
    /// <see cref="ZoneSet"/> (zones and schema snapshot) LZ4-compressed under <see cref="BakeLayers.Zones"/> at chunk
    /// (0, 0). The runtime reads it when the world loads, independent of streaming. A world without zones gets no section.
    /// </summary>
    public sealed class ZoneBakeStep : IBakeStep
    {
        private ZoneSet _zones;
        private NativeArray<byte> _output;
        private ChunkCoord _chunk;
        private bool _busy;

        /// <inheritdoc/>
        public int LayerId => BakeLayers.Zones;

        /// <inheritdoc/>
        public string Name => "Zones";

        /// <inheritdoc/>
        public int SlotCount => 1;

        /// <inheritdoc/>
        public void Prepare(BakeContext context, Dictionary<ChunkCoord, ulong> chunkHashes)
        {
            _zones = context.Zones;
            if (_zones != null && _zones.Zones.Count > 0)
            {
                chunkHashes[ZoneArchive.Key] = _zones.ContentHash();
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
            byte[] blob = ZoneArchive.Compress(_zones, out int raw);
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
