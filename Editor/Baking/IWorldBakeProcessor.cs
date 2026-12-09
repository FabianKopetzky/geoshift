using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>One chunk the bake just wrote, as a <see cref="IWorldBakeProcessor"/> sees it.</summary>
    public readonly struct ChunkBakeReport
    {
        /// <summary>Creates a report.</summary>
        public ChunkBakeReport(BakeContext context, string stepName, int layer, ChunkCoord chunk, in ChunkBakeStats stats, NativeArray<byte>.ReadOnly blob)
        {
            Context = context;
            StepName = stepName;
            Layer = layer;
            Chunk = chunk;
            Stats = stats;
            Blob = blob;
        }

        /// <summary>The bake's inputs (field, extent, grid, settings). Read only.</summary>
        public BakeContext Context { get; }

        /// <summary>Name of the bake step (for example "Terrain" or "Terrain LOD2").</summary>
        public string StepName { get; }

        /// <summary>Archive layer of the data (<see cref="BakeLayers"/>).</summary>
        public int Layer { get; }

        /// <summary>The chunk (or far tile for the distant terrain layer).</summary>
        public ChunkCoord Chunk { get; }

        /// <summary>Sections, vertices, triangles and sizes of the chunk's data.</summary>
        public ChunkBakeStats Stats { get; }

        /// <summary>The compressed blob written to the cache (empty for a chunk without data). Valid during the call only.</summary>
        public NativeArray<byte>.ReadOnly Blob { get; }
    }

    /// <summary>
    /// A custom bake processor (BK-08): called when a bake starts, for every chunk it (re)bakes and when it ends. Use it to
    /// collect statistics, validate content or write side data next to the bake cache.
    /// </summary>
    /// <remarks>
    /// Any class implementing this interface with a parameterless constructor is found automatically (one instance per
    /// bake) and runs when <see cref="IsActive"/> returns true. Calls come on the main thread in a deterministic order.
    /// An exception is logged and does not stop the bake. Only changed chunks are reported (incremental bake).
    /// A sample, <c>ChunkStatisticsBakeProcessor</c>, ships under <c>Samples/BakeProcessors</c>.
    /// </remarks>
    public interface IWorldBakeProcessor
    {
        /// <summary>True if the processor should run for this bake.</summary>
        bool IsActive(BakeContext context);

        /// <summary>The bake starts; <paramref name="statistics"/> fills while it runs.</summary>
        void OnBakeStarted(BakeContext context, BakeStatistics statistics);

        /// <summary>A chunk was baked and written to the cache.</summary>
        void OnChunkBaked(in ChunkBakeReport report);

        /// <summary>The bake finished (or was cancelled: <see cref="BakeStatistics.Cancelled"/>).</summary>
        void OnBakeFinished(BakeContext context, BakeStatistics statistics);
    }

    /// <summary>Finds and creates the <see cref="IWorldBakeProcessor"/>s of the project.</summary>
    public static class WorldBakeProcessors
    {
        /// <summary>A new instance of every processor active for <paramref name="context"/>, sorted by type name.</summary>
        public static List<IWorldBakeProcessor> CreateActive(BakeContext context)
        {
            var result = new List<IWorldBakeProcessor>();
            var types = new List<Type>(TypeCache.GetTypesDerivedFrom<IWorldBakeProcessor>());
            types.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
            foreach (Type type in types)
            {
                if (type.IsAbstract || type.IsInterface || type.GetConstructor(Type.EmptyTypes) == null)
                {
                    continue;
                }

                try
                {
                    var processor = (IWorldBakeProcessor)Activator.CreateInstance(type);
                    if (processor.IsActive(context))
                    {
                        result.Add(processor);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }

            return result;
        }
    }
}
