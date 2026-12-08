using System;
using UnityEngine;

namespace LowPolyWorldbuilder.Settings
{
    /// <summary>
    /// Streaming radius per content layer, in metres (RT-11). Each interest source has its own set. Defined in
    /// <c>Settings</c> and consumed by <c>Streaming</c> (DECISIONS.md O-2). Later layers add their radius here.
    /// </summary>
    [Serializable]
    public struct LayerRadii
    {
        /// <summary>Terrain meshes (LOD rings arrive in T-19).</summary>
        [Min(0f)] public float TerrainVisual;

        /// <summary>Terrain collision (T-18).</summary>
        [Min(0f)] public float TerrainCollision;

        /// <summary>RT-11 defaults: terrain visual 1.5 km, collision 150 m.</summary>
        public static LayerRadii Default => new LayerRadii { TerrainVisual = 1500f, TerrainCollision = 150f };
    }

    /// <summary>Tuning of the chunk streamer (RT-13 to RT-15).</summary>
    [Serializable]
    public struct StreamingSettings
    {
        /// <summary>Main-thread time per frame for streaming work (activation, mesh uploads), in milliseconds. Default 2.</summary>
        [Min(0.1f)] public float FrameBudgetMilliseconds;

        /// <summary>Most chunk loads (disk read and decode) in flight at once (RT-14). Default 8.</summary>
        [Min(1)] public int MaxConcurrentLoads;

        /// <summary>
        /// Hysteresis (RT-15): a chunk unloads only when it is this many metres beyond its layer's load radius.
        /// Default 32.
        /// </summary>
        [Min(0f)] public float UnloadMargin;

        /// <summary>
        /// How much the view direction shifts priorities (RT-14), 0 to 1: chunks straight ahead count as this much
        /// closer, chunks behind as this much farther. Default 0.5.
        /// </summary>
        [Range(0f, 1f)] public float ViewDirectionWeight;

        /// <summary>Defaults: 2 ms budget, 8 concurrent loads, 32 m margin, view weight 0.5.</summary>
        public static StreamingSettings Default => new StreamingSettings
        {
            FrameBudgetMilliseconds = 2f,
            MaxConcurrentLoads = 8,
            UnloadMargin = 32f,
            ViewDirectionWeight = 0.5f,
        };
    }
}
