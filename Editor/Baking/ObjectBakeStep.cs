using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Objects;
using Unity.Collections;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// Bakes the world's placed objects (T-29, CH-05) into one <see cref="ObjectBlob"/> per chunk under
    /// <see cref="BakeLayers.Objects"/> with <see cref="ObjectChunkBaker"/>: each object goes to every chunk its bounds
    /// overlap, Merged objects are combined per material. Reads mesh data, so it runs in one slot on the main thread.
    /// </summary>
    public sealed class ObjectBakeStep : IBakeStep
    {
        private ObjectChunkBaker _baker;
        private ChunkCoord _chunk;
        private bool _busy;

        /// <inheritdoc/>
        public int LayerId => BakeLayers.Objects;

        /// <inheritdoc/>
        public string Name => "Objects";

        /// <inheritdoc/>
        public int SlotCount => 1;

        /// <inheritdoc/>
        public void Prepare(BakeContext context, Dictionary<ChunkCoord, ulong> chunkHashes)
        {
            _baker?.Dispose();
            _baker = new ObjectChunkBaker(context.Grid);
            if (context.Objects == null)
            {
                return;
            }

            _baker.Prepare(context.Objects);
            foreach (ChunkCoord chunk in _baker.Chunks)
            {
                chunkHashes[chunk] = _baker.ChunkHash(chunk);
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
            return _baker.Bake(_chunk, out stats);
        }

        /// <inheritdoc/>
        public void Cancel() => _busy = false;

        /// <inheritdoc/>
        public void Dispose()
        {
            _baker?.Dispose();
            _baker = null;
        }
    }
}
