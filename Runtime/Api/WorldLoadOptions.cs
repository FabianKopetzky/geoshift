using System;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>Options of <see cref="WorldManager.LoadAsync"/> (RT-01).</summary>
    public sealed class WorldLoadOptions
    {
        /// <summary>
        /// Transform to stream around (usually the player or camera). When null, a point source at
        /// <see cref="InitialPosition"/> is used; add more sources later through <see cref="WorldInstance.Interests"/>.
        /// </summary>
        public Transform InterestTransform;

        /// <summary>Start position when there is no <see cref="InterestTransform"/>.</summary>
        public float3 InitialPosition;

        /// <summary>
        /// Radius in metres around the initial interest position that must be active before the load completes (RT-02).
        /// Default 128 m; 0 completes as soon as the world is set up.
        /// </summary>
        public float ReadyRadius = 128f;

        /// <summary>Receives load progress from 0 to 1 (fraction of required chunks active).</summary>
        public IProgress<float> Progress;

        /// <summary>Where runtime objects live (RT-04). Default: a dedicated additive scene.</summary>
        public WorldContainerMode ContainerMode = WorldContainerMode.AdditiveScene;

        /// <summary>Parent of the world root with <see cref="WorldContainerMode.ActiveScene"/>.</summary>
        public Transform Parent;

        /// <summary>Streaming radii of the initial interest source (RT-11).</summary>
        public LayerRadii Radii = LayerRadii.Default;

        /// <summary>Streaming tuning (RT-13 to RT-15).</summary>
        public StreamingSettings Streaming = StreamingSettings.Default;

        /// <summary>
        /// Archive to load instead of the world's default (<c>Baking.ArchivePaths.Resolve</c>): the bake cache in the
        /// editor, StreamingAssets in a player.
        /// </summary>
        public string ArchivePath;

        /// <summary>GameObject layer of the terrain renderers.</summary>
        public int RenderLayer;

        /// <summary>
        /// Creates renderers and buffers for the chunks around the initial position during the load (spread over
        /// frames), so streaming later creates none (RT-17). Default true.
        /// </summary>
        public bool Prewarm = true;

        /// <summary>Renderers prewarmed per terrain chunk (sections per chunk on average). Default 2.</summary>
        public float PrewarmSectionsPerChunk = 2f;
    }
}
