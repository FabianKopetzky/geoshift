using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Foliage;
using Unity.Collections;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// Bakes the world's foliage (T-23, CH-05) into one <see cref="FoliageBlob"/> per chunk under
    /// <see cref="BakeLayers.Foliage"/>, with <see cref="FoliageChunkBaker"/>. Instances of types without an asset, or not
    /// registered in the world, are left out. Encoding a chunk takes well under a millisecond, so it runs in one slot on the main thread.
    /// </summary>
    public sealed class FoliageBakeStep : IBakeStep
    {
        private FoliageChunkBaker _baker;
        private ChunkCoord _chunk;
        private bool _busy;

        /// <inheritdoc/>
        public int LayerId => BakeLayers.Foliage;

        /// <inheritdoc/>
        public string Name => "Foliage";

        /// <inheritdoc/>
        public int SlotCount => 1;

        /// <inheritdoc/>
        public void Prepare(BakeContext context, Dictionary<ChunkCoord, ulong> chunkHashes)
        {
            _baker?.Dispose();
            _baker = new FoliageChunkBaker(context.Grid);
            FoliageGrid foliage = context.Foliage;
            if (foliage == null)
            {
                return;
            }

            _baker.Prepare(foliage, TypeRemap(foliage.Types, context.FoliageTypes));
            foreach (ChunkCoord chunk in _baker.Chunks)
            {
                chunkHashes[chunk] = _baker.ChunkHash(chunk);
            }
        }

        /// <summary>
        /// Maps the grid's type IDs to the world's registered type indices (the IDs runtime blobs use); -1 for types
        /// that have no asset or are not registered. Without a registry the grid's IDs are kept for types with an asset.
        /// </summary>
        public static int[] TypeRemap(FoliageTypeTable table, IReadOnlyList<FoliageType> registered)
        {
            var remap = new int[table.Count];
            for (int id = 0; id < remap.Length; id++)
            {
                FoliageType type = table.TypeOf(id);
                remap[id] = type == null ? -1 : registered == null ? id : IndexOf(registered, type);
            }

            return remap;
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

        private static int IndexOf(IReadOnlyList<FoliageType> list, FoliageType type)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == type)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _baker?.Dispose();
            _baker = null;
        }
    }
}
