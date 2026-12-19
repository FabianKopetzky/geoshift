using System;
using System.Collections.Generic;
using System.Threading;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Dynamics;
using LowPolyWorldbuilder.Elements;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Assets;
using LowPolyWorldbuilder.Streaming.Colliders;
using LowPolyWorldbuilder.Streaming.Instancing;
using LowPolyWorldbuilder.Streaming.Layers;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using LowPolyWorldbuilder.Wind;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Zones;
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
        private InstanceBatchRenderer _foliageRenderer;
        private FoliageRenderSet _foliageSet;
        private InstanceBatchRenderer _objectRenderer;
        private ObjectRenderSet _objectSet;
        private AsyncOperation _containerUnload;
        private readonly List<AreaWatch> _watches = new List<AreaWatch>(4);
        private readonly List<IInterestSource> _ownSources = new List<IInterestSource>(2);
        private readonly Action<WorldRuntimeSettings> _onSettingsChanged;
        private WorldSettings _ownedSettings;
        private int _watchedVersion = -1;

        /// <summary>Creates a bare world and registers it with <see cref="WorldManager"/> (registry tests).</summary>
        /// <param name="name">Display name used in logs and debug views.</param>
        internal WorldInstance(string name) : this(name, null, null)
        {
        }

        private WorldInstance(string name, WorldSettings settingsAsset, WorldSettingsValues values)
        {
            Name = string.IsNullOrEmpty(name) ? "World" : name;
            Origin = new WorldOrigin(this);
            Interests = new InterestSet { Origin = Origin.Frame };
            WorldSettings resolved = WorldSettings.Resolve(settingsAsset);
            _ownedSettings = resolved != settingsAsset && (resolved.hideFlags & HideFlags.DontSave) != 0 ? resolved : null;
            Settings = new WorldRuntimeSettings(resolved);
            if (values != null)
            {
                Settings.Values.CopyFrom(values);
                Settings.CaptureDefaults();
            }

            Events = new WorldEvents();
            _onSettingsChanged = OnSettingsChanged;
            Settings.OnSettingsChanged += _onSettingsChanged;
            Wind = new WindSystem();
            ApplyWind(Settings.Wind);
            foreach (WorldWindZone zone in UnityEngine.Object.FindObjectsByType<WorldWindZone>(FindObjectsInactive.Exclude))
            {
                Wind.AddZone(zone);
            }

            WorldManager.Register(this);
        }

        /// <summary>Sets up a world from a baked archive (called by <see cref="WorldManager.LoadAsync"/> on the main thread).</summary>
        /// <param name="asset">The world.</param>
        /// <param name="archive">Its opened archive.</param>
        /// <param name="options">Load options.</param>
        /// <param name="coarse">The coarse lookup read off the main thread; null reads it here.</param>
        internal WorldInstance(WorldAsset asset, ChunkArchive archive, WorldLoadOptions options, CoarseTerrainMap coarse = null)
            : this(asset != null ? asset.name : "World", options.SettingsAsset != null ? options.SettingsAsset : asset != null ? asset.SettingsOverride : null, options.Settings)
        {
            Asset = asset;
            try
            {
                Grid = archive.Grid;
                Container = RuntimeContainer.Create(Name, options.ContainerMode, options.Parent, options.HideFlags);
                _material = CreateMaterial(asset);
                _palette = new PaletteBinder(asset != null ? asset.Palette : null, asset != null ? asset.MaterialBlendMode : MaterialBlendMode.Blended);
                _palette.Sync(asset != null ? asset.Palette : null, asset != null ? asset.MaterialBlendMode : MaterialBlendMode.Blended);
                _scope = new NativeScope("World " + Name);
                Source = new BakedChunkSource(archive);
                if (!string.IsNullOrEmpty(options.PlayerPrefsKey))
                {
                    WorldSettingsPrefs.Load(Settings, options.PlayerPrefsKey);
                }

                Streamer = new ChunkStreamer(Grid, Interests, Settings.Streaming);
                TerrainLayer = new TerrainVisualLayer(Source, Container.Root.transform, _material, options.RenderLayer, scope: _scope, hideFlags: options.HideFlags);
                TerrainLayer.Policy = Settings.EffectiveLod;
                TerrainLayerIndex = Streamer.AddLayer(TerrainLayer);
                CollisionLayer = new TerrainCollisionLayer(Source, Container.Root.transform, options.CollisionLayer, options.CollisionTag, _scope, options.HideFlags);
                CollisionLayer.Lod = math.max(0, options.CollisionLod);
                CollisionLayerIndex = Streamer.AddLayer(CollisionLayer);
                FarLayer = CreateFarLayer(archive, options);
                Origin.ApplyToMaterials(_material, FarLayer?.Material);
                FoliageLayer = CreateFoliageLayer(archive);
                if (FoliageLayer != null)
                {
                    FoliageLayerIndex = Streamer.AddLayer(FoliageLayer);
                }

                CreateObjectLayers(archive, options);
                CreateDynamics(options);
                CreateQueries(archive, coarse, options);

                Runner = Container.Root.AddComponent<WorldRunner>();
                Runner.World = this;

                // Compile the streaming paths now, not in the frame that first unloads a chunk (editor Mono JIT).
                JitWarmup.Prepare(typeof(ChunkStreamer), typeof(TerrainVisualLayer), typeof(TerrainCollisionLayer), typeof(LowPolyWorldbuilder.Terrain.Collision.TerrainSectionCollider),
                    typeof(ObjectPool<LowPolyWorldbuilder.Terrain.Collision.TerrainSectionCollider>), typeof(AreaWatch), typeof(SectionRendererPool), typeof(ObjectPool<TerrainSectionRenderer>),
                    typeof(TerrainSectionRenderer), typeof(BakedChunkSource), typeof(ChunkReadRequest), typeof(MinHeap<ChunkEntry>), typeof(ChunkGrid),
                    typeof(InterestSet), typeof(PointInterestSource), typeof(TransformInterestSource), typeof(FrameBudget));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>
        /// Dynamic objects (T-32, DY-01 to DY-09): <c>Dynamics.Register(gameObject, mode, policy)</c>, the collision guard
        /// (<c>Dynamics.Guard</c>, also for the player), chunk membership events and World Interest sources.
        /// </summary>
        public DynamicsSystem Dynamics { get; private set; }

        /// <summary>The spawn layer of Spawned dynamic objects (T-32), or null if the world has none.</summary>
        public DynamicSpawnLayer SpawnLayer { get; private set; }

        /// <summary>Index of the spawn layer in the streamer, or -1.</summary>
        public int SpawnLayerIndex { get; private set; } = -1;

        /// <summary>Terrain queries: approximate heights and surfaces anywhere, raycasts, chunk coordinates (T-33, RT-50).</summary>
        public WorldTerrain Terrain { get; private set; }

        /// <summary>Placed and spawned objects: the object index and runtime enabling (T-33, RT-51, RT-61).</summary>
        public WorldObjects Objects { get; private set; }

        /// <summary>Foliage queries and runtime removal (T-33, RT-51, FO-36).</summary>
        public WorldFoliage Foliage { get; private set; }

        /// <summary>
        /// Zone queries (T-34, ZN-06): <c>GetZoneAt</c>, <c>GetZonesAt</c>, <c>GetProperty&lt;T&gt;</c>, <c>GetZoneById</c>,
        /// <c>GetZoneByName</c>. Always available, whatever chunks are streamed; empty if the world has no zones.
        /// </summary>
        public ZoneIndex Zones { get; private set; }

        /// <summary>
        /// The world's map (T-37, MM-06): runtime markers (<c>AddMarker</c>, <c>Remove</c>, <c>Move</c>, <c>SetVisible</c>,
        /// <c>SetDiscovered</c>), <c>WorldToMap</c> and <c>MapToWorld</c>, <c>GetMarkersInRect</c> and marker events. Markers
        /// authored in the World Scene are present at load. Always available.
        /// </summary>
        public WorldMap Map { get; private set; }

        /// <summary>Runtime state deltas, snapshots and restore (T-33, RT-60).</summary>
        public WorldState State { get; private set; }

        /// <summary>The world's events (T-33, RT-52).</summary>
        public WorldEvents Events { get; }

        /// <summary>
        /// The floating origin (T-43, WA-09): <c>Origin.Shift(delta)</c> re-bases every layer so far-away content sits near
        /// Unity's origin. Runtime API positions are Unity space throughout.
        /// </summary>
        public WorldOrigin Origin { get; }

        /// <summary>Display name used in logs and debug views.</summary>
        public string Name { get; }

        /// <summary>
        /// The world's wind (T-27): global wind from <see cref="WorldRuntimeSettings.Wind"/>, <see cref="WorldWindZone"/>
        /// components, and the CPU sampler <see cref="WindSystem.Sample(float3)"/> for particles, cloth and gameplay.
        /// </summary>
        public WindSystem Wind { get; }

        /// <summary>
        /// The world's runtime settings (RT-40): radii, streaming budget, LOD, far distance, quality presets. Changes apply
        /// at once, without reloading; listen to <see cref="WorldRuntimeSettings.OnSettingsChanged"/> for your own.
        /// </summary>
        public WorldRuntimeSettings Settings { get; }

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

        /// <summary>The terrain collision layer (T-18).</summary>
        public TerrainCollisionLayer CollisionLayer { get; }

        /// <summary>Index of the collision layer in the streamer.</summary>
        public int CollisionLayerIndex { get; } = -1;

        /// <summary>
        /// Re-bases every layer after <see cref="WorldOrigin.Shift"/> moved the origin by <paramref name="delta"/> (T-43):
        /// the runtime root, instanced content, dynamic objects, point interests, area watches, materials and wind.
        /// </summary>
        internal void ApplyOriginShift(float3 delta)
        {
            float3 offset = Origin.Frame.OffsetF;
            if (Container?.Root != null)
            {
                Container.Root.transform.localPosition = -(Vector3)offset;
            }

            _foliageRenderer?.Rebase();
            _objectRenderer?.Rebase();
            Dynamics?.ShiftOrigin(delta);
            for (int i = 0; i < Interests.Count; i++)
            {
                if (Interests[i] is PointInterestSource point)
                {
                    point.Position -= delta;
                }
            }

            for (int i = 0; i < _watches.Count; i++)
            {
                _watches[i].Position -= delta;
            }

            Origin.ApplyToMaterials(_material, FarLayer?.Material);
            Wind.Origin = Origin.Frame.Offset.xz;
            Physics.SyncTransforms();
        }

        /// <summary>The distant terrain proxy (T-20), or null if the world was baked without one. A far distance of 0 hides it.</summary>
        public FarTerrainLayer FarLayer { get; }

        /// <summary>
        /// The baked foliage layer (T-24), or null if the world has no foliage types or the archive no foliage. Its
        /// <see cref="Foliage.FoliageLayer.Renderer"/> reports drawn instances and draw commands.
        /// </summary>
        public FoliageLayer FoliageLayer { get; }

        /// <summary>Index of the foliage layer in the streamer, or -1.</summary>
        public int FoliageLayerIndex { get; } = -1;

        /// <summary>
        /// The placed-object layer (T-29): Instanced and Merged objects, or null if the world has no baked objects. Its
        /// <see cref="ObjectLayer.Renderer"/> reports drawn instances and draw commands.
        /// </summary>
        public ObjectLayer ObjectLayer { get; private set; }

        /// <summary>Index of the object layer in the streamer, or -1.</summary>
        public int ObjectLayerIndex { get; private set; } = -1;

        /// <summary>Collider proxies of placed objects within the collision radius (T-29, PO-06), or null.</summary>
        public ObjectCollisionLayer ObjectCollisionLayer { get; private set; }

        /// <summary>Index of the object collision layer in the streamer, or -1.</summary>
        public int ObjectCollisionLayerIndex { get; private set; } = -1;

        /// <summary>Collider proxies of collidable foliage types within the collision radius (T-29, FO-12), or null.</summary>
        public FoliageCollisionLayer FoliageCollisionLayer { get; private set; }

        /// <summary>Index of the foliage collision layer in the streamer, or -1.</summary>
        public int FoliageCollisionLayerIndex { get; private set; } = -1;

        /// <summary>GameObject-mode objects and With chunk elements (T-30), or null if the world has none.</summary>
        public ObjectGameObjectLayer GameObjectLayer { get; private set; }

        /// <summary>Index of the GameObject layer in the streamer, or -1.</summary>
        public int GameObjectLayerIndex { get; private set; } = -1;

        /// <summary>By distance and Always elements, particle culling and the light budget (T-30), or null.</summary>
        public ElementLayer ElementLayer { get; private set; }

        /// <summary>The prefab provider of streamed GameObjects (T-30, D-4), or null.</summary>
        public IWorldAssetProvider AssetProvider { get; private set; }

        /// <summary>Pool of streamed GameObject instances (T-30), or null.</summary>
        public PrefabInstancePool PrefabPool { get; private set; }

        /// <summary>The collider proxy pool shared by object and foliage collision (null if neither collides).</summary>
        public ColliderProxyPool ColliderPool { get; private set; }

        /// <summary>The runtime root (RT-04).</summary>
        public RuntimeContainer Container { get; }

        /// <summary>Root object of the world's runtime content.</summary>
        public GameObject Root => Container?.Root;

        /// <summary>Native memory the world holds right now (load buffers, decoded meshes), in bytes.</summary>
        public long NativeMemoryBytes => _scope != null ? _scope.LiveBytes : 0;

        /// <summary>True while streaming is paused.</summary>
        public bool IsStreamingPaused => Streamer != null && Streamer.Paused;

        internal WorldRunner Runner { get; private set; }

        /// <summary>
        /// Adds an interest source following <paramref name="transform"/> whose radii follow <see cref="Settings"/>
        /// (radii changes and view distance scale apply to it). Remove it with <see cref="InterestSet.Remove"/>.
        /// </summary>
        public TransformInterestSource AddInterest(Transform transform)
        {
            var source = new TransformInterestSource(transform, Settings.EffectiveRadii);
            _ownSources.Add(source);
            Interests.Add(source);
            return source;
        }

        /// <summary>Adds a point interest source whose radii follow <see cref="Settings"/>.</summary>
        public PointInterestSource AddInterest(float3 position)
        {
            var source = new PointInterestSource(position, Settings.EffectiveRadii);
            _ownSources.Add(source);
            Interests.Add(source);
            return source;
        }

        /// <summary>Applies the settings to streaming, LOD and the distant terrain. Allocation-free.</summary>
        private void OnSettingsChanged(WorldRuntimeSettings settings)
        {
            if (IsDisposed)
            {
                return;
            }

            Events.RaiseSettingsChanged(settings);
            LayerRadii radii = settings.EffectiveRadii;
            for (int i = _ownSources.Count - 1; i >= 0; i--)
            {
                switch (_ownSources[i])
                {
                    case TransformInterestSource t:
                        t.Radii = radii;
                        break;
                    case PointInterestSource p:
                        p.Radii = radii;
                        break;
                }
            }

            if (Streamer != null)
            {
                Streamer.Settings = settings.Streaming;
                Streamer.RequestRescan();
            }

            if (TerrainLayer != null)
            {
                TerrainLayer.Policy = settings.EffectiveLod;
            }

            FoliageLayer?.ApplySettings(settings.Foliage);
            ApplyWind(settings.Wind);

            if (FarLayer != null)
            {
                FarLayer.FarDistance = settings.EffectiveFarDistance;
                FarLayer.MaskReach = radii.TerrainVisual + settings.Streaming.UnloadMargin;
            }
        }

        private void ApplyWind(WindSettings settings)
        {
            float angle = math.radians(settings.Direction);
            Wind.Global = new WindParameters
            {
                Direction = new float3(math.sin(angle), 0f, math.cos(angle)), Strength = settings.Strength, Speed = settings.Speed, Turbulence = settings.Turbulence,
                Gust = settings.Gust, GustFrequency = settings.GustFrequency, NoiseScale = settings.NoiseScale,
            };
            Wind.Quality = settings.Quality;
            Wind.SimplifyDistance = settings.SimplifyDistance;
            Wind.ZoneLimit = settings.ZoneLimit;
        }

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

        /// <summary>
        /// True if everything named by <paramref name="flags"/> is loaded for every terrain chunk with content within
        /// <paramref name="radius"/> of a position (RT-12). Readiness comes from the layers' chunk states.
        /// </summary>
        /// <remarks>
        /// Collision loads only within the collision radius of an interest source (<see cref="LayerRadii"/>), so a
        /// larger radius with <see cref="ReadyFlags.Collision"/> does not become ready. Object readiness follows with T-23.
        /// </remarks>
        public bool IsAreaReady(float3 position, float radius, ReadyFlags flags = ReadyFlags.Visual)
        {
            CountArea(position, radius, flags, out int required, out int active);
            return active == required;
        }

        /// <summary>Fraction (0 to 1) of the chunk layers named by <paramref name="flags"/> within the radius that are loaded.</summary>
        public float GetAreaProgress(float3 position, float radius, ReadyFlags flags = ReadyFlags.Visual)
        {
            CountArea(position, radius, flags, out int required, out int active);
            return required == 0 ? 1f : (float)active / required;
        }

        /// <summary>Waits until <see cref="IsAreaReady"/> is true (RT-12). Completes at once if it already is.</summary>
        /// <returns>True when ready; false if the world was unloaded first.</returns>
        public async Awaitable<bool> WaitUntilReadyAsync(float3 position, float radius, ReadyFlags flags = ReadyFlags.All,
            CancellationToken cancellationToken = default)
        {
            while (!IsDisposed && !IsAreaReady(position, radius, flags))
            {
                await Awaitable.NextFrameAsync(cancellationToken);
            }

            return !IsDisposed;
        }

        /// <summary>
        /// Watches an area: the returned watch raises <see cref="AreaWatch.OnAreaReady"/> whenever the area becomes ready
        /// (RT-12). Dispose the watch to stop.
        /// </summary>
        public AreaWatch WatchArea(float3 position, float radius, ReadyFlags flags = ReadyFlags.All)
        {
            var watch = new AreaWatch(this, position, radius, flags);
            if (!IsDisposed)
            {
                _watches.Add(watch);
            }

            return watch;
        }

        internal void RemoveWatch(AreaWatch watch) => _watches.Remove(watch);

        private void CountArea(float3 position, float radius, ReadyFlags flags, out int required, out int active)
        {
            required = 0;
            active = 0;
            if (Streamer == null)
            {
                return;
            }

            position = Origin.Frame.ToWorld(position); // Unity space in, chunks in world coordinates (T-43)

            if ((flags & ReadyFlags.Visual) != 0)
            {
                Streamer.CountArea(TerrainLayerIndex, position, radius, out int r, out int a);
                required += r;
                active += a;
            }

            if ((flags & ReadyFlags.Collision) != 0 && CollisionLayerIndex >= 0)
            {
                Streamer.CountArea(CollisionLayerIndex, position, radius, out int r, out int a);
                required += r;
                active += a;
            }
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

        /// <summary>
        /// Main-thread milliseconds of the world's last per-frame update (streaming, distant terrain, elements, dynamics,
        /// map, watches; T-43, NF-P01). Instanced culling is reported by the renderers (<c>LastFrameCullMilliseconds</c>).
        /// </summary>
        public double LastTickMilliseconds { get; private set; }

        /// <summary>Advances streaming. Called every frame by the world's runner component.</summary>
        internal void Tick()
        {
            if (IsDisposed)
            {
                return;
            }

            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            using (TickMarker.Auto())
            {
                TickCore();
            }

            LastTickMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        private static readonly Unity.Profiling.ProfilerMarker TickMarker = new Unity.Profiling.ProfilerMarker("LPW.World.Tick");

        /// <summary>
        /// Main-thread milliseconds of the last tick by part (T-43): x origin and wind, y streaming (all layers), z distant
        /// terrain and elements, w dynamic objects, map and area watches.
        /// </summary>
        public double4 LastTickPhases { get; private set; }

        private void TickCore()
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            long t1 = t0, t2 = t0, t3 = t0;
            try
            {
                TickParts(ref t1, ref t2, ref t3);
            }
            finally
            {
                long t4 = System.Diagnostics.Stopwatch.GetTimestamp();
                double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                t1 = math.max(t1, t0);
                t2 = math.max(t2, t1);
                t3 = math.max(t3, t2);
                LastTickPhases = new double4((t1 - t0) * ms, (t2 - t1) * ms, (t3 - t2) * ms, (t4 - t3) * ms);
            }
        }

        private void TickParts(ref long afterWind, ref long afterStreamer, ref long afterElements)
        {
            Origin.Tick(Interests);

            // Wind is global shader data: the first loaded world drives it (DECISIONS.md T27-4).
            Wind.Tick(UnityEngine.Time.deltaTime);
            if (WorldManager.Instances.Count > 0 && WorldManager.Instances[0] == this)
            {
                Wind.Upload();
            }

            afterWind = System.Diagnostics.Stopwatch.GetTimestamp();
            Streamer?.Tick();
            afterStreamer = System.Diagnostics.Stopwatch.GetTimestamp();
            FarLayer?.Tick(Interests, TerrainLayer);
            if (ElementLayer != null)
            {
                Camera camera = Camera.main;
                ElementLayer.Tick(camera != null ? (float3)camera.transform.position : Interests.Count > 0 ? Interests[0].Position : float3.zero, Settings.Elements);
            }

            afterElements = System.Diagnostics.Stopwatch.GetTimestamp();
            Dynamics?.Tick(UnityEngine.Time.time);
            Map?.Tick();
            if (Streamer == null || _watches.Count == 0)
            {
                return;
            }

            // Re-evaluate watches only when a chunk changed state or a watch moved.
            bool changed = Streamer.StateVersion != _watchedVersion;
            _watchedVersion = Streamer.StateVersion;
            for (int i = _watches.Count - 1; i >= 0 && i < _watches.Count; i--)
            {
                AreaWatch w = _watches[i];
                if (changed || w.Dirty)
                {
                    w.Evaluate();
                }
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
            Events.RaiseUnloading(this);
            if (Runner != null)
            {
                Runner.World = null;
            }

            _watches.Clear();
            Settings.OnSettingsChanged -= _onSettingsChanged;
            Dynamics?.Dispose();
            Streamer?.Dispose();
            Wind?.Dispose();
            _foliageSet?.Dispose();
            _foliageSet = null;
            _foliageRenderer?.Dispose();
            _foliageRenderer = null;
            _objectSet?.Dispose();
            _objectSet = null;
            _objectRenderer?.Dispose();
            _objectRenderer = null;
            ColliderPool?.Dispose();
            ColliderPool = null;
            ElementLayer?.Dispose();
            ElementLayer = null;
            PrefabPool?.Dispose();
            PrefabPool = null;
            FarLayer?.Dispose();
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

            WorldSettings.DestroyWithPresets(_ownedSettings);
            _ownedSettings = null;
            _containerUnload = Container?.Release();
            if (WorldManager.Unregister(this))
            {
                WorldManager.RaiseUnloaded(this);
            }
        }

        /// <summary>The scene unload started by <see cref="Dispose"/>, if the world had its own scene.</summary>
        internal AsyncOperation ContainerUnload => _containerUnload;

        private FarTerrainLayer CreateFarLayer(ChunkArchive archive, WorldLoadOptions options)
        {
            // The proxy's layer id carries the tile size; take the first one the archive holds.
            var tiles = new List<int2>();
            int tileChunks = 0;
            foreach (ChunkArchiveEntry e in archive.Entries)
            {
                int size = BakeLayers.FarTileChunks(e.Layer);
                if (size > 0 && (tileChunks == 0 || size == tileChunks))
                {
                    tileChunks = size;
                    tiles.Add(e.Chunk.Value);
                }
            }

            if (tiles.Count == 0)
            {
                return null;
            }

            float reach = Settings.EffectiveRadii.TerrainVisual + Settings.Streaming.UnloadMargin;
            return new FarTerrainLayer(Source, tiles, tileChunks, Container.Root.transform, _material, Settings.EffectiveFarDistance, reach, options.RenderLayer, _scope,
                hideFlags: options.HideFlags);
        }

        private void CreateDynamics(WorldLoadOptions options)
        {
            WorldPrefabRegistry prefabs = Asset != null ? Asset.PrefabRegistry : null;
            uint full = 0u, collision = 0u;
            for (int i = 0; i < Streamer.LayerCount && i < 32; i++)
            {
                full |= 1u << i;
            }

            foreach (int index in new[] { CollisionLayerIndex, ObjectCollisionLayerIndex, FoliageCollisionLayerIndex })
            {
                collision |= index >= 0 && index < 32 ? 1u << index : 0u;
            }

            Dynamics = new DynamicsSystem(new DynamicsContext
            {
                Streamer = Streamer,
                Interests = Interests,
                ReferenceLayer = CollisionLayerIndex >= 0 ? CollisionLayerIndex : TerrainLayerIndex,
                CollisionMask = collision,
                FullMask = full,
                CollisionReady = (p, r) => IsAreaReady(p, r, ReadyFlags.Collision),
                Registry = prefabs,
                Pool = options.DynamicPool ?? (PrefabPool != null ? new DefaultWorldObjectPool(PrefabPool, Origin.Frame) : null),
                Profile = options.DynamicProfile,
                Origin = Origin.Frame,
                Root = Container.Root.transform,
            });
            if (prefabs != null && prefabs.Spawns.Count > 0)
            {
                SpawnLayer = new DynamicSpawnLayer(prefabs, Grid, Dynamics);
                SpawnLayerIndex = Streamer.AddLayer(SpawnLayer);
                Dynamics.SpawnMasks(1u << SpawnLayerIndex);
                Dynamics.HomeLoaded = record => Streamer.GetState(SpawnLayerIndex, Grid.WorldToChunk((float3)(Vector3)prefabs.Spawns[record].LocalToWorld.GetColumn(3))) ==
                                                ChunkState.Active;
            }

            Container.Root.AddComponent<DynamicsHub>().System = Dynamics;
            if (UnityEngine.Application.isPlaying)
            {
                Dynamics.RegisterExisting();
            }
        }

        private void CreateQueries(ChunkArchive archive, CoarseTerrainMap coarse, WorldLoadOptions options)
        {
            var deltas = new WorldStateDeltas();
            Zones = new ZoneIndex(ZoneArchive.Load(archive), options.ZoneTypes) { Origin = Origin.Frame };
            Map = new WorldMap(Asset != null ? Asset.Map : null, Zones) { Origin = Origin.Frame };
            Map.AddAuthored(MarkerArchive.Load(archive));
            if (ObjectLayer != null)
            {
                ObjectLayer.Overrides = deltas.Objects;
            }

            if (ObjectCollisionLayer != null)
            {
                ObjectCollisionLayer.Overrides = deltas.Objects;
            }

            if (GameObjectLayer != null)
            {
                GameObjectLayer.Overrides = deltas.Objects;
            }

            if (FoliageLayer != null)
            {
                FoliageLayer.Removals = deltas.Foliage;
            }

            if (FoliageCollisionLayer != null)
            {
                FoliageCollisionLayer.Removals = deltas.Foliage;
            }

            Terrain = new WorldTerrain(this, coarse ?? CoarseTerrainMap.Load(archive));
            Objects = new WorldObjects(this, Asset != null ? Asset.ObjectRegistry : null, Asset != null ? Asset.PrefabRegistry : null, deltas.Objects);
            Foliage = new WorldFoliage(this, deltas.Foliage, Asset != null ? Asset.FoliageTypes : null);
            State = new WorldState(this, deltas);
            Objects.OnEnabledChanged += Events.RaiseObjectEnabled;
            Foliage.OnChanged += Events.RaiseFoliage;
            State.OnRestored += Events.RaiseStateRestored;
            Streamer.ChunkActiveChanged += (layer, chunk, active) => Events.RaiseLayerChunk(layer, chunk, active, TerrainLayerIndex);
            if (Dynamics != null)
            {
                Dynamics.OnEnterChunk += Events.RaiseEntered;
                Dynamics.OnLeaveChunk += Events.RaiseLeft;
                Dynamics.OnFrozen += Events.RaiseFrozen;
                Dynamics.OnResumed += Events.RaiseResumed;
                Dynamics.OnSpawned += Events.RaiseSpawned;
                Dynamics.OnDespawned += Events.RaiseDespawned;
            }

            if (options.State != null)
            {
                State.Restore(options.State);
            }
        }

        private void CreateObjectLayers(ChunkArchive archive, WorldLoadOptions options)
        {
            bool objects = false, foliage = false;
            foreach (ChunkArchiveEntry e in archive.Entries)
            {
                objects |= e.Layer == BakeLayers.Objects;
                foliage |= e.Layer == BakeLayers.Foliage;
            }

            WorldObjectRegistry registry = Asset != null ? Asset.ObjectRegistry : null;
            if (objects && registry != null)
            {
                WorldResources resources = WorldResources.Load();
                _objectRenderer = new InstanceBatchRenderer(4096, _scope) { Origin = Origin.Frame };
                _objectSet = new ObjectRenderSet(_objectRenderer, resources != null ? resources.FoliageShader : null);
                _objectSet.Build(registry);
                ObjectLayer = new ObjectLayer(Source, _objectSet, Container.Root.transform, _scope, options.HideFlags);
                ObjectLayerIndex = Streamer.AddLayer(ObjectLayer);
                var collision = new ObjectCollisionLayer(Source, registry, Pool(options), _scope);
                if (collision.HasColliders)
                {
                    ObjectCollisionLayer = collision;
                    ObjectCollisionLayerIndex = Streamer.AddLayer(collision);
                }
                else
                {
                    collision.Dispose();
                }
            }

            WorldPrefabRegistry prefabs = Asset != null ? Asset.PrefabRegistry : null;
            if (prefabs != null || options.AssetProvider != null)
            {
                AssetProvider = options.AssetProvider ?? new RegistryAssetProvider(prefabs);
                PrefabPool = new PrefabInstancePool(AssetProvider, prefabs != null ? prefabs.Tags : null, Container.Root.transform, options.HideFlags);
                if (objects)
                {
                    GameObjectLayer = new ObjectGameObjectLayer(Source, PrefabPool, _scope);
                    GameObjectLayerIndex = Streamer.AddLayer(GameObjectLayer);
                }

                ElementLayer = new ElementLayer(prefabs, PrefabPool, Interests);
            }

            if (foliage && Asset != null && Asset.FoliageTypes.Count > 0)
            {
                var layer = new FoliageCollisionLayer(Source, Asset.FoliageTypes, Pool(options), _scope);
                if (layer.HasColliders)
                {
                    FoliageCollisionLayer = layer;
                    FoliageCollisionLayerIndex = Streamer.AddLayer(layer);
                }
                else
                {
                    layer.Dispose();
                }
            }
        }

        private ColliderProxyPool Pool(WorldLoadOptions options) => ColliderPool ??= new ColliderProxyPool(Container.Root.transform, options.HideFlags);

        private FoliageLayer CreateFoliageLayer(ChunkArchive archive)
        {
            if (Asset == null || Asset.FoliageTypes.Count == 0)
            {
                return null;
            }

            bool any = false;
            foreach (ChunkArchiveEntry e in archive.Entries)
            {
                if (e.Layer == BakeLayers.Foliage)
                {
                    any = true;
                    break;
                }
            }

            if (!any)
            {
                return null;
            }

            WorldResources resources = WorldResources.Load();
            _foliageRenderer = new InstanceBatchRenderer(65536, _scope) { Origin = Origin.Frame };
            _foliageSet = new FoliageRenderSet(_foliageRenderer, resources != null ? resources.FoliageShader : null);
            _foliageSet.Build(Asset.FoliageTypes);
            var layer = new FoliageLayer(Source, _foliageSet, _scope);
            layer.ApplySettings(Settings.Foliage);
            return layer;
        }

        private static Material CreateMaterial(WorldAsset asset)
        {
            WorldResources resources = WorldResources.Load();
            if (resources == null || resources.TerrainShader == null)
            {
                throw new InvalidOperationException("The terrain shader is missing (WorldResources).");
            }

            var material = new Material(resources.TerrainShader) { name = "LPW Terrain Runtime", hideFlags = HideFlags.DontSave };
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
