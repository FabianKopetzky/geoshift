using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Layers;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Debugging
{
    /// <summary>Chunk counts of one streaming layer by state.</summary>
    public struct LayerDebugCounts
    {
        /// <summary>Waiting for a load slot.</summary>
        public int Queued;

        /// <summary>Reading and decoding.</summary>
        public int Loading;

        /// <summary>Decoded, waiting for activation.</summary>
        public int Ready;

        /// <summary>Shown or usable.</summary>
        public int Active;

        /// <summary>Shown, waiting to be released within the budget.</summary>
        public int PendingRelease;
    }

    /// <summary>
    /// Debug statistics of a loaded world (RT-53, T-22): chunk states per layer, triangles per LOD, renderers, draw
    /// calls, memory and queue lengths. One instance is reused; <see cref="Gather"/> allocates nothing.
    /// </summary>
    public sealed class WorldDebugStats
    {
        /// <summary>Terrain visual chunks.</summary>
        public LayerDebugCounts Terrain;

        /// <summary>Terrain collision chunks.</summary>
        public LayerDebugCounts Collision;

        /// <summary>Shown terrain triangles.</summary>
        public long Triangles;

        /// <summary>Triangles per LOD level (0 to 5).</summary>
        public readonly long[] LodTriangles = new long[BakeLayers.MaxLod + 1];

        /// <summary>Chunks shown per LOD level (0 to 5).</summary>
        public readonly int[] LodChunks = new int[BakeLayers.MaxLod + 1];

        /// <summary>Terrain section renderers in use (one draw call each per pass when visible).</summary>
        public int Renderers;

        /// <summary>Distant terrain draw groups drawn.</summary>
        public int FarGroups;

        /// <summary>Distant terrain triangles drawn.</summary>
        public long FarTriangles;

        /// <summary>Vertex and index bytes of the shown terrain meshes.</summary>
        public long MeshBytes;

        /// <summary>Native memory of the world (load buffers, decoded meshes).</summary>
        public long NativeBytes;

        /// <summary>Main-thread milliseconds of the last streamer tick.</summary>
        public double TickMilliseconds;

        /// <summary>Collision colliders in use.</summary>
        public int Colliders;

        /// <summary>Foliage chunks (zeros without a foliage layer).</summary>
        public LayerDebugCounts Foliage;

        /// <summary>Foliage instances loaded into the renderer.</summary>
        public int FoliageResident;

        /// <summary>Foliage instances drawn by the last camera view.</summary>
        public int FoliageVisible;

        /// <summary>Foliage draw commands of the last camera view (groups × LODs × parts with visible instances).</summary>
        public int FoliageDrawCommands;

        /// <summary>Foliage instances drawn into the last shadow view.</summary>
        public int FoliageShadowVisible;

        /// <summary>Bytes of the foliage GPU instance buffer.</summary>
        public long FoliageGpuBytes;

        /// <summary>Reads the statistics of <paramref name="world"/>; false if it is null or unloaded.</summary>
        public bool Gather(WorldInstance world)
        {
            if (world == null || world.IsDisposed || world.Streamer == null)
            {
                return false;
            }

            ChunkStreamer s = world.Streamer;
            Terrain = Count(s, world.TerrainLayerIndex);
            Collision = world.CollisionLayerIndex >= 0 ? Count(s, world.CollisionLayerIndex) : default;
            TerrainVisualLayer t = world.TerrainLayer;
            Triangles = t.TriangleCount;
            for (int lod = 0; lod < LodTriangles.Length; lod++)
            {
                LodTriangles[lod] = t.GetTriangleCount(lod);
                LodChunks[lod] = t.GetChunkCount(lod);
            }

            Renderers = t.Renderers.CountActive;
            MeshBytes = t.MeshBytes;
            FarGroups = world.FarLayer != null ? world.FarLayer.DrawnGroupCount : 0;
            FarTriangles = world.FarLayer != null ? world.FarLayer.DrawnTriangleCount : 0;
            NativeBytes = world.NativeMemoryBytes;
            TickMilliseconds = s.LastTickMilliseconds;
            Colliders = world.CollisionLayer != null ? world.CollisionLayer.ActiveColliderCount : 0;
            Foliage = world.FoliageLayerIndex >= 0 ? Count(s, world.FoliageLayerIndex) : default;
            Streaming.Instancing.InstanceBatchRenderer foliage = world.FoliageLayer?.Renderer;
            FoliageResident = foliage != null ? foliage.InstanceCount : 0;
            FoliageVisible = foliage != null ? foliage.LastCameraVisible : 0;
            FoliageDrawCommands = foliage != null ? foliage.LastCameraDrawCommands : 0;
            FoliageShadowVisible = foliage != null ? foliage.LastShadowVisible : 0;
            FoliageGpuBytes = foliage != null ? foliage.GpuBytes : 0;
            return true;
        }

        /// <summary>Estimated terrain draw calls per pass: section renderers plus distant terrain groups.</summary>
        public int EstimatedDrawCalls => Renderers + FarGroups;

        private static LayerDebugCounts Count(ChunkStreamer s, int layer) => new LayerDebugCounts
        {
            Queued = s.GetQueueLength(layer),
            Loading = s.CountInState(layer, ChunkState.Loading),
            Ready = s.CountInState(layer, ChunkState.Ready),
            Active = s.CountInState(layer, ChunkState.Active),
            PendingRelease = s.GetPendingReleaseCount(layer),
        };
    }

    /// <summary>
    /// A small top-down texture of the chunks around a point, one pixel per chunk, coloured by the terrain layer's state
    /// (RT-53, UX-05): queued yellow, loading orange, ready blue, active green (darker per LOD), leaving red. Used by the
    /// in-game overlay and the editor's Streaming Preview overlay. Allocation-free after construction.
    /// </summary>
    public sealed class ChunkStateMap : IDisposable
    {
        /// <summary>Colour of chunks waiting for a load slot.</summary>
        public static readonly Color32 QueuedColor = new Color32(235, 200, 40, 255);

        /// <summary>Colour of loading chunks.</summary>
        public static readonly Color32 LoadingColor = new Color32(240, 130, 30, 255);

        /// <summary>Colour of decoded chunks waiting for activation.</summary>
        public static readonly Color32 ReadyColor = new Color32(60, 140, 240, 255);

        /// <summary>Colour of active chunks at LOD0 (coarser levels are darker).</summary>
        public static readonly Color32 ActiveColor = new Color32(70, 210, 90, 255);

        /// <summary>Colour of shown chunks waiting to be released.</summary>
        public static readonly Color32 ReleasingColor = new Color32(220, 60, 60, 255);

        /// <summary>Colour of chunks with no state (outside the radius).</summary>
        public static readonly Color32 EmptyColor = new Color32(20, 20, 24, 200);

        /// <summary>Colour of the interest position.</summary>
        public static readonly Color32 CenterColor = new Color32(255, 255, 255, 255);

        private readonly List<ChunkEntry> _entries = new List<ChunkEntry>(1024);
        private NativeArray<Color32> _pixels;

        /// <summary>Creates a map <paramref name="size"/> chunks wide (odd sizes centre exactly).</summary>
        public ChunkStateMap(int size = 65)
        {
            Size = math.clamp(size, 8, 512);
            Texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false, false)
            {
                name = "LPW Chunk State Map",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            _pixels = new NativeArray<Color32>(Size * Size, Allocator.Persistent);
        }

        /// <summary>Map edge in chunks.</summary>
        public int Size { get; }

        /// <summary>The texture (row 0 is the south edge).</summary>
        public Texture2D Texture { get; private set; }

        /// <summary>Redraws the map centred on <paramref name="center"/>.</summary>
        public void Update(WorldInstance world, float3 center)
        {
            if (Texture == null)
            {
                return;
            }

            for (int i = 0; i < _pixels.Length; i++)
            {
                _pixels[i] = EmptyColor;
            }

            if (world != null && !world.IsDisposed && world.Streamer != null)
            {
                int2 c = world.Grid.WorldToChunk(center).Value;
                int half = Size / 2;
                world.Streamer.GetEntries(world.TerrainLayerIndex, _entries);
                for (int i = 0; i < _entries.Count; i++)
                {
                    ChunkEntry e = _entries[i];
                    int2 p = e.Chunk.Value - c + half;
                    if (math.any(p < 0) || math.any(p >= Size))
                    {
                        continue;
                    }

                    _pixels[p.y * Size + p.x] = ColorOf(e);
                }

                if (half < Size)
                {
                    _pixels[half * Size + half] = CenterColor;
                }
            }

            Texture.SetPixelData(_pixels, 0);
            Texture.Apply(false, false);
        }

        /// <summary>The map colour of an entry.</summary>
        public static Color32 ColorOf(ChunkEntry e)
        {
            switch (e.State)
            {
                case ChunkState.Queued: return QueuedColor;
                case ChunkState.Loading: return LoadingColor;
                case ChunkState.Ready: return ReadyColor;
                case ChunkState.Active:
                    if (e.IsPendingRelease)
                    {
                        return ReleasingColor;
                    }

                    int lod = math.max(0, TerrainVisualLayer.GetLod(e));
                    float shade = 1f - 0.15f * lod;
                    Color32 a = ActiveColor;
                    return new Color32((byte)(a.r * shade), (byte)(a.g * shade), (byte)(a.b * shade), 255);
                default: return EmptyColor;
            }
        }

        /// <summary>Destroys the texture and frees the pixel buffer.</summary>
        public void Dispose()
        {
            if (Texture != null)
            {
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(Texture);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(Texture);
                }

                Texture = null;
            }

            if (_pixels.IsCreated)
            {
                _pixels.Dispose();
            }
        }
    }
}
