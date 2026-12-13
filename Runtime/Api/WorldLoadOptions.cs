using System;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Zones;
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

        /// <summary>
        /// What must be loaded within <see cref="ReadyRadius"/> before the load completes (RT-02, RT-12). Default: terrain
        /// visuals and collision, so the player can be placed safely. Collision is required only within the collision
        /// radius (<see cref="LayerRadii.TerrainCollision"/> in the world's settings).
        /// </summary>
        public ReadyFlags ReadyFlags = ReadyFlags.All;

        /// <summary>Receives load progress from 0 to 1 (fraction of required chunks active).</summary>
        public IProgress<float> Progress;

        /// <summary>Where runtime objects live (RT-04). Default: a dedicated additive scene.</summary>
        public WorldContainerMode ContainerMode = WorldContainerMode.AdditiveScene;

        /// <summary>Parent of the world root with <see cref="WorldContainerMode.ActiveScene"/>.</summary>
        public Transform Parent;

        /// <summary>
        /// Settings asset of the world (RT-40). Null uses the world asset's override, else the project-wide settings
        /// (<see cref="WorldSettings.LoadProjectSettings"/>), else built-in defaults.
        /// </summary>
        public WorldSettings SettingsAsset;

        /// <summary>
        /// Start values (radii, streaming, LOD, far distance) instead of the asset's: copied into <c>world.Settings</c>,
        /// whose presets still come from the resolved asset. Null uses the asset's values.
        /// </summary>
        public WorldSettingsValues Settings;

        /// <summary>
        /// PlayerPrefs key to restore saved settings from after the defaults are set (RT-42,
        /// <see cref="WorldSettingsPrefs"/>); empty restores nothing.
        /// </summary>
        public string PlayerPrefsKey;

        /// <summary>
        /// Archive to load instead of the world's default (<c>Baking.ArchivePaths.Resolve</c>): the bake cache in the
        /// editor, StreamingAssets in a player.
        /// </summary>
        public string ArchivePath;

        /// <summary>GameObject layer of the terrain renderers.</summary>
        public int RenderLayer;

        /// <summary>GameObject layer of the terrain colliders (TC-32). Default 0 (Default).</summary>
        public int CollisionLayer;

        /// <summary>
        /// Supplies the prefabs of GameObject-mode objects and elements (T-30, D-4). Null uses the world's
        /// <c>WorldPrefabRegistry</c> through a <see cref="Streaming.Assets.RegistryAssetProvider"/>; plug in Addressables or
        /// bundles here.
        /// </summary>
        public Streaming.Assets.IWorldAssetProvider AssetProvider;

        /// <summary>Defaults of dynamic objects (T-32); null uses the built-in defaults (Freeze for Tracked, Despawn for Spawned).</summary>
        public Dynamics.DynamicProfile DynamicProfile;

        /// <summary>Pool of Spawned dynamic objects (T-32, DY-09); null uses the world's prefab pool.</summary>
        public Dynamics.IWorldObjectPool DynamicPool;

        /// <summary>
        /// A saved runtime state to restore before anything streams in (T-33, RT-60): chopped trees and disabled objects
        /// never appear. Null for none.
        /// </summary>
        public WorldStateSnapshot State;

        /// <summary>Custom zone property types (T-34, ZN-02); null knows none.</summary>
        public ZoneTypeRegistry ZoneTypes;

        /// <summary>Tag of the terrain colliders (TC-32). Must exist in the project's tags. Default "Untagged".</summary>
        public string CollisionTag = "Untagged";

        /// <summary>Terrain LOD of the colliders (0 = the visible LOD0 surface, default; 1 = coarser and cheaper).</summary>
        public int CollisionLod;

        /// <summary>
        /// Creates renderers and buffers for the chunks around the initial position during the load (spread over
        /// frames), so streaming later creates none (RT-17). Default true.
        /// </summary>
        public bool Prewarm = true;

        /// <summary>Renderers prewarmed per terrain chunk (sections per chunk on average). Default 2.</summary>
        public float PrewarmSectionsPerChunk = 2f;

        /// <summary>Hide flags of everything the world creates (the editor's Streaming Preview uses DontSave).</summary>
        internal HideFlags HideFlags;
    }
}
