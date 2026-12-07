using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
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
    /// Loading (<c>LoadAsync</c>) arrives in T-17.
    /// </remarks>
    public static class WorldManager
    {
        private static readonly List<WorldInstance> s_Instances = new List<WorldInstance>();

        /// <summary>All currently registered worlds, in registration order.</summary>
        public static IReadOnlyList<WorldInstance> Instances => s_Instances;

        /// <summary>Adds a world to the registry. Called by <see cref="WorldInstance"/> itself.</summary>
        /// <param name="world">The world to add. Ignored if null or already registered.</param>
        internal static void Register(WorldInstance world)
        {
            if (world != null && !s_Instances.Contains(world))
            {
                s_Instances.Add(world);
            }
        }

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
