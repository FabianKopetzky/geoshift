using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming.Instancing;
using LowPolyWorldbuilder.Wind;
using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>Per draw group values the instance conversion needs (bounds and tint).</summary>
    public struct FoliageGroupInfo
    {
        /// <summary>Centre of the LOD0 bounds relative to the prefab root.</summary>
        public float3 BoundsCenter;

        /// <summary>Radius of the LOD0 bounds at scale 1.</summary>
        public float BoundsRadius;

        /// <summary>The type's tint colour (instances are tinted between white and it).</summary>
        public float4 TintColor;

        /// <summary>The variant's fixed tint (white without an override).</summary>
        public float4 BaseTint;

        /// <summary>How far toward <see cref="TintColor"/> instances may be tinted.</summary>
        public float TintVariation;

        /// <summary>Owning foliage type ID.</summary>
        public int TypeId;
    }

    /// <summary>
    /// Turns foliage types into draw groups of an <see cref="InstanceBatchRenderer"/> (T-24): one group per type
    /// variant, with its LODs, render settings and draw distance. Materials are converted to the foliage shader in memory
    /// (product owner 2026-12-10); the prefabs and their materials are only read. Each converted material carries its
    /// type's wind settings (T-27), so one source material yields one material per wind setting.
    /// </summary>
    public sealed class FoliageRenderSet : IDisposable
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
        private static readonly int GlossinessId = Shader.PropertyToID("_Glossiness");
        private static readonly int MetallicId = Shader.PropertyToID("_Metallic");
        private static readonly int CutoffId = Shader.PropertyToID("_Cutoff");
        private static readonly int AlphaClipId = Shader.PropertyToID("_AlphaClip");
        private static readonly int CullId = Shader.PropertyToID("_Cull");
        private static readonly int SurfaceId = Shader.PropertyToID("_Surface");
        private static readonly int WindModeId = Shader.PropertyToID("_WindMode");
        private static readonly int WindMaskId = Shader.PropertyToID("_WindMask");
        private static readonly int WindHeightId = Shader.PropertyToID("_WindHeight");
        private static readonly int WindResponseId = Shader.PropertyToID("_WindResponse");
        private static readonly int GroundBlendId = Shader.PropertyToID("_GroundBlend");
        private static readonly int GroundBlendTopId = Shader.PropertyToID("_GroundBlendTop");

        /// <summary>Culling bounds grow by this share for wind-animated types, so swaying tips are not culled early.</summary>
        public const float WindBoundsPadding = 0.2f;

        private readonly InstanceBatchRenderer _renderer;
        private readonly Shader _shader;
        private readonly Dictionary<MaterialKey, Material> _converted = new Dictionary<MaterialKey, Material>();
        private readonly Dictionary<MeshKey, Mesh> _baked = new Dictionary<MeshKey, Mesh>();
        private readonly List<FoliageType> _types = new List<FoliageType>();
        private readonly List<float> _typeScales = new List<float>();
        private readonly List<int> _groupTypes = new List<int>();
        private NativeArray<int> _groupOf;
        private NativeArray<FoliageGroupInfo> _info;
        private NativeArray<float> _groupDistance;
        private FoliageSettings _settings = FoliageSettings.Default;

        private readonly struct MeshKey : IEquatable<MeshKey>
        {
            private readonly Mesh _mesh;
            private readonly Matrix4x4 _matrix;

            public MeshKey(Mesh mesh, Matrix4x4 matrix)
            {
                _mesh = mesh;
                _matrix = matrix;
            }

            public bool Equals(MeshKey other) => _mesh == other._mesh && _matrix == other._matrix;

            public override bool Equals(object obj) => obj is MeshKey other && Equals(other);

            public override int GetHashCode() => (_mesh != null ? _mesh.GetHashCode() : 0) * 397 ^ _matrix.GetHashCode();
        }

        private readonly struct MaterialKey : IEquatable<MaterialKey>
        {
            private readonly Material _source;
            private readonly FoliageMaterialWind _wind;
            private readonly FoliageMaterialGround _ground;

            public MaterialKey(Material source, FoliageMaterialWind wind, FoliageMaterialGround ground)
            {
                _source = source;
                _wind = wind;
                _ground = ground;
            }

            public bool Equals(MaterialKey other) => _source == other._source && _wind.Equals(other._wind) && _ground.Equals(other._ground);

            public override bool Equals(object obj) => obj is MaterialKey other && Equals(other);

            public override int GetHashCode() => ((_source != null ? _source.GetHashCode() : 0) * 397 ^ _wind.GetHashCode()) * 31 ^ _ground.GetHashCode();
        }

        /// <summary>Creates the set for a renderer; <paramref name="shader"/> is normally <see cref="WorldResources.FoliageShader"/>.</summary>
        public FoliageRenderSet(InstanceBatchRenderer renderer, Shader shader)
        {
            _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
            _shader = shader;
            _groupOf = new NativeArray<int>(FoliageInstance.MaxVariants, Allocator.Persistent);
            _info = new NativeArray<FoliageGroupInfo>(1, Allocator.Persistent);
            _groupDistance = new NativeArray<float>(1, Allocator.Persistent);
            for (int i = 0; i < _groupOf.Length; i++)
            {
                _groupOf[i] = -1;
            }
        }

        /// <summary>The renderer the groups live in.</summary>
        public InstanceBatchRenderer Renderer => _renderer;

        /// <summary>Group of each type and variant, indexed by <see cref="FoliageInstance.TypeVariant"/>; -1 for none.</summary>
        public NativeArray<int> GroupOf => _groupOf;

        /// <summary>Bounds and tint per group.</summary>
        public NativeArray<FoliageGroupInfo> Info => _info;

        /// <summary>Draw distance in effect per group (metres, all multipliers applied).</summary>
        public NativeArray<float> GroupDrawDistance => _groupDistance;

        /// <summary>Number of draw groups.</summary>
        public int GroupCount => _groupTypes.Count;

        /// <summary>Incremented by <see cref="Build"/> and by draw distance changes (loaded data must be refreshed).</summary>
        public int Version { get; private set; }

        /// <summary>Largest draw distance in effect over all groups.</summary>
        public float MaxDrawDistance { get; private set; }

        /// <summary>Materials converted to the foliage shader so far.</summary>
        public int ConvertedMaterialCount => _converted.Count;

        /// <summary>
        /// (Re)builds the groups for the types, indexed by type ID (null entries and types without meshes draw nothing).
        /// Clears the renderer's groups; instances must be rewritten afterwards.
        /// </summary>
        public void Build(IReadOnlyList<FoliageType> types)
        {
            _renderer.ClearGroups();
            _types.Clear();
            _groupTypes.Clear();
            int typeCount = types?.Count ?? 0;
            while (_typeScales.Count < typeCount)
            {
                _typeScales.Add(1f);
            }

            _groupOf.Dispose();
            _groupOf = new NativeArray<int>(math.max(1, typeCount) * FoliageInstance.MaxVariants, Allocator.Persistent);
            for (int i = 0; i < _groupOf.Length; i++)
            {
                _groupOf[i] = -1;
            }

            var infos = new List<FoliageGroupInfo>();
            for (int t = 0; t < typeCount; t++)
            {
                FoliageType type = types[t];
                _types.Add(type);
                if (type == null)
                {
                    continue;
                }

                for (int v = 0; v < type.Variants.Count && v < FoliageInstance.MaxVariants; v++)
                {
                    FoliageVariant variant = type.Variants[v];
                    if (variant?.Meshes == null || variant.Meshes.IsEmpty)
                    {
                        continue;
                    }

                    int group = _renderer.AddGroup(CreateDesc(type, variant.Meshes));
                    _groupOf[t * FoliageInstance.MaxVariants + v] = group;
                    _groupTypes.Add(t);
                    Bounds b = variant.Meshes.Bounds;
                    Color tint = variant.OverrideTint ? variant.Tint : Color.white;
                    float padding = type.WindMode == WindMode.None ? 1f : 1f + WindBoundsPadding;
                    infos.Add(new FoliageGroupInfo
                    {
                        BoundsCenter = b.center,
                        BoundsRadius = math.max(0.05f, b.extents.magnitude) * padding,
                        TintColor = new float4(type.TintColor.r, type.TintColor.g, type.TintColor.b, 1f),
                        BaseTint = new float4(tint.r, tint.g, tint.b, 1f),
                        TintVariation = math.saturate(type.TintVariation),
                        TypeId = t,
                    });
                }
            }

            _info.Dispose();
            _info = new NativeArray<FoliageGroupInfo>(math.max(1, infos.Count), Allocator.Persistent);
            for (int i = 0; i < infos.Count; i++)
            {
                _info[i] = infos[i];
            }

            _groupDistance.Dispose();
            _groupDistance = new NativeArray<float>(math.max(1, infos.Count), Allocator.Persistent);
            ApplyDistances(true);
        }

        /// <summary>Applies runtime settings: density, shadow distance and draw distance multipliers (FO-34).</summary>
        public void Apply(in FoliageSettings settings)
        {
            _settings = settings;
            _renderer.DensityScale = settings.Density;
            _renderer.ShadowDistance = settings.ShadowDistance;
            ApplyDistances();
        }

        /// <summary>Sets a runtime draw distance multiplier for one type (FO-34). Default 1.</summary>
        public void SetTypeDistanceScale(int typeId, float scale)
        {
            if (typeId < 0)
            {
                return;
            }

            while (_typeScales.Count <= typeId)
            {
                _typeScales.Add(1f);
            }

            _typeScales[typeId] = math.max(0f, scale);
            ApplyDistances();
        }

        /// <summary>The runtime draw distance multiplier of a type.</summary>
        public float GetTypeDistanceScale(int typeId) => (uint)typeId < (uint)_typeScales.Count ? _typeScales[typeId] : 1f;

        /// <summary>The foliage type a draw group belongs to.</summary>
        public FoliageType GetGroupType(int group) => (uint)group < (uint)_groupTypes.Count ? _types[_groupTypes[group]] : null;

        /// <summary>The material drawn for a source material without wind (converted to the foliage shader on first use).</summary>
        public Material ConvertMaterial(Material source) => ConvertMaterial(source, default);

        /// <summary>
        /// The material drawn for a source material with the given wind settings (converted to the foliage shader on first
        /// use, once per source and wind setting). Custom wind keeps the source material.
        /// </summary>
        public Material ConvertMaterial(Material source, FoliageMaterialWind wind) => ConvertMaterial(source, wind, default);

        /// <summary>
        /// The material drawn for a source material with the given wind and ground colour settings (FO-35, T-28), converted
        /// once per source and setting. Custom wind keeps the source material and ignores ground blending.
        /// </summary>
        public Material ConvertMaterial(Material source, FoliageMaterialWind wind, FoliageMaterialGround ground)
        {
            if (wind.Mode == WindMode.Custom && source != null)
            {
                if (SupportsDotsInstancing(source.shader))
                {
                    return source;
                }

                // BatchRendererGroup cannot draw it: fall back to the foliage shader without wind.
                Debug.LogWarning("[LPW] Foliage material '" + source.name + "' has Custom wind but its shader does not support DOTS instancing; drawing it with the foliage shader without wind.");
                wind = default;
            }

            if (source == null || _shader == null || (source.shader == _shader && wind.Mode == WindMode.None && !ground.IsActive))
            {
                return source;
            }

            var key = new MaterialKey(source, wind, ground);
            if (_converted.TryGetValue(key, out Material converted))
            {
                return converted;
            }

            if (source.shader == _shader)
            {
                // Already a foliage material: keep its settings and add the type's wind.
                converted = new Material(source) { name = source.name + " (LPW Wind)", hideFlags = HideFlags.HideAndDontSave };
                ApplyWind(converted, wind);
                ApplyGround(converted, ground);
                _converted.Add(key, converted);
                return converted;
            }

            converted = new Material(_shader) { name = source.name + " (LPW Foliage)", hideFlags = HideFlags.HideAndDontSave };
            ApplyWind(converted, wind);
            ApplyGround(converted, ground);
            int map = source.HasProperty(BaseMapId) ? BaseMapId : source.HasProperty(MainTexId) ? MainTexId : -1;
            if (map != -1)
            {
                converted.SetTexture(BaseMapId, source.GetTexture(map));
                converted.SetTextureScale(BaseMapId, source.GetTextureScale(map));
                converted.SetTextureOffset(BaseMapId, source.GetTextureOffset(map));
            }

            int color = source.HasProperty(BaseColorId) ? BaseColorId : source.HasProperty(ColorId) ? ColorId : -1;
            if (color != -1)
            {
                converted.SetColor(BaseColorId, source.GetColor(color));
            }

            int smooth = source.HasProperty(SmoothnessId) ? SmoothnessId : source.HasProperty(GlossinessId) ? GlossinessId : -1;
            if (smooth != -1)
            {
                converted.SetFloat(SmoothnessId, source.GetFloat(smooth));
            }

            if (source.HasProperty(MetallicId))
            {
                converted.SetFloat(MetallicId, source.GetFloat(MetallicId));
            }

            if (source.HasProperty(CullId))
            {
                converted.SetFloat(CullId, source.GetFloat(CullId));
            }

            // The foliage shader is opaque: alpha-tested sources keep their cutoff, transparent ones (URP Surface Type
            // Transparent, or a transparent queue) are drawn alpha-clipped at 0.5 instead of as opaque cards.
            bool clip = source.IsKeywordEnabled("_ALPHATEST_ON") || (source.HasProperty(AlphaClipId) && source.GetFloat(AlphaClipId) > 0.5f);
            bool transparent = (source.HasProperty(SurfaceId) && source.GetFloat(SurfaceId) > 0.5f) || source.renderQueue > (int)UnityEngine.Rendering.RenderQueue.GeometryLast;
            if (clip || transparent)
            {
                converted.EnableKeyword("_ALPHATEST_ON");
                converted.SetFloat(AlphaClipId, 1f);
                converted.SetFloat(CutoffId, clip && source.HasProperty(CutoffId) ? source.GetFloat(CutoffId) : 0.5f);
            }

            _converted.Add(key, converted);
            return converted;
        }

        /// <summary>The wind material settings of a type's variant (mask height from the variant's LOD0 bounds).</summary>
        public static FoliageMaterialWind WindOf(FoliageType type, FoliageMeshSet meshes)
        {
            if (type == null || type.WindMode == WindMode.None)
            {
                return default;
            }

            float top = meshes != null ? meshes.Bounds.max.y : 1f;
            return new FoliageMaterialWind(type.WindMode, type.WindMask, top, type.WindResponse);
        }

        private static bool SupportsDotsInstancing(Shader shader)
        {
            if (shader == null)
            {
                return false;
            }

            foreach (string keyword in shader.keywordSpace.keywordNames)
            {
                if (keyword == "DOTS_INSTANCING_ON")
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The ground colour settings of a type's variant (blend height from the variant's LOD0 bounds).</summary>
        public static FoliageMaterialGround GroundOf(FoliageType type, FoliageMeshSet meshes)
        {
            if (type == null || type.GroundBlend <= 0f)
            {
                return default;
            }

            float top = meshes != null ? math.max(0.01f, meshes.Bounds.max.y) : 1f;
            return new FoliageMaterialGround(type.GroundBlend, top * math.saturate(type.GroundBlendHeight));
        }

        private static void ApplyGround(Material material, FoliageMaterialGround ground)
        {
            material.SetFloat(GroundBlendId, ground.Strength);
            material.SetFloat(GroundBlendTopId, ground.Height);
        }

        private static void ApplyWind(Material material, FoliageMaterialWind wind)
        {
            material.SetFloat(WindModeId, wind.Mode == WindMode.Custom ? 0f : (float)wind.Mode);
            material.SetFloat(WindMaskId, (float)wind.Mask);
            material.SetFloat(WindHeightId, wind.Height);
            material.SetFloat(WindResponseId, wind.Response);
        }

        /// <summary>Destroys converted materials and baked meshes and frees native memory.</summary>
        public void Dispose()
        {
            foreach (Material m in _converted.Values)
            {
                DestroyObject(m);
            }

            foreach (Mesh m in _baked.Values)
            {
                DestroyObject(m);
            }

            _converted.Clear();
            _baked.Clear();
            _groupOf.Dispose();
            _info.Dispose();
            _groupDistance.Dispose();
        }

        private void ApplyDistances(bool force = false)
        {
            float max = 0f;
            bool changed = force;
            for (int g = 0; g < _groupTypes.Count; g++)
            {
                int t = _groupTypes[g];
                FoliageType type = _types[t];
                float scale = ClassScale(type != null ? type.WindMode : WindMode.None) * _settings.DrawDistanceScale * GetTypeDistanceScale(t);
                _renderer.SetGroupDistanceScale(g, scale);
                float d = _renderer.GetGroupDrawDistance(g);
                changed |= _groupDistance[g] != d;
                _groupDistance[g] = d;
                max = math.max(max, d);
            }

            MaxDrawDistance = max;
            if (changed)
            {
                // Loaded data is refreshed only when a draw distance really changed (T-27: wind settings changes reload nothing).
                Version++;
            }
        }

        private float ClassScale(WindMode mode)
        {
            switch (mode)
            {
                case WindMode.Grass: return _settings.GrassDistanceScale;
                case WindMode.Bush: return _settings.BushDistanceScale;
                case WindMode.Tree: return _settings.TreeDistanceScale;
                default: return _settings.OtherDistanceScale;
            }
        }

        private InstanceGroupDesc CreateDesc(FoliageType type, FoliageMeshSet meshes)
        {
            var desc = new InstanceGroupDesc
            {
                DrawDistance = type.DrawDistance,
                LodSize = meshes.LodGroupSize > 0f ? meshes.LodGroupSize : math.cmax((float3)meshes.Bounds.size),
                Shadows = type.CastShadows,
                ReceiveShadows = type.ReceiveShadows,
                Layer = type.Layer,
            };
            FoliageMaterialWind wind = WindOf(type, meshes);
            FoliageMaterialGround ground = GroundOf(type, meshes);
            int lods = math.min(meshes.Lods.Count, InstanceBatchRenderer.MaxLods);
            for (int l = 0; l < lods; l++)
            {
                FoliageLod source = meshes.Lods[l];
                var lod = new InstanceLodDesc { ScreenRelativeHeight = source.ScreenRelativeHeight };
                if (type.LodDistances != null && l < type.LodDistances.Count && type.LodDistances[l] > 0f)
                {
                    lod.SwitchDistance = type.LodDistances[l];
                }

                foreach (FoliageMeshPart part in source.Parts)
                {
                    lod.Parts.Add(new InstanceDrawPart { Mesh = BakedMesh(part.Mesh, part.LocalToRoot), SubMesh = part.SubMesh, Material = ConvertMaterial(part.Material, wind, ground) });
                }

                desc.Lods.Add(lod);
            }

            return desc;
        }

        /// <summary>
        /// The mesh to draw for a part: the mesh itself when it sits at the prefab root, otherwise a copy with the part's
        /// transform applied (readable meshes only; others are drawn at the root, DECISIONS.md T24-5).
        /// </summary>
        private Mesh BakedMesh(Mesh mesh, Matrix4x4 localToRoot)
        {
            if (mesh == null || localToRoot.isIdentity || !mesh.isReadable)
            {
                return mesh;
            }

            var key = new MeshKey(mesh, localToRoot);
            if (_baked.TryGetValue(key, out Mesh baked))
            {
                return baked;
            }

            baked = UnityEngine.Object.Instantiate(mesh);
            baked.name = mesh.name + " (LPW Foliage)";
            baked.hideFlags = HideFlags.HideAndDontSave;
            Vector3[] vertices = baked.vertices;
            Vector3[] normals = baked.normals;
            Matrix4x4 normalMatrix = localToRoot.inverse.transpose;
            for (int i = 0; i < vertices.Length; i++)
            {
                vertices[i] = localToRoot.MultiplyPoint3x4(vertices[i]);
            }

            for (int i = 0; i < normals.Length; i++)
            {
                normals[i] = normalMatrix.MultiplyVector(normals[i]).normalized;
            }

            baked.vertices = vertices;
            if (normals.Length > 0)
            {
                baked.normals = normals;
            }

            baked.RecalculateBounds();
            _baked.Add(key, baked);
            return baked;
        }

        private static void DestroyObject(UnityEngine.Object obj)
        {
            if (obj == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(obj);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(obj);
            }
        }

        /// <summary>
        /// Converts one stored instance into the renderer's data: matrix, tint and cull data (bounding sphere, LOD scale,
        /// draw group, density hash).
        /// </summary>
        public static void Convert(in FoliageInstance instance, float3 position, int group, in FoliageGroupInfo info, out InstanceCullData cull,
            out PackedMatrix matrix, out float4 tint)
        {
            quaternion rotation = instance.GetRotation();
            float3 scale = instance.GetScale();
            matrix = PackedMatrix.TRS(position, rotation, scale);
            float maxScale = math.cmax(math.abs(scale));
            cull = new InstanceCullData
            {
                Center = matrix.TransformPoint(info.BoundsCenter),
                Radius = info.BoundsRadius * maxScale,
                Scale = maxScale,
                Group = group,
                Hash = Hash.Hash32(instance.Seed ^ 0x6A09E667u),
            };
            float u = Hash.ToFloat01(Hash.Hash32(instance.Seed ^ 0xBB67AE85u));
            tint = info.BaseTint * math.lerp(new float4(1f), info.TintColor, u * info.TintVariation);
            tint.w = instance.GroundMaterial; // ground palette index for ground colour blending (FO-35)
        }
    }

    /// <summary>
    /// Converts stored foliage instances into renderer data (T-24) in a Burst job: skips instances whose type or variant
    /// has no draw group, and (for streaming) groups whose draw distance is below <see cref="Cutoff"/>.
    /// </summary>
    [BurstCompile]
    public struct FoliageConvertJob : Unity.Jobs.IJob
    {
        /// <summary>The instances.</summary>
        [ReadOnly] public NativeArray<FoliageInstance> Instances;

        /// <summary>Their position quantiser.</summary>
        public FoliageQuantizer Quantizer;

        /// <summary><see cref="FoliageRenderSet.GroupOf"/>.</summary>
        [ReadOnly] public NativeArray<int> GroupOf;

        /// <summary><see cref="FoliageRenderSet.Info"/>.</summary>
        [ReadOnly] public NativeArray<FoliageGroupInfo> Info;

        /// <summary><see cref="FoliageRenderSet.GroupDrawDistance"/>.</summary>
        [ReadOnly] public NativeArray<float> GroupDistance;

        /// <summary>Groups drawn closer than this many metres are left out (negative keeps all).</summary>
        public float Cutoff;

        /// <summary>Output cull data (cleared first).</summary>
        public NativeList<InstanceCullData> Cull;

        /// <summary>Output matrices.</summary>
        public NativeList<PackedMatrix> Matrices;

        /// <summary>Output tints.</summary>
        public NativeList<float4> Tints;

        /// <summary>
        /// [0] largest draw distance of a group left out by the cutoff (-1 if none), [1] smallest draw distance of a group
        /// kept (float.MaxValue if none).
        /// </summary>
        public NativeArray<float> Range;

        /// <inheritdoc/>
        public void Execute()
        {
            Cull.Clear();
            Matrices.Clear();
            Tints.Clear();
            Append(Instances, Quantizer, GroupOf, Info, GroupDistance, Cutoff, ref Cull, ref Matrices, ref Tints, out float excluded, out float included);
            Range[0] = excluded;
            Range[1] = included;
        }

        /// <summary>Appends the converted instances to the lists (shared by streaming and the editor view).</summary>
        public static void Append(NativeArray<FoliageInstance> instances, in FoliageQuantizer quantizer, NativeArray<int> groupOf, NativeArray<FoliageGroupInfo> info,
            NativeArray<float> groupDistance, float cutoff, ref NativeList<InstanceCullData> cull, ref NativeList<PackedMatrix> matrices, ref NativeList<float4> tints,
            out float excludedMax, out float includedMin)
        {
            excludedMax = -1f;
            includedMin = float.MaxValue;
            int need = cull.Length + instances.Length;
            if (cull.Capacity < need)
            {
                cull.Capacity = need;
                matrices.Capacity = need;
                tints.Capacity = need;
            }

            for (int i = 0; i < instances.Length; i++)
            {
                FoliageInstance inst = instances[i];
                int tv = inst.TypeVariant;
                int group = tv < groupOf.Length ? groupOf[tv] : -1;
                if (group < 0)
                {
                    continue;
                }

                float d = groupDistance[group];
                if (d < cutoff)
                {
                    excludedMax = math.max(excludedMax, d);
                    continue;
                }

                includedMin = math.min(includedMin, d);
                FoliageRenderSet.Convert(inst, quantizer.Decode(inst), group, info[group], out InstanceCullData c, out PackedMatrix m, out float4 t);
                cull.AddNoResize(c);
                matrices.AddNoResize(m);
                tints.AddNoResize(t);
            }
        }
    }
}
