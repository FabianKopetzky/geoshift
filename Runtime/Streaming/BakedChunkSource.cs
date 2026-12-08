using System;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.IO.LowLevel.Unsafe;
using Unity.Jobs;

namespace LowPolyWorldbuilder.Streaming
{
    /// <summary>State of a <see cref="ChunkReadRequest"/>.</summary>
    public enum ChunkReadStatus
    {
        /// <summary>Not started, or finished and recycled.</summary>
        Idle,

        /// <summary>Disk read and decompression are running on worker threads.</summary>
        Reading,

        /// <summary><see cref="ChunkReadRequest.Raw"/> holds the decompressed blob.</summary>
        Ready,

        /// <summary>The read or the decompression failed.</summary>
        Failed,
    }

    /// <summary>
    /// A reusable request for one chunk blob: compressed and decompressed buffers plus the in-flight IO and job
    /// handles. Owned by a layer and reused for many chunks, so streaming allocates nothing after warm-up.
    /// </summary>
    public sealed class ChunkReadRequest : IDisposable
    {
        internal NativeList<byte> Compressed;
        internal NativeArray<ReadCommand> Command;
        internal NativeArray<int> Result;
        internal ReadHandle Handle;
        internal bool HasHandle;

        /// <summary>Allocates the buffers.</summary>
        public ChunkReadRequest()
        {
            Compressed = new NativeList<byte>(1 << 15, Allocator.Persistent);
            Raw = new NativeList<byte>(1 << 16, Allocator.Persistent);
            Command = new NativeArray<ReadCommand>(1, Allocator.Persistent);
            Result = new NativeArray<int>(1, Allocator.Persistent);
        }

        /// <summary>The chunk being read.</summary>
        public ChunkCoord Chunk { get; internal set; }

        /// <summary>The layer being read.</summary>
        public int Layer { get; internal set; }

        /// <summary>Status.</summary>
        public ChunkReadStatus Status { get; internal set; }

        /// <summary>The decompressed blob (valid when <see cref="Status"/> is <see cref="ChunkReadStatus.Ready"/>).</summary>
        public NativeList<byte> Raw;

        /// <summary>Completes after the read and the decompression; schedule decode jobs after it.</summary>
        public JobHandle Job { get; internal set; }

        /// <summary>Frees the buffers. The request must not be in flight.</summary>
        public void Dispose()
        {
            Job.Complete();
            if (HasHandle)
            {
                Handle.Dispose();
                HasHandle = false;
            }

            if (Compressed.IsCreated)
            {
                Compressed.Dispose();
                Raw.Dispose();
                Command.Dispose();
                Result.Dispose();
            }
        }
    }

    /// <summary>
    /// Supplies chunk blobs to layers (Implementation Tickets 3.4). <see cref="BakedChunkSource"/> reads the baked
    /// archive; a live source for the editor scene view can implement the same interface later.
    /// </summary>
    /// <remarks>Requests are polled instead of awaited, so a load costs no allocation (DECISIONS.md T17-2).</remarks>
    public interface IChunkSource : IDisposable
    {
        /// <summary>The chunk grid of the source.</summary>
        ChunkGrid Grid { get; }

        /// <summary>True if the source has data for a chunk and layer.</summary>
        bool HasChunk(ChunkCoord chunk, int layer);

        /// <summary>
        /// Starts reading a chunk's blob into <paramref name="request"/> (which must be idle). Returns the job that
        /// completes when <see cref="ChunkReadRequest.Raw"/> is filled, so callers can chain their decode jobs.
        /// </summary>
        JobHandle BeginRead(ChunkReadRequest request, ChunkCoord chunk, int layer);

        /// <summary>
        /// Finishes a request whose <see cref="ChunkReadRequest.Job"/> has completed: checks the result, releases the IO
        /// handle and sets <see cref="ChunkReadRequest.Status"/> to Ready or Failed.
        /// </summary>
        void EndRead(ChunkReadRequest request);

        /// <summary>Asks an in-flight read to stop early. Call <see cref="EndRead"/> once its job has completed.</summary>
        void Cancel(ChunkReadRequest request);
    }

    /// <summary>
    /// Reads chunk blobs from a <see cref="ChunkArchive"/> with <see cref="AsyncReadManager"/> (worker-thread IO into
    /// native memory) and decompresses them in a Burst job chained to the read (RT-13). Nothing runs on the main thread
    /// except scheduling.
    /// </summary>
    public sealed unsafe class BakedChunkSource : IChunkSource
    {
        private FileHandle _file;
        private bool _disposed;

        /// <summary>Opens the archive's file for async reads.</summary>
        public BakedChunkSource(ChunkArchive archive)
        {
            Archive = archive ?? throw new ArgumentNullException(nameof(archive));
            _file = AsyncReadManager.OpenFileAsync(archive.Path);
        }

        /// <summary>The archive.</summary>
        public ChunkArchive Archive { get; }

        /// <inheritdoc/>
        public ChunkGrid Grid => Archive.Grid;

        /// <inheritdoc/>
        public bool HasChunk(ChunkCoord chunk, int layer) => Archive.Contains(chunk, layer);

        /// <inheritdoc/>
        public JobHandle BeginRead(ChunkReadRequest request, ChunkCoord chunk, int layer)
        {
            if (request.Status == ChunkReadStatus.Reading)
            {
                throw new InvalidOperationException("The request is still in flight.");
            }

            request.Chunk = chunk;
            request.Layer = layer;
            if (_disposed || !Archive.TryGetEntry(chunk, layer, out ChunkArchiveEntry entry))
            {
                request.Status = ChunkReadStatus.Failed;
                request.Job = default;
                return default;
            }

            request.Compressed.ResizeUninitialized(entry.Length);
            request.Raw.ResizeUninitialized(entry.RawLength);
            request.Command[0] = new ReadCommand { Buffer = request.Compressed.GetUnsafePtr(), Offset = entry.Offset, Size = entry.Length };
            var commands = new ReadCommandArray { ReadCommands = (ReadCommand*)request.Command.GetUnsafePtr(), CommandCount = 1 };
            request.Handle = AsyncReadManager.Read(_file, commands);
            request.HasHandle = true;
            request.Status = ChunkReadStatus.Reading;
            request.Job = new DecompressJob
            {
                Source = request.Compressed.GetUnsafePtr(),
                SourceLength = entry.Length,
                Destination = request.Raw.GetUnsafePtr(),
                DestinationLength = entry.RawLength,
                Result = request.Result,
            }.Schedule(request.Handle.JobHandle);
            return request.Job;
        }

        /// <inheritdoc/>
        public void EndRead(ChunkReadRequest request)
        {
            if (request.Status != ChunkReadStatus.Reading)
            {
                return;
            }

            request.Job.Complete();
            bool ok = request.HasHandle && request.Handle.Status == ReadStatus.Complete && request.Result[0] == request.Raw.Length;
            if (request.HasHandle)
            {
                request.Handle.Dispose();
                request.HasHandle = false;
            }

            request.Status = ok ? ChunkReadStatus.Ready : ChunkReadStatus.Failed;
        }

        /// <inheritdoc/>
        public void Cancel(ChunkReadRequest request)
        {
            if (request.HasHandle && request.Handle.IsValid() && request.Handle.Status == ReadStatus.InProgress)
            {
                request.Handle.Cancel();
            }
        }

        /// <summary>Closes the file. Requests must have ended.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_file.IsValid())
            {
                _file.Close().Complete();
            }
        }

        [BurstCompile]
        private struct DecompressJob : IJob
        {
            [NativeDisableUnsafePtrRestriction] public byte* Source;
            public int SourceLength;
            [NativeDisableUnsafePtrRestriction] public byte* Destination;
            public int DestinationLength;
            public NativeArray<int> Result;

            public void Execute()
            {
                // A cancelled or failed read leaves garbage; the length check in Lz4 and EndRead catch it.
                Result[0] = Lz4.Decompress(Source, SourceLength, Destination, DestinationLength);
            }
        }
    }
}
