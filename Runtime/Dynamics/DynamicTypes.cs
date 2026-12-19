using LowPolyWorldbuilder.Core;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Dynamics
{
    /// <summary>How a dynamic object is bound to the world (DY-02).</summary>
    public enum DynamicMode
    {
        /// <summary>Authored in the World Scene, baked as a spawn record and instantiated when its home chunk loads.</summary>
        Spawned,

        /// <summary>Created by game code and registered: the world tracks its chunk and applies its unload policy.</summary>
        Tracked,

        /// <summary>Not affected by streaming (for example the player); can still be an interest source.</summary>
        Independent,
    }

    /// <summary>What happens when the chunk a tracked or spawned object stands in would unload (DY-03).</summary>
    public enum UnloadPolicy
    {
        /// <summary>The object pins its chunk, which then stays loaded at the configured detail.</summary>
        KeepChunkLoaded,

        /// <summary>Renderers, physics and scripts are paused and resume when the chunk loads again.</summary>
        Freeze,

        /// <summary>The object returns to the pool (spawned) or is deactivated, optionally respawning at its home position.</summary>
        Despawn,

        /// <summary>The object's <see cref="IWorldDynamicHandler"/> decides.</summary>
        Custom,
    }

    /// <summary>How much of a chunk <see cref="UnloadPolicy.KeepChunkLoaded"/> keeps loaded.</summary>
    public enum PinDetail
    {
        /// <summary>Terrain, object and foliage collision only.</summary>
        Collision,

        /// <summary>Every layer (visuals, foliage, objects and collision).</summary>
        Full,
    }

    /// <summary>Custom unload policy callbacks (DY-03 Custom).</summary>
    public interface IWorldDynamicHandler
    {
        /// <summary>The chunk the object stands in is no longer loaded (beyond every interest source).</summary>
        void OnChunkUnloading(WorldDynamic dynamic, ChunkCoord chunk);

        /// <summary>The chunk the object stands in is loaded again.</summary>
        void OnChunkLoaded(WorldDynamic dynamic, ChunkCoord chunk);
    }

    /// <summary>
    /// Freeze callbacks (DY-03, product owner T32-0): implement on a script of a dynamic object to pause and resume its own
    /// processes (pathfinding, timers, AI). Called on every implementing component of the object.
    /// </summary>
    public interface IWorldFreezable
    {
        /// <summary>
        /// True to skip the generic freeze (rigidbodies, renderers, colliders, animators and behaviours) for this object:
        /// the callbacks then do all the work.
        /// </summary>
        bool ReplacesGenericFreeze { get; }

        /// <summary>The object is being frozen.</summary>
        void OnWorldFreeze();

        /// <summary>The object resumes.</summary>
        void OnWorldResume();
    }

    /// <summary>Persistence hooks (DY-08): called when an object is frozen, despawned or respawned.</summary>
    public interface IWorldPersistent
    {
        /// <summary>The object's state as text (for example JSON).</summary>
        string CaptureState();

        /// <summary>Restores a state captured by <see cref="CaptureState"/> (or the authored parameters on the first spawn).</summary>
        void RestoreState(string state);
    }

    /// <summary>Callbacks of objects held by the collision guard that have no rigidbody (for example a character controller).</summary>
    public interface ICollisionGuardTarget
    {
        /// <summary>Hold still: the ground below is not loaded yet.</summary>
        void OnCollisionGuardHold();

        /// <summary>The ground is ready: move on.</summary>
        void OnCollisionGuardRelease();
    }

    /// <summary>Pool of spawned dynamic objects (DY-09). The default wraps the world's prefab pool; a game can replace it.</summary>
    public interface IWorldObjectPool
    {
        /// <summary>
        /// An active instance of a prefab placed at a transform in Unity space (null if the prefab is missing). With a
        /// shifted floating origin (T-43) the matrix is already relative to it.
        /// </summary>
        GameObject Spawn(int prefab, in float4x4 localToWorld, int layer, int tag);

        /// <summary>Returns an instance.</summary>
        void Despawn(int prefab, GameObject instance);
    }
}
