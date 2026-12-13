using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Dynamics;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Settings;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// Every event of one loaded world in one place (T-33, RT-52). Use <c>world.Events</c>; to see the first chunks load,
    /// subscribe in <see cref="WorldManager.OnWorldLoading"/>. World loaded and unloaded are on <see cref="WorldManager"/>.
    /// </summary>
    /// <remarks>
    /// Order while loading: <see cref="WorldManager.OnWorldLoading"/>, then <see cref="OnChunkLoaded"/> as terrain chunks
    /// appear (and <see cref="OnAreaReady"/> for watches that become ready), then <see cref="WorldManager.OnWorldLoaded"/>
    /// once the ready radius is loaded. Order while unloading: <see cref="OnUnloading"/>, <see cref="OnChunkUnloaded"/>
    /// for every loaded chunk, then <see cref="WorldManager.OnWorldUnloaded"/>. All events are raised on the main thread.
    /// Zone events follow with the zone tickets (T-34 on).
    /// </remarks>
    public sealed class WorldEvents
    {
        internal WorldEvents()
        {
        }

        /// <summary>A terrain chunk became visible (its terrain mesh is active).</summary>
        public event Action<ChunkCoord> OnChunkLoaded;

        /// <summary>A terrain chunk was unloaded.</summary>
        public event Action<ChunkCoord> OnChunkUnloaded;

        /// <summary>Any streaming layer's chunk became active (true) or inactive (false): layer index, chunk.</summary>
        public event Action<int, ChunkCoord, bool> OnLayerChunkChanged;

        /// <summary>A watched area became ready (<see cref="WorldInstance.WatchArea"/>).</summary>
        public event Action<AreaWatch> OnAreaReady;

        /// <summary>Runtime settings changed.</summary>
        public event Action<WorldRuntimeSettings> OnSettingsChanged;

        /// <summary>An object was enabled or disabled (GUID, enabled).</summary>
        public event Action<string, bool> OnObjectEnabledChanged;

        /// <summary>A foliage instance was removed (true) or restored (false).</summary>
        public event Action<FoliageInstanceId, bool> OnFoliageChanged;

        /// <summary>A snapshot was restored.</summary>
        public event Action<WorldStateSnapshot> OnStateRestored;

        /// <summary>A dynamic object entered a chunk (DY-04).</summary>
        public event Action<WorldDynamic, ChunkCoord> OnDynamicEnteredChunk;

        /// <summary>A dynamic object left a chunk.</summary>
        public event Action<WorldDynamic, ChunkCoord> OnDynamicLeftChunk;

        /// <summary>A dynamic object was frozen.</summary>
        public event Action<WorldDynamic> OnDynamicFrozen;

        /// <summary>A frozen dynamic object resumed.</summary>
        public event Action<WorldDynamic> OnDynamicResumed;

        /// <summary>A dynamic object was spawned (or a despawned Tracked object came back).</summary>
        public event Action<WorldDynamic> OnDynamicSpawned;

        /// <summary>A dynamic object is being despawned.</summary>
        public event Action<WorldDynamic> OnDynamicDespawned;

        /// <summary>The world starts unloading (everything is still loaded).</summary>
        public event Action<WorldInstance> OnUnloading;

        internal void RaiseLayerChunk(int layer, ChunkCoord chunk, bool active, int terrainLayer)
        {
            OnLayerChunkChanged?.Invoke(layer, chunk, active);
            if (layer == terrainLayer)
            {
                (active ? OnChunkLoaded : OnChunkUnloaded)?.Invoke(chunk);
            }
        }

        internal void RaiseAreaReady(AreaWatch watch) => OnAreaReady?.Invoke(watch);

        internal void RaiseSettingsChanged(WorldRuntimeSettings settings) => OnSettingsChanged?.Invoke(settings);

        internal void RaiseObjectEnabled(string guid, bool enabled) => OnObjectEnabledChanged?.Invoke(guid, enabled);

        internal void RaiseFoliage(FoliageInstanceId id, bool removed) => OnFoliageChanged?.Invoke(id, removed);

        internal void RaiseStateRestored(WorldStateSnapshot snapshot) => OnStateRestored?.Invoke(snapshot);

        internal void RaiseEntered(WorldDynamic d, ChunkCoord chunk) => OnDynamicEnteredChunk?.Invoke(d, chunk);

        internal void RaiseLeft(WorldDynamic d, ChunkCoord chunk) => OnDynamicLeftChunk?.Invoke(d, chunk);

        internal void RaiseFrozen(WorldDynamic d) => OnDynamicFrozen?.Invoke(d);

        internal void RaiseResumed(WorldDynamic d) => OnDynamicResumed?.Invoke(d);

        internal void RaiseSpawned(WorldDynamic d) => OnDynamicSpawned?.Invoke(d);

        internal void RaiseDespawned(WorldDynamic d) => OnDynamicDespawned?.Invoke(d);

        internal void RaiseUnloading(WorldInstance world) => OnUnloading?.Invoke(world);
    }
}
