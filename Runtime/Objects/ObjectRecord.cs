using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Streaming.Assets;
using LowPolyWorldbuilder.Streaming.Colliders;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>One drawable piece of a prototype LOD: a submesh with its material and its transform relative to the object root.</summary>
    [Serializable]
    public struct ObjectMeshPart
    {
        /// <summary>The mesh.</summary>
        public Mesh Mesh;

        /// <summary>Submesh index.</summary>
        public int SubMesh;

        /// <summary>Material of the submesh.</summary>
        public Material Material;

        /// <summary>Renderer transform relative to the object root.</summary>
        public Matrix4x4 LocalToRoot;
    }

    /// <summary>One LOD level of a prototype.</summary>
    [Serializable]
    public sealed class ObjectLod
    {
        /// <summary>LODGroup screen-relative transition height (the level is used above it); 0 without a LODGroup.</summary>
        public float ScreenRelativeHeight;

        /// <summary>The parts drawn at this level.</summary>
        public List<ObjectMeshPart> Parts = new List<ObjectMeshPart>();
    }

    /// <summary>
    /// What a placed object looks like and collides with, relative to its root (T-29): LOD levels of mesh parts, bounds,
    /// render settings and collider templates. Objects with the same content share one prototype, so 200 copies of a
    /// rock draw as one instanced batch per LOD.
    /// </summary>
    [Serializable]
    public sealed class ObjectPrototype
    {
        /// <summary>Display name (the first object's name).</summary>
        public string Name = "";

        /// <summary>Content hash (meshes, materials, transforms, LODs, colliders and render settings).</summary>
        public string Hash = "";

        /// <summary>LOD levels, finest first. An object without a LODGroup has one level.</summary>
        public List<ObjectLod> Lods = new List<ObjectLod>();

        /// <summary>Bounds of LOD0 relative to the root.</summary>
        public Bounds Bounds;

        /// <summary>True if the object has a LODGroup.</summary>
        public bool HasLodGroup;

        /// <summary>LODGroup size relative to the root (screen-height switches); 0 without a LODGroup.</summary>
        public float LodSize;

        /// <summary>Cull distance in metres; 0 for none.</summary>
        public float CullDistance;

        /// <summary>Shadow casting of the renderers.</summary>
        public ShadowCastingMode Shadows = ShadowCastingMode.On;

        /// <summary>True if the renderers receive shadows.</summary>
        public bool ReceiveShadows = true;

        /// <summary>GameObject layer of the object (renderers and colliders).</summary>
        public int Layer;

        /// <summary>Colliders relative to the root.</summary>
        public List<ColliderTemplate> Colliders = new List<ColliderTemplate>();

        /// <summary>True if every LOD0 mesh can be read and is made of triangles (required by Merged).</summary>
        public bool Mergeable = true;

        /// <summary>Number of LOD levels.</summary>
        public int LodCount => Lods.Count;
    }

    /// <summary>
    /// A placed object as baked (T-29, PO-02): GUID, prototype, transform, world bounds and the resolved batch mode.
    /// GameObject-mode records also carry the prefab index, active state, layer, tag and load rule (T-30).
    /// </summary>
    [Serializable]
    public struct ObjectRecord
    {
        /// <summary>The object's GUID (<see cref="WorldObject.Guid"/>).</summary>
        public string Guid;

        /// <summary>Index into <see cref="WorldObjectRegistry.Prototypes"/> (-1 for GameObject records without meshes).</summary>
        public int Prototype;

        /// <summary>Resolved batch mode: Merged, Instanced or GameObject (never Auto).</summary>
        public ObjectBatchMode Mode;

        /// <summary>Root transform in world space.</summary>
        public Matrix4x4 LocalToWorld;

        /// <summary>World bounds of the renderers (chunk assignment, CH-05).</summary>
        public Bounds Bounds;

        /// <summary>
        /// GameObject mode: index of the prefab (or generated variant or one-off prefab) in the world's
        /// <c>WorldPrefabRegistry</c>; -1 otherwise (T-30, decision D-4: no direct prefab reference here).
        /// </summary>
        public int PrefabIndex;

        /// <summary>GameObject mode: index of <see cref="Tag"/> in the prefab registry's tags (-1 for untagged).</summary>
        public int TagIndex;

        /// <summary>Active state of the root (GameObject mode).</summary>
        public bool Active;

        /// <summary>When a GameObject-mode object is loaded: with its chunks, by distance or always (WE-02).</summary>
        public ElementLoadRule LoadRule;

        /// <summary>Load distance in metres for <see cref="ElementLoadRule.ByDistance"/>.</summary>
        public float LoadDistance;

        /// <summary>GameObject layer.</summary>
        public int Layer;

        /// <summary>Tag.</summary>
        public string Tag;

        /// <summary>64-bit key of <see cref="Guid"/>.</summary>
        public ulong Key => WorldObject.KeyOf(Guid);
    }
}
