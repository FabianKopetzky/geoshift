using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Streaming.Colliders
{
    /// <summary>A pooled GameObject carrying one collider, placed from a <see cref="ColliderTemplate"/>.</summary>
    public sealed class ColliderProxy
    {
        internal ColliderProxy(GameObject gameObject, Collider collider, ColliderShape shape)
        {
            GameObject = gameObject;
            Collider = collider;
            Shape = shape;
        }

        /// <summary>The proxy object.</summary>
        public GameObject GameObject { get; }

        /// <summary>Its collider.</summary>
        public Collider Collider { get; }

        /// <summary>Collider kind.</summary>
        public ColliderShape Shape { get; }

        /// <summary>True while the proxy is handed out.</summary>
        public bool InUse { get; internal set; }
    }

    /// <summary>
    /// Pool of collider proxies (T-29, PO-06): plain GameObjects with one Box, Sphere, Capsule or Mesh collider each,
    /// shared by the object and foliage collision layers. Acquiring and releasing allocates nothing after warm-up.
    /// </summary>
    public sealed class ColliderProxyPool : IDisposable
    {
        private readonly Transform _parent;
        private readonly HideFlags _hideFlags;
        // Free lists, used as stacks. Their capacity grows with the proxies created (T-43), so releasing never allocates.
        private readonly List<ColliderProxy>[] _free = { new List<ColliderProxy>(64), new List<ColliderProxy>(64), new List<ColliderProxy>(64), new List<ColliderProxy>(16) };
        private readonly int[] _created = new int[4];
        private readonly List<ColliderProxy> _all = new List<ColliderProxy>(256);
        private bool _disposed;

        /// <summary>Creates an empty pool.</summary>
        /// <param name="parent">Parent of the proxies (the world's runtime root, at the origin).</param>
        /// <param name="hideFlags">Hide flags of the created objects.</param>
        public ColliderProxyPool(Transform parent, HideFlags hideFlags = HideFlags.None)
        {
            _parent = parent;
            _hideFlags = hideFlags;
        }

        /// <summary>Proxies handed out.</summary>
        public int ActiveCount { get; private set; }

        /// <summary>Proxies created so far.</summary>
        public int CreatedCount => _all.Count;

        /// <summary>Creates proxies of one kind up front.</summary>
        public void Prewarm(ColliderShape shape, int count)
        {
            List<ColliderProxy> free = _free[(int)shape];
            while (free.Count < count)
            {
                free.Add(Create(shape));
            }
        }

        /// <summary>Takes a proxy, applies the template and places it at <c>rootToWorld × template.LocalToRoot</c>.</summary>
        /// <param name="template">The collider.</param>
        /// <param name="rootToWorld">The prefab root's transform in world space.</param>
        /// <param name="layer">GameObject layer of the proxy.</param>
        public ColliderProxy Acquire(ColliderTemplate template, in float4x4 rootToWorld, int layer)
        {
            if (template == null)
            {
                throw new ArgumentNullException(nameof(template));
            }

            List<ColliderProxy> free = _free[(int)template.Shape];
            ColliderProxy proxy;
            if (free.Count > 0)
            {
                proxy = free[free.Count - 1];
                free.RemoveAt(free.Count - 1);
            }
            else
            {
                proxy = Create(template.Shape);
            }
            float4x4 m = math.mul(rootToWorld, (float4x4)template.LocalToRoot);
            Decompose(m, out float3 position, out quaternion rotation, out float3 scale);
            Transform t = proxy.GameObject.transform;
            t.SetLocalPositionAndRotation(position, rotation); // relative to the runtime root: absolute world coordinates (T-43)
            t.localScale = scale;
            proxy.GameObject.layer = layer;
            template.ApplyTo(proxy.Collider);
            proxy.Collider.enabled = true; // a hidden object's proxy (T-33) comes back enabled
            proxy.GameObject.SetActive(true);
            proxy.InUse = true;
            ActiveCount++;
            return proxy;
        }

        /// <summary>Returns a proxy to the pool (it is deactivated).</summary>
        public void Release(ColliderProxy proxy)
        {
            if (proxy == null || !proxy.InUse)
            {
                return;
            }

            proxy.InUse = false;
            ActiveCount--;
            if (proxy.GameObject != null)
            {
                proxy.GameObject.SetActive(false);
            }

            _free[(int)proxy.Shape].Add(proxy);
        }

        /// <summary>Destroys every proxy.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (ColliderProxy p in _all)
            {
                if (p.GameObject == null)
                {
                    continue;
                }

                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(p.GameObject);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(p.GameObject);
                }
            }

            _all.Clear();
            foreach (List<ColliderProxy> s in _free)
            {
                s.Clear();
            }

            ActiveCount = 0;
        }

        /// <summary>Splits a matrix into translation, rotation and per-axis scale (shear is dropped; a mirror flips X).</summary>
        public static void Decompose(in float4x4 m, out float3 position, out quaternion rotation, out float3 scale)
        {
            position = m.c3.xyz;
            float3 x = m.c0.xyz, y = m.c1.xyz, z = m.c2.xyz;
            scale = new float3(math.length(x), math.length(y), math.length(z));
            if (math.dot(math.cross(x, y), z) < 0f)
            {
                scale.x = -scale.x;
                x = -x;
            }

            float3 forward = scale.z > 1e-8f ? z / scale.z : new float3(0f, 0f, 1f);
            float3 up = math.abs(scale.y) > 1e-8f ? y / math.abs(scale.y) : new float3(0f, 1f, 0f);
            rotation = quaternion.LookRotationSafe(forward, up);
        }

        private ColliderProxy Create(ColliderShape shape)
        {
            var go = new GameObject("LPW Collider") { hideFlags = _hideFlags };
            go.SetActive(false);
            if (_parent != null)
            {
                go.transform.SetParent(_parent, false);
            }

            Collider collider;
            switch (shape)
            {
                case ColliderShape.Sphere:
                    collider = go.AddComponent<SphereCollider>();
                    break;
                case ColliderShape.Capsule:
                    collider = go.AddComponent<CapsuleCollider>();
                    break;
                case ColliderShape.Mesh:
                    collider = go.AddComponent<MeshCollider>();
                    break;
                default:
                    collider = go.AddComponent<BoxCollider>();
                    break;
            }

            var proxy = new ColliderProxy(go, collider, shape);
            _all.Add(proxy);
            List<ColliderProxy> free = _free[(int)shape];
            if (++_created[(int)shape] > free.Capacity)
            {
                free.Capacity = Math.Max(free.Capacity * 2, _created[(int)shape]); // room for every proxy of this shape
            }

            return proxy;
        }
    }
}
