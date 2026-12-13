using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Streaming;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// Entry point of the runtime API. Holds the registry of live <see cref="WorldInstance"/> objects.
    /// </summary>
    /// <remarks>
    /// This registry is the only static mutable state in the tool (PK-04). It is cleared on domain reload,
    /// when Play Mode starts with domain reload disabled, and when Play Mode exits; any world still registered
    /// at that point was not unloaded by its owner and is disposed with a warning.
    /// </remarks>
    public static class WorldManager
    {
        private static readonly List<WorldInstance> s_Instances = new List<WorldInstance>();

        /// <summary>
        /// Raised when a world was created by <see cref="LoadAsync"/>, before its first chunk streams in: subscribe to
        /// <see cref="WorldInstance.Events"/> here to see every chunk load (T-33, RT-52).
        /// </summary>
        public static event Action<WorldInstance> OnWorldLoading;

        /// <summary>Raised when <see cref="LoadAsync"/> completes: the ready radius is loaded.</summary>
        public static event Action<WorldInstance> OnWorldLoaded;

        /// <summary>Raised after a world was unloaded (its chunks are gone).</summary>
        public static event Action<WorldInstance> OnWorldUnloaded;

        /// <summary>All currently registered worlds, in registration order.</summary>
        public static IReadOnlyList<WorldInstance> Instances => s_Instances;

        /// <summary>
        /// Loads a baked world (RT-01, RT-02): opens its chunk archive off the main thread, creates the runtime container
        /// and streaming, and completes once every terrain chunk within <see cref="WorldLoadOptions.ReadyRadius"/> of the
        /// initial interest position is active. Streaming continues in the background afterwards.
        /// </summary>
        /// <param name="asset">The world.</param>
        /// <param name="options">Interest source, ready radius, progress, container and streaming settings; null for defaults.</param>
        /// <param name="cancellationToken">Cancels the load; the partly loaded world is unloaded.</param>
        /// <exception cref="FileNotFoundException">The world has not been baked (or the build lacks its archive).</exception>
        /// <remarks>Play Mode and players only. Await it, or use <c>.GetAwaiter().OnCompleted</c> from callbacks.</remarks>
        public static async Awaitable<WorldInstance> LoadAsync(WorldAsset asset, WorldLoadOptions options = null, CancellationToken cancellationToken = default)
        {
            if (asset == null)
            {
                throw new ArgumentNullException(nameof(asset));
            }

            options = options ?? new WorldLoadOptions();
            string path = string.IsNullOrEmpty(options.ArchivePath) ? ArchivePaths.Resolve(asset.Guid) : options.ArchivePath;
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"World '{asset.name}' has no baked data at {path}. Bake it first (Tools > Low Poly Worldbuilder > Bake).", path);
            }

            await Awaitable.BackgroundThreadAsync();
            ChunkArchive archive = ChunkArchive.Open(path);
            CoarseTerrainMap coarse = CoarseTerrainMap.Load(archive);
            await Awaitable.MainThreadAsync();
            cancellationToken.ThrowIfCancellationRequested();

            var world = new WorldInstance(asset, archive, options, coarse);
            OnWorldLoading?.Invoke(world);
            try
            {
                IInterestSource source = options.InterestTransform != null
                    ? world.AddInterest(options.InterestTransform)
                    : (IInterestSource)world.AddInterest(options.InitialPosition);
                Unity.Mathematics.float3 center = source.Position;
                Settings.LayerRadii radii = world.Settings.EffectiveRadii;
                float margin = world.Settings.Streaming.UnloadMargin;
                options.Progress?.Report(0f);
                if (options.Prewarm)
                {
                    // Pools for the chunks within reach of the start (plus the unload margin), a few hundred per frame.
                    int chunks = world.CountTerrainChunks(center, radii.TerrainVisual + margin);
                    int renderers = (int)Math.Ceiling(chunks * options.PrewarmSectionsPerChunk);
                    int slots = 2 * Math.Max(1, world.Settings.Streaming.MaxConcurrentLoads);
                    for (int done = 0; done < renderers; )
                    {
                        done = Math.Min(renderers, done + 256);
                        world.TerrainLayer.Prewarm(done, chunks, slots);
                        await Awaitable.NextFrameAsync(cancellationToken);
                    }

                    world.TerrainLayer.Prewarm(0, chunks, slots);
                    int collisionChunks = world.CountTerrainChunks(center, radii.TerrainCollision + margin);
                    world.CollisionLayer.Prewarm((int)Math.Ceiling(collisionChunks * options.PrewarmSectionsPerChunk), collisionChunks, slots);
                }

                // Collision exists only within the collision radius: require it there (RT-12).
                ReadyFlags flags = options.ReadyFlags;
                float collisionRadius = Math.Min(options.ReadyRadius, radii.TerrainCollision);

                while (true)
                {
                    float progress = options.ReadyRadius > 0f ? world.GetAreaProgress(center, options.ReadyRadius, flags & ReadyFlags.Visual) : 1f;
                    if ((flags & ReadyFlags.Collision) != 0 && collisionRadius > 0f)
                    {
                        progress = Math.Min(progress, world.GetAreaProgress(center, collisionRadius, ReadyFlags.Collision));
                    }

                    // The distant terrain proxy loads with the world (T-20).
                    if (world.FarLayer != null)
                    {
                        world.FarLayer.Tick(world.Interests, world.TerrainLayer);
                        progress = Math.Min(progress, world.FarLayer.IsReady ? 1f : world.FarLayer.Progress * 0.999f);
                    }

                    options.Progress?.Report(progress);
                    if (progress >= 1f)
                    {
                        break;
                    }

                    await Awaitable.NextFrameAsync(cancellationToken);
                    if (world.IsDisposed)
                    {
                        throw new OperationCanceledException("The world was unloaded while loading.");
                    }
                }

                OnWorldLoaded?.Invoke(world);
                return world;
            }
            catch
            {
                world.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Unloads a world (RT-03): chunks, pooled objects, GPU buffers, native memory and the runtime container. Safe to
        /// call more than once and with null. The container scene finishes unloading asynchronously.
        /// </summary>
        public static void Unload(WorldInstance world) => world?.Dispose();

        /// <summary>Unloads a world and waits until its container scene is gone (RT-03).</summary>
        public static async Awaitable UnloadAsync(WorldInstance world)
        {
            if (world == null)
            {
                return;
            }

            world.Dispose();
            AsyncOperation unload = world.ContainerUnload;
            if (unload != null)
            {
                await unload;
            }
        }

        /// <summary>Adds a world to the registry. Called by <see cref="WorldInstance"/> itself.</summary>
        /// <param name="world">The world to add. Ignored if null or already registered.</param>
        internal static void Register(WorldInstance world)
        {
            if (world != null && !s_Instances.Contains(world))
            {
                s_Instances.Add(world);
            }
        }

        /// <summary>Raises <see cref="OnWorldUnloaded"/> (called by <see cref="WorldInstance.Dispose"/>).</summary>
        internal static void RaiseUnloaded(WorldInstance world) => OnWorldUnloaded?.Invoke(world);

        /// <summary>Removes a world from the registry. Called by <see cref="WorldInstance.Dispose"/>.</summary>
        /// <param name="world">The world to remove.</param>
        /// <returns>True if the world was registered.</returns>
        internal static bool Unregister(WorldInstance world)
        {
            return world != null && s_Instances.Remove(world);
        }

        /// <summary>Disposes every registered world and empties the registry.</summary>
        /// <param name="reason">Logged together with the names of worlds that were still alive.</param>
        internal static void DisposeAll(string reason)
        {
            for (int i = s_Instances.Count - 1; i >= 0; i--)
            {
                // Dispose unregisters, so re-check the bounds every iteration.
                if (i >= s_Instances.Count)
                {
                    continue;
                }

                WorldInstance world = s_Instances[i];
                WorldLog.Warning(null, "World '" + world.Name + "' was not unloaded before " + reason + "; disposing it.");
                world.Dispose();
            }

            s_Instances.Clear();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnPlayModeStart()
        {
            // Covers Enter Play Mode with domain reload disabled, where statics survive.
            DisposeAll("entering Play Mode");
            OnWorldLoading = null;
            OnWorldLoaded = null;
            OnWorldUnloaded = null;
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void HookPlayModeExit()
        {
            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private static void OnPlayModeStateChanged(UnityEditor.PlayModeStateChange change)
        {
            if (change == UnityEditor.PlayModeStateChange.ExitingPlayMode)
            {
                DisposeAll("exiting Play Mode");
            }
        }
#endif
    }
}
