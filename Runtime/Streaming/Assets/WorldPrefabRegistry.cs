using System;
using System.Collections.Generic;
using UnityEngine;

namespace LowPolyWorldbuilder.Streaming.Assets
{
    /// <summary>When a streamed GameObject (a GameObject-mode object or a world element) is loaded (WE-02).</summary>
    public enum ElementLoadRule : byte
    {
        /// <summary>With the chunks it overlaps (default).</summary>
        WithChunk = 0,

        /// <summary>When an interest source is within its load distance, regardless of chunks.</summary>
        ByDistance = 1,

        /// <summary>For the whole session.</summary>
        Always = 2,
    }

    /// <summary>
    /// A streamed GameObject that is not tied to chunks (T-30): an element with the By distance or Always rule.
    /// </summary>
    [Serializable]
    public struct GlobalPlacement
    {
        /// <summary>64-bit key of the object's GUID.</summary>
        public ulong Key;

        /// <summary>Prefab index in the registry.</summary>
        public int Prefab;

        /// <summary>Root transform in world space.</summary>
        public Matrix4x4 LocalToWorld;

        /// <summary>World bounds (distances are measured to them).</summary>
        public Bounds Bounds;

        /// <summary>Load rule (By distance or Always).</summary>
        public ElementLoadRule Rule;

        /// <summary>Load distance in metres for By distance.</summary>
        public float LoadDistance;

        /// <summary>GameObject layer.</summary>
        public int Layer;

        /// <summary>Tag index into <see cref="WorldPrefabRegistry.Tags"/>, -1 for untagged.</summary>
        public int Tag;

        /// <summary>Active state of the root.</summary>
        public bool Active;
    }

    /// <summary>
    /// A Spawned dynamic object (T-32, DY-02): authored in the World Scene, instantiated when its home chunk loads.
    /// </summary>
    [Serializable]
    public struct SpawnRecord
    {
        /// <summary>The object's GUID (state is kept per GUID across despawn and respawn).</summary>
        public string Guid;

        /// <summary>Prefab index in the registry.</summary>
        public int Prefab;

        /// <summary>Home transform in world space.</summary>
        public Matrix4x4 LocalToWorld;

        /// <summary>GameObject layer.</summary>
        public int Layer;

        /// <summary>Tag index, -1 for untagged.</summary>
        public int Tag;

        /// <summary>Free-form parameters authored on the object, handed to <c>IWorldPersistent.RestoreState</c> on the first spawn.</summary>
        public string Parameters;
    }

    /// <summary>
    /// The prefabs of a world's streamed GameObjects (T-30, decision D-4): prefab assets used by GameObject-mode objects
    /// and elements, the prefab variants and one-off prefabs the bake generates, the tags they use, and the placements
    /// loaded by distance or always. Written by the bake into the data folder; read only through an
    /// <see cref="IWorldAssetProvider"/>, so a game can replace it with Addressables or its own bundles.
    /// </summary>
    public sealed class WorldPrefabRegistry : ScriptableObject
    {
        [SerializeField] private string _hash = "";
        [SerializeField] private List<GameObject> _prefabs = new List<GameObject>();
        [SerializeField] private List<string> _tags = new List<string>();
        [SerializeField] private List<GlobalPlacement> _globals = new List<GlobalPlacement>();
        [SerializeField] private List<SpawnRecord> _spawns = new List<SpawnRecord>();

        /// <summary>Content hash; equal hashes mean nothing changed.</summary>
        public string Hash => _hash;

        /// <summary>Prefabs; baked chunks refer to them by index.</summary>
        public IReadOnlyList<GameObject> Prefabs => _prefabs;

        /// <summary>Tags; baked chunks refer to them by index.</summary>
        public IReadOnlyList<string> Tags => _tags;

        /// <summary>Placements loaded by distance or always.</summary>
        public IReadOnlyList<GlobalPlacement> Globals => _globals;

        /// <summary>Spawned dynamic objects (T-32).</summary>
        public IReadOnlyList<SpawnRecord> Spawns => _spawns;

        /// <summary>Replaces the spawn records (the bake, T-32).</summary>
        public void SetSpawns(List<SpawnRecord> spawns) => _spawns = spawns ?? new List<SpawnRecord>();

        /// <summary>Replaces the content (the bake).</summary>
        public void SetContent(List<GameObject> prefabs, List<string> tags, List<GlobalPlacement> globals, string hash)
        {
            _prefabs = prefabs ?? new List<GameObject>();
            _tags = tags ?? new List<string>();
            _globals = globals ?? new List<GlobalPlacement>();
            _hash = hash ?? "";
        }

        /// <summary>Copies another registry's content.</summary>
        public void CopyFrom(WorldPrefabRegistry other)
        {
            SetContent(new List<GameObject>(other._prefabs), new List<string>(other._tags), new List<GlobalPlacement>(other._globals), other._hash);
            SetSpawns(new List<SpawnRecord>(other._spawns));
        }
    }

    /// <summary>
    /// Supplies the prefabs of streamed GameObjects by registry index (D-4). The default
    /// <see cref="RegistryAssetProvider"/> holds direct references (resident); an Addressables or bundle provider loads on
    /// <see cref="Request"/> and reports <see cref="IsReady"/> when the prefab can be instantiated.
    /// </summary>
    public interface IWorldAssetProvider
    {
        /// <summary>Number of prefabs.</summary>
        int PrefabCount { get; }

        /// <summary>Starts loading a prefab (called when a chunk that uses it starts loading).</summary>
        void Request(int index);

        /// <summary>True if <see cref="GetPrefab"/> returns the loaded prefab.</summary>
        bool IsReady(int index);

        /// <summary>The prefab (null if it is missing or not ready).</summary>
        GameObject GetPrefab(int index);

        /// <summary>Drops one request (the provider may unload the prefab when none remain).</summary>
        void Release(int index);
    }

    /// <summary>The default provider: prefabs referenced directly by a <see cref="WorldPrefabRegistry"/>, always ready.</summary>
    public sealed class RegistryAssetProvider : IWorldAssetProvider
    {
        private readonly WorldPrefabRegistry _registry;

        /// <summary>Creates a provider over a registry (null has no prefabs).</summary>
        public RegistryAssetProvider(WorldPrefabRegistry registry)
        {
            _registry = registry;
        }

        /// <inheritdoc/>
        public int PrefabCount => _registry != null ? _registry.Prefabs.Count : 0;

        /// <inheritdoc/>
        public void Request(int index)
        {
        }

        /// <inheritdoc/>
        public bool IsReady(int index) => (uint)index < (uint)PrefabCount;

        /// <inheritdoc/>
        public GameObject GetPrefab(int index) => (uint)index < (uint)PrefabCount ? _registry.Prefabs[index] : null;

        /// <inheritdoc/>
        public void Release(int index)
        {
        }
    }
}
