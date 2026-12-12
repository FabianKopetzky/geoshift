using System;
using System.Collections.Generic;
using UnityEngine;

namespace LowPolyWorldbuilder.Streaming.Colliders
{
    /// <summary>Collider kind of a <see cref="ColliderTemplate"/>.</summary>
    public enum ColliderShape : byte
    {
        /// <summary>A <see cref="BoxCollider"/>.</summary>
        Box = 0,

        /// <summary>A <see cref="SphereCollider"/>.</summary>
        Sphere = 1,

        /// <summary>A <see cref="CapsuleCollider"/>.</summary>
        Capsule = 2,

        /// <summary>A <see cref="MeshCollider"/>.</summary>
        Mesh = 3,
    }

    /// <summary>
    /// One collider of a placed object or foliage prefab, relative to the prefab root (T-29, PO-06). Streaming layers
    /// apply it to a pooled proxy from <see cref="ColliderProxyPool"/>; the authoring GameObject is not needed at runtime.
    /// </summary>
    /// <remarks>Shared by objects and foliage, so it lives in <c>Streaming</c> (content modules do not reference each other).</remarks>
    [Serializable]
    public sealed class ColliderTemplate
    {
        /// <summary>Collider kind.</summary>
        public ColliderShape Shape;

        /// <summary>The collider's transform relative to the prefab root.</summary>
        public Matrix4x4 LocalToRoot = Matrix4x4.identity;

        /// <summary>Centre in the collider's local space (box, sphere, capsule).</summary>
        public Vector3 Center;

        /// <summary>Box size.</summary>
        public Vector3 Size = Vector3.one;

        /// <summary>Sphere or capsule radius.</summary>
        public float Radius = 0.5f;

        /// <summary>Capsule height.</summary>
        public float Height = 2f;

        /// <summary>Capsule axis: 0 = X, 1 = Y, 2 = Z.</summary>
        public int Direction = 1;

        /// <summary>Mesh of a mesh collider.</summary>
        public Mesh Mesh;

        /// <summary>Convex mesh collider.</summary>
        public bool Convex;

        /// <summary>Trigger collider.</summary>
        public bool IsTrigger;

        /// <summary>Physics material (null for the default).</summary>
        public PhysicsMaterial Material;

        /// <summary>A template from a collider component; null for collider kinds that are not supported (terrain, wheel).</summary>
        /// <param name="collider">The collider.</param>
        /// <param name="rootWorldToLocal">World-to-local matrix of the prefab root.</param>
        public static ColliderTemplate FromCollider(Collider collider, Matrix4x4 rootWorldToLocal)
        {
            if (collider == null)
            {
                return null;
            }

            var t = new ColliderTemplate
            {
                LocalToRoot = rootWorldToLocal * collider.transform.localToWorldMatrix,
                IsTrigger = collider.isTrigger,
                Material = collider.sharedMaterial,
            };
            switch (collider)
            {
                case BoxCollider box:
                    t.Shape = ColliderShape.Box;
                    t.Center = box.center;
                    t.Size = box.size;
                    return t;
                case SphereCollider sphere:
                    t.Shape = ColliderShape.Sphere;
                    t.Center = sphere.center;
                    t.Radius = sphere.radius;
                    return t;
                case CapsuleCollider capsule:
                    t.Shape = ColliderShape.Capsule;
                    t.Center = capsule.center;
                    t.Radius = capsule.radius;
                    t.Height = capsule.height;
                    t.Direction = capsule.direction;
                    return t;
                case MeshCollider mesh when mesh.sharedMesh != null:
                    t.Shape = ColliderShape.Mesh;
                    t.Mesh = mesh.sharedMesh;
                    t.Convex = mesh.convex;
                    return t;
                default:
                    return null;
            }
        }

        /// <summary>Adds templates for the enabled colliders of active GameObjects under <paramref name="root"/>.</summary>
        /// <returns>The number of templates added.</returns>
        public static int Extract(GameObject root, List<ColliderTemplate> output)
        {
            if (root == null)
            {
                return 0;
            }

            int added = 0;
            Matrix4x4 toRoot = root.transform.worldToLocalMatrix;
            foreach (Collider c in root.GetComponentsInChildren<Collider>(false))
            {
                if (!c.enabled)
                {
                    continue;
                }

                ColliderTemplate t = FromCollider(c, toRoot);
                if (t != null)
                {
                    output.Add(t);
                    added++;
                }
            }

            return added;
        }

        /// <summary>A box template around local bounds.</summary>
        public static ColliderTemplate BoxAround(Bounds bounds) => new ColliderTemplate { Shape = ColliderShape.Box, Center = bounds.center, Size = bounds.size };

        /// <summary>A vertical capsule along the root's Y axis (a tree trunk).</summary>
        public static ColliderTemplate Trunk(float radius, float bottom, float top)
        {
            float height = Mathf.Max(top - bottom, radius * 2f);
            return new ColliderTemplate { Shape = ColliderShape.Capsule, Center = new Vector3(0f, bottom + height * 0.5f, 0f), Radius = radius, Height = height, Direction = 1 };
        }

        /// <summary>Applies the shape settings to a collider of the matching kind.</summary>
        public void ApplyTo(Collider collider)
        {
            collider.isTrigger = IsTrigger;
            collider.sharedMaterial = Material;
            switch (collider)
            {
                case BoxCollider box:
                    box.center = Center;
                    box.size = Size;
                    break;
                case SphereCollider sphere:
                    sphere.center = Center;
                    sphere.radius = Radius;
                    break;
                case CapsuleCollider capsule:
                    capsule.center = Center;
                    capsule.radius = Radius;
                    capsule.height = Height;
                    capsule.direction = Direction;
                    break;
                case MeshCollider mesh:
                    if (mesh.convex != Convex)
                    {
                        mesh.convex = Convex;
                    }

                    if (mesh.sharedMesh != Mesh)
                    {
                        mesh.sharedMesh = Mesh;
                    }

                    break;
            }
        }

        /// <summary>Appends the template's content to a hash (bake change detection; values rounded to 1e-4 so round-off between copies does not count).</summary>
        public void AppendTo(ref Hash128 hash)
        {
            hash.Append((int)Shape);
            for (int i = 0; i < 16; i++)
            {
                hash.Append(Quantize(LocalToRoot[i]));
            }

            hash.Append(Quantize(Center.x));
            hash.Append(Quantize(Center.y));
            hash.Append(Quantize(Center.z));
            hash.Append(Quantize(Size.x));
            hash.Append(Quantize(Size.y));
            hash.Append(Quantize(Size.z));
            hash.Append(Quantize(Radius));
            hash.Append(Quantize(Height));
            hash.Append(Direction);
            hash.Append(Mesh != null ? Mesh.name + Mesh.vertexCount : "");
            hash.Append(Convex ? 1 : 0);
            hash.Append(IsTrigger ? 1 : 0);
            hash.Append(Material != null ? Material.name : "");
        }

        private static int Quantize(float value) => (int)Mathf.Round(value * 1e4f);
    }
}
