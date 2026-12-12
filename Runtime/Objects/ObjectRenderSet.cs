using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Streaming.Instancing;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>
    /// Draw groups of a world's object prototypes (T-29): one <see cref="InstanceBatchRenderer"/> group per prototype with
    /// its LOD chain, so every copy of a prototype draws in one batch per LOD. Materials are converted to the instancing
    /// shader and child transforms baked into meshes by an <see cref="InstanceAssetCache"/>.
    /// </summary>
    public sealed class ObjectRenderSet : IDisposable
    {
        /// <summary>Draw distance of prototypes without a cull distance or LOD cull-off, in metres.</summary>
        public const float DefaultDrawDistance = 1000f;

        /// <summary>Vertical field of view assumed when a LODGroup's cull-off height is turned into a distance.</summary>
        public const float ReferenceFieldOfView = 60f;

        private readonly InstanceBatchRenderer _renderer;
        private readonly InstanceAssetCache _assets;
        private readonly List<int> _lodCounts = new List<int>();
        private NativeArray<int> _groupOf;

        /// <summary>Creates an empty set.</summary>
        /// <param name="renderer">The renderer the groups are added to (owned by the caller).</param>
        /// <param name="shader">The instancing shader materials are converted to.</param>
        public ObjectRenderSet(InstanceBatchRenderer renderer, Shader shader)
        {
            _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
            _assets = new InstanceAssetCache(shader);
            _groupOf = new NativeArray<int>(1, Allocator.Persistent);
            _groupOf[0] = -1;
        }

        /// <summary>The renderer.</summary>
        public InstanceBatchRenderer Renderer => _renderer;

        /// <summary>The registry of the last <see cref="Build"/>.</summary>
        public WorldObjectRegistry Registry { get; private set; }

        /// <summary>Draw group per prototype, -1 for prototypes without meshes.</summary>
        public NativeArray<int> GroupOf => _groupOf;

        /// <summary>Draw groups.</summary>
        public int GroupCount => _lodCounts.Count;

        /// <summary>Farthest draw distance of any group.</summary>
        public float MaxDrawDistance { get; private set; }

        /// <summary>Converted materials.</summary>
        public int ConvertedMaterialCount => _assets.ConvertedMaterialCount;

        /// <summary>LOD levels of a draw group.</summary>
        public int GetLodCount(int group) => (uint)group < (uint)_lodCounts.Count ? _lodCounts[group] : 0;

        /// <summary>Creates the draw groups of a registry's prototypes. Clears the renderer's groups.</summary>
        public void Build(WorldObjectRegistry registry)
        {
            Registry = registry;
            _renderer.ClearGroups();
            _lodCounts.Clear();
            MaxDrawDistance = 0f;
            int count = registry != null ? registry.Prototypes.Count : 0;
            _groupOf.Dispose();
            _groupOf = new NativeArray<int>(math.max(1, count), Allocator.Persistent);
            _groupOf[0] = -1;
            for (int p = 0; p < count; p++)
            {
                ObjectPrototype proto = registry.Prototypes[p];
                InstanceGroupDesc desc = CreateDesc(proto);
                if (desc == null)
                {
                    _groupOf[p] = -1;
                    continue;
                }

                _groupOf[p] = _renderer.AddGroup(desc);
                _lodCounts.Add(desc.Lods.Count);
                MaxDrawDistance = math.max(MaxDrawDistance, desc.DrawDistance);
            }
        }

        /// <summary>
        /// The draw distance of a prototype: its cull distance (or <see cref="DefaultDrawDistance"/>), shortened to where a
        /// LODGroup's last level would be culled at <see cref="ReferenceFieldOfView"/>.
        /// </summary>
        public static float DrawDistanceOf(ObjectPrototype proto)
        {
            float distance = proto.CullDistance > 0f ? proto.CullDistance : DefaultDrawDistance;
            if (proto.HasLodGroup && proto.Lods.Count > 0)
            {
                float h = proto.Lods[proto.Lods.Count - 1].ScreenRelativeHeight;
                if (h > 0f)
                {
                    float size = proto.LodSize > 0f ? proto.LodSize : math.cmax((float3)proto.Bounds.size);
                    distance = math.min(distance, size / (h * 2f * math.tan(math.radians(ReferenceFieldOfView) * 0.5f)));
                }
            }

            return distance;
        }

        /// <summary>Destroys converted assets and frees native memory (the renderer belongs to the caller).</summary>
        public void Dispose()
        {
            _assets.Dispose();
            if (_groupOf.IsCreated)
            {
                _groupOf.Dispose();
            }
        }

        private InstanceGroupDesc CreateDesc(ObjectPrototype proto)
        {
            int lods = math.min(proto.Lods.Count, InstanceBatchRenderer.MaxLods);
            if (lods == 0)
            {
                return null;
            }

            var desc = new InstanceGroupDesc
            {
                DrawDistance = DrawDistanceOf(proto),
                LodSize = proto.LodSize > 0f ? proto.LodSize : math.max(0.01f, math.cmax((float3)proto.Bounds.size)),
                Shadows = proto.Shadows,
                ReceiveShadows = proto.ReceiveShadows,
                Layer = proto.Layer,
            };
            bool any = false;
            for (int l = 0; l < lods; l++)
            {
                ObjectLod source = proto.Lods[l];
                var lod = new InstanceLodDesc { ScreenRelativeHeight = source.ScreenRelativeHeight };
                foreach (ObjectMeshPart part in source.Parts)
                {
                    if (part.Mesh == null || part.Material == null)
                    {
                        continue;
                    }

                    lod.Parts.Add(new InstanceDrawPart { Mesh = _assets.Bake(part.Mesh, part.LocalToRoot), SubMesh = part.SubMesh, Material = _assets.Convert(part.Material) });
                    any = true;
                }

                desc.Lods.Add(lod);
            }

            return any ? desc : null;
        }
    }
}
