using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Streaming.Colliders;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Streaming.Assets
{
    /// <summary>
    /// Pools instances of streamed prefabs per registry index (T-30, PO-05 GameObject mode): a released instance is
    /// deactivated and reused for the next placement of the same prefab, so streaming instantiates nothing after warm-up.
    /// <see cref="Activated"/> and <see cref="Releasing"/> let systems such as the light budget follow live instances.
    /// </summary>
    public sealed class PrefabInstancePool : IDisposable
    {
        private readonly IWorldAssetProvider _provider;
        private readonly Transform _parent;
        private readonly HideFlags _hideFlags;
        private readonly List<Stack<GameObject>> _free = new List<Stack<GameObject>>();
        private readonly List<GameObject> _all = new List<GameObject>(64);
        private readonly IReadOnlyList<string> _tags;
        private bool _disposed;

        /// <summary>Creates an empty pool.</summary>
        /// <param name="provider">Supplies the prefabs.</param>
        /// <param name="tags">Tag names by index (null for none).</param>
        /// <param name="parent">Parent of the instances (the world's runtime root, at the origin).</param>
        /// <param name="hideFlags">Hide flags of the instances.</param>
        public PrefabInstancePool(IWorldAssetProvider provider, IReadOnlyList<string> tags, Transform parent, HideFlags hideFlags = HideFlags.None)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            _tags = tags;
            _parent = parent;
            _hideFlags = hideFlags;
        }

        /// <summary>Raised after an instance is placed and activated.</summary>
        public event Action<GameObject> Activated;

        /// <summary>Raised before an instance is deactivated and returned.</summary>
        public event Action<GameObject> Releasing;

        /// <summary>The provider.</summary>
        public IWorldAssetProvider Provider => _provider;

        /// <summary>Instances created so far.</summary>
        public int CreatedCount => _all.Count;

        /// <summary>Instances handed out.</summary>
        public int ActiveCount { get; private set; }

        /// <summary>Creates inactive instances of a prefab up front.</summary>
        public void Prewarm(int prefab, int count)
        {
            Stack<GameObject> free = FreeOf(prefab);
            while (free.Count < count)
            {
                GameObject go = Create(prefab);
                if (go == null)
                {
                    return;
                }

                free.Push(go);
            }
        }

        /// <summary>
        /// Takes an instance of a prefab and places it (position, rotation and scale from the matrix), with the layer, tag
        /// and active state of the placement. Returns null if the prefab is missing or not ready.
        /// </summary>
        public GameObject Acquire(int prefab, in float4x4 localToWorld, int layer, int tag, bool active)
        {
            if (!_provider.IsReady(prefab))
            {
                return null;
            }

            Stack<GameObject> free = FreeOf(prefab);
            GameObject go = null;
            while (free.Count > 0 && go == null)
            {
                go = free.Pop(); // destroyed instances (scene unload) are skipped
            }

            go ??= Create(prefab);
            if (go == null)
            {
                return null;
            }

            ColliderProxyPool.Decompose(localToWorld, out float3 position, out quaternion rotation, out float3 scale);
            Transform t = go.transform;
            t.SetPositionAndRotation(position, rotation);
            t.localScale = scale;
            go.layer = layer;
            string tagName = _tags != null && (uint)tag < (uint)_tags.Count ? _tags[tag] : "Untagged";
            if (!go.CompareTag(tagName))
            {
                go.tag = tagName;
            }

            ActiveCount++;
            if (active)
            {
                go.SetActive(true);
            }

            Activated?.Invoke(go);
            return go;
        }

        /// <summary>Returns an instance to its prefab's pool.</summary>
        public void Release(int prefab, GameObject instance)
        {
            if (instance == null)
            {
                return;
            }

            Releasing?.Invoke(instance);
            ActiveCount--;
            instance.SetActive(false);
            FreeOf(prefab).Push(instance);
        }

        /// <summary>Destroys every instance.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (GameObject go in _all)
            {
                if (go == null)
                {
                    continue;
                }

                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(go);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }

            _all.Clear();
            _free.Clear();
            ActiveCount = 0;
        }

        private Stack<GameObject> FreeOf(int prefab)
        {
            while (_free.Count <= prefab)
            {
                _free.Add(new Stack<GameObject>(4));
            }

            return _free[prefab];
        }

        private GameObject Create(int prefab)
        {
            GameObject source = _provider.GetPrefab(prefab);
            if (source == null)
            {
                return null;
            }

            // Created once per pooled instance (warm-up); it waits inactive until it is placed.
            GameObject go = UnityEngine.Object.Instantiate(source, _parent, false);
            go.SetActive(false);
            go.hideFlags = _hideFlags;
            go.name = source.name;
            _all.Add(go);
            return go;
        }
    }
}
