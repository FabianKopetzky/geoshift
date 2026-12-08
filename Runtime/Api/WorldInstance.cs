using System;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Layers;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// One loaded world. Owns all runtime state of that world: settings, chunk grid, chunk source, streamer, layers and
    /// the runtime container (Implementation Tickets 3.5). Create it with <see cref="WorldManager.LoadAsync"/>.
    /// </summary>
    public sealed class WorldInstance : IDisposable
    {
        private static readonly int ShadingStyleId = Shader.PropertyToID("_ShadingStyle");
        private static readonly int HybridAngleId = Shader.PropertyToID("_HybridAngle");

        private NativeScope _scope;
        private Material _material;
        private PaletteBinder _palette;
        private AsyncOperation _containerUnload;

        /// <summary>Creates a bare world and registers it with <see cref="WorldManager"/> (registry tests).</summary>
        /// <param name="name">Display name used in logs and debug views.</param>
        internal WorldInstance(string name)
        {
            Name = string.IsNullOrEmpty(name) ? "World" : name;
            Interests = new InterestSet();
            WorldManager.Register(this);
        }

        /// <summary>Sets up a world from a baked archive (called by <see cref="WorldManager.LoadAsync"/> on the main thread).</summary>
        internal WorldInstance(WorldAsset asset, ChunkArchive archive, WorldLoadOptions options) : this(asset != null ? asset.name : "World")
        {
            Asset = asset;
            try
            {
                Grid = archive.Grid;
                Container = RuntimeContainer.Create(Name, options.ContainerMode, options.Parent);
                _material = CreateMaterial(asset);
                _palette = new PaletteBinder(asset != null ? asset.Palette : null, asset != null ? asset.MaterialBlendMode : MaterialBlendMode.Blended);
                _palette.Sync(asset != null ? asset.Palette : null, asset != null ? asset.MaterialBlendMode : MaterialBlendMode.Blended);
                _scope = new NativeScope("World " + Name);
                Source = new BakedChunkSource(archive);
                Streamer = new ChunkStreamer(Grid, Interests, options.Streaming);
                TerrainLayer = new TerrainVisualLayer(Source, Container.Root.transform, _material, options.RenderLayer, scope: _scope);
                TerrainLayerIndex = Streamer.AddLayer(TerrainLayer);
                Runner = Container.Root.AddComponent<WorldRunner>();
                Runner.World = this;

                // Compile the streaming paths now, not in the frame that first unloads a chunk (editor Mono JIT).
                JitWarmup.Prepare(typeof(ChunkStreamer), typeof(TerrainVisualLayer), typeof(SectionRendererPool), typeof(ObjectPool<TerrainSectionRenderer>),
                    typeof(TerrainSectionRenderer), typeof(BakedChunkSource), typeof(ChunkReadRequest), typeof(MinHeap<ChunkEntry>), typeof(ChunkGrid),
                    typeof(InterestSet), typeof(PointInterestSource), typeof(TransformInterestSource), typeof(FrameBudget));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Display name used in logs and debug views.</summary>
        public string Name { get; }

        /// <summary>The world asset (null for bare worlds).</summary>
        public WorldAsset Asset { get; }

        /// <summary>True after <see cref="Dispose"/> has run.</summary>
        public bool IsDisposed { get; private set; }

        /// <summary>The runtime chunk grid (from the archive).</summary>
        public ChunkGrid Grid { get; }

        /// <summary>The interest sources content streams around (RT-11). Add a player or camera here.</summary>
        public InterestSet Interests { get; }

        /// <summary>The chunk source (the baked archive).</summary>
        public IChunkSource Source { get; }

        /// <summary>The streamer.</summary>
        public ChunkStreamer Streamer { get; }

        /// <summary>The terrain visual layer.</summary>
        public TerrainVisualLayer TerrainLayer { get; }

        /// <summary>Index of the terrain layer in the streamer.</summary>
        public int TerrainLayerIndex { get; }

        /// <summary>The runtime root (RT-04).</summary>
        public RuntimeContainer Container { get; }

        /// <summary>Root object of the world's runtime content.</summary>
        public GameObject Root => Container?.Root;

        /// <summary>True while streaming is paused.</summary>
        public bool IsStreamingPaused => Streamer != null && Streamer.Paused;

        internal WorldRunner Runner { get; private set; }

        /// <summary>Stops loading and unloading chunks (RT-07). Loads in flight finish.</summary>
        public void PauseStreaming()
        {
            if (Streamer != null)
            {
                Streamer.Paused = true;
            }
        }

        /// <summary>Resumes streaming (RT-07).</summary>
        public void ResumeStreaming()
        {
            if (Streamer != null)
            {
                Streamer.Paused = false;
            }
        }

        /// <summary>Releases every chunk and streams again from scratch (RT-07).</summary>
        public void ForceRefresh() => Streamer?.ForceRefresh();

        /// <summary>True if every terrain chunk with content within <paramref name="radius"/> of a position is active.</summary>
        /// <remarks>Collision and object readiness flags arrive with T-18 and later layers (RT-12).</remarks>
        public bool IsAreaReady(float3 position, float radius) => Streamer == null || Streamer.IsAreaReady(TerrainLayerIndex, position, radius);

        /// <summary>Fraction (0 to 1) of the terrain chunks within the radius that are active.</summary>
        public float GetAreaProgress(float3 position, float radius)
        {
            if (Streamer == null)
            {
                return 1f;
            }

            Streamer.CountArea(TerrainLayerIndex, position, radius, out int required, out int active);
            return required == 0 ? 1f : (float)active / required;
        }

        /// <summary>Terrain chunks with data within <paramref name="radius"/> of a position (for prewarming).</summary>
        internal int CountTerrainChunks(float3 position, float radius)
        {
            if (Source == null)
            {
                return 0;
            }

            int count = 0;
            Grid.ChunksInRadius(position.xz, radius, out int2 min, out int2 max);
            for (int z = min.y; z <= max.y; z++)
            {
                for (int x = min.x; x <= max.x; x++)
                {
                    var chunk = new ChunkCoord(x, z);
                    count += Grid.DistanceToChunk(position.xz, chunk) <= radius && Source.HasChunk(chunk, BakeLayers.Terrain) ? 1 : 0;
                }
            }

            return count;
        }

        /// <summary>Advances streaming. Called every frame by the world's runner component.</summary>
        internal void Tick()
        {
            if (!IsDisposed)
            {
                Streamer?.Tick();
            }
        }

        /// <summary>
        /// Releases everything the world owns, in reverse order: layers, streamer, source (file handle), pools,
        /// container scene, then unregisters (RT-03). Safe to call more than once.
        /// </summary>
        public void Dispose()
        {
            if (IsDisposed)
            {
                return;
            }

            IsDisposed = true;
            if (Runner != null)
            {
                Runner.World = null;
            }

            Streamer?.Dispose();
            Source?.Dispose();
            if (_scope != null)
            {
                // Logs an error (failing tests) if anything was not released.
                _scope.Dispose();
                _scope = null;
            }

            _palette?.Dispose();
            _palette = null;
            if (_material != null)
            {
                DestroyObject(_material);
                _material = null;
            }

            _containerUnload = Container?.Release();
            WorldManager.Unregister(this);
        }

        /// <summary>The scene unload started by <see cref="Dispose"/>, if the world had its own scene.</summary>
        internal AsyncOperation ContainerUnload => _containerUnload;

        private static Material CreateMaterial(WorldAsset asset)
        {
            WorldResources resources = WorldResources.Load();
            if (resources == null || resources.TerrainShader == null)
            {
                throw new InvalidOperationException("The terrain shader is missing (WorldResources).");
            }

            var material = new Material(resources.TerrainShader) { name = "LPW Terrain Runtime" };
            if (asset != null)
            {
                material.SetFloat(ShadingStyleId, (float)asset.ShadingStyle);
                material.SetFloat(HybridAngleId, asset.HybridAngle);
            }

            return material;
        }

        private static void DestroyObject(UnityEngine.Object obj)
        {
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(obj);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(obj);
            }
        }
    }

    /// <summary>Ticks a loaded world every frame (added to the world's runtime root; not for manual use).</summary>
    [AddComponentMenu("")]
    internal sealed class WorldRunner : MonoBehaviour
    {
        internal WorldInstance World;

        private void LateUpdate() => World?.Tick();

        private void OnDestroy()
        {
            // The container was destroyed from outside (scene unload): release the world too.
            if (World != null && !World.IsDisposed)
            {
                World.Dispose();
            }
        }
    }
}
