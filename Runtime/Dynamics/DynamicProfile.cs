using UnityEngine;

namespace LowPolyWorldbuilder.Dynamics
{
    /// <summary>
    /// Defaults of dynamic objects (T-32, DY-03, DY-04): unload policies per mode, the pin detail of Keep Chunk Loaded, and
    /// the membership schedule. Assign one in <c>WorldLoadOptions.DynamicProfile</c>; without one the defaults apply.
    /// </summary>
    [CreateAssetMenu(menuName = "Low Poly Worldbuilder/Dynamic Profile", fileName = "DynamicProfile", order = 30)]
    public sealed class DynamicProfile : ScriptableObject
    {
        /// <summary>Policy of Tracked objects without their own. Default Freeze.</summary>
        public UnloadPolicy TrackedPolicy = UnloadPolicy.Freeze;

        /// <summary>Policy of Spawned objects without their own. Default Despawn.</summary>
        public UnloadPolicy SpawnedPolicy = UnloadPolicy.Despawn;

        /// <summary>What Keep Chunk Loaded keeps. Default Collision.</summary>
        public PinDetail PinDetail = PinDetail.Collision;

        /// <summary>Seconds between membership updates of one object. Default 0.2.</summary>
        [Min(0f)] public float UpdateInterval = 0.2f;

        /// <summary>An object that moved this far is updated before its interval ends (metres). Default 2.</summary>
        [Min(0f)] public float MinMove = 2f;

        /// <summary>Most membership updates per frame. Default 64.</summary>
        [Min(1)] public int MaxUpdatesPerFrame = 64;

        /// <summary>An object changes chunk only once it is this far inside the new one (metres). Default 2.</summary>
        [Min(0f)] public float Hysteresis = 2f;

        /// <summary>
        /// Keep Chunk Loaded pins every chunk within this many metres of the object, so the chunk ahead is loaded before a
        /// moving platform or patrol crosses the border. Default 8.
        /// </summary>
        [Min(0f)] public float PinMargin = 8f;

        /// <summary>A move longer than this between two updates counts as a teleport: the collision guard holds the object. Default 20 m.</summary>
        [Min(0f)] public float TeleportDistance = 20f;

        /// <summary>Radius around an object that must have collision before the guard releases it (metres). Default 2.</summary>
        [Min(0f)] public float GuardRadius = 2f;
    }
}
