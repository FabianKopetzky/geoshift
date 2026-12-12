using System;
using System.Collections.Generic;
using UnityEngine;

namespace LowPolyWorldbuilder.Streaming.Instancing
{
    /// <summary>
    /// Materials and meshes prepared for <see cref="InstanceBatchRenderer"/> (T-29): source materials converted to the
    /// DOTS-instancing shader (base map, colour, smoothness, metallic, culling, alpha clip), and meshes with a child
    /// transform baked in. Each conversion is made once and owned (destroyed) by the cache.
    /// </summary>
    /// <remarks>Foliage adds wind and ground colour on top of the same surface copy (<see cref="CopySurface"/>).</remarks>
    public sealed class InstanceAssetCache : IDisposable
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
        private static readonly int GroundBlendId = Shader.PropertyToID("_GroundBlend");

        private readonly Shader _shader;
        private readonly Dictionary<Material, Material> _materials = new Dictionary<Material, Material>();
        private readonly Dictionary<(Mesh, Matrix4x4), Mesh> _meshes = new Dictionary<(Mesh, Matrix4x4), Mesh>();

        /// <summary>Creates a cache converting to <paramref name="shader"/> (null keeps the source materials).</summary>
        public InstanceAssetCache(Shader shader)
        {
            _shader = shader;
        }

        /// <summary>Converted materials made so far.</summary>
        public int ConvertedMaterialCount => _materials.Count;

        /// <summary>
        /// The material to draw <paramref name="source"/> with: the source itself if it already uses the cache's shader,
        /// otherwise a converted copy (no wind, no ground colour).
        /// </summary>
        public Material Convert(Material source)
        {
            if (source == null || _shader == null || source.shader == _shader)
            {
                return source;
            }

            if (_materials.TryGetValue(source, out Material converted))
            {
                return converted;
            }

            converted = new Material(_shader) { name = source.name + " (LPW Instanced)", hideFlags = HideFlags.HideAndDontSave };
            if (converted.HasProperty(WindModeId))
            {
                converted.SetFloat(WindModeId, 0f);
            }

            if (converted.HasProperty(GroundBlendId))
            {
                converted.SetFloat(GroundBlendId, 0f);
            }

            CopySurface(source, converted);
            _materials.Add(source, converted);
            return converted;
        }

        /// <summary>
        /// The mesh to draw for a part: the mesh itself at the root, otherwise a copy with <paramref name="localToRoot"/>
        /// applied (readable meshes only; others are drawn at the root).
        /// </summary>
        public Mesh Bake(Mesh mesh, Matrix4x4 localToRoot)
        {
            if (mesh == null || localToRoot.isIdentity || !mesh.isReadable)
            {
                return mesh;
            }

            if (_meshes.TryGetValue((mesh, localToRoot), out Mesh baked))
            {
                return baked;
            }

            baked = TransformMesh(mesh, localToRoot, " (LPW Instanced)");
            _meshes.Add((mesh, localToRoot), baked);
            return baked;
        }

        /// <summary>Destroys the converted materials and baked meshes.</summary>
        public void Dispose()
        {
            foreach (Material m in _materials.Values)
            {
                DestroyObject(m);
            }

            foreach (Mesh m in _meshes.Values)
            {
                DestroyObject(m);
            }

            _materials.Clear();
            _meshes.Clear();
        }

        /// <summary>True if the shader has a DOTS instancing variant (BatchRendererGroup can draw it as is).</summary>
        public static bool SupportsDotsInstancing(Shader shader)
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

        /// <summary>
        /// Copies the surface of a URP Lit, Simple Lit or Standard material onto a material of the instancing shader: base
        /// map with tiling, colour, smoothness, metallic, culling, and alpha clipping. The instancing shader is opaque:
        /// alpha-tested sources keep their cutoff, transparent ones are clipped at 0.5.
        /// </summary>
        public static void CopySurface(Material source, Material target)
        {
            int map = source.HasProperty(BaseMapId) ? BaseMapId : source.HasProperty(MainTexId) ? MainTexId : -1;
            if (map != -1)
            {
                target.SetTexture(BaseMapId, source.GetTexture(map));
                target.SetTextureScale(BaseMapId, source.GetTextureScale(map));
                target.SetTextureOffset(BaseMapId, source.GetTextureOffset(map));
            }

            int color = source.HasProperty(BaseColorId) ? BaseColorId : source.HasProperty(ColorId) ? ColorId : -1;
            if (color != -1)
            {
                target.SetColor(BaseColorId, source.GetColor(color));
            }

            int smooth = source.HasProperty(SmoothnessId) ? SmoothnessId : source.HasProperty(GlossinessId) ? GlossinessId : -1;
            if (smooth != -1)
            {
                target.SetFloat(SmoothnessId, source.GetFloat(smooth));
            }

            if (source.HasProperty(MetallicId))
            {
                target.SetFloat(MetallicId, source.GetFloat(MetallicId));
            }

            if (source.HasProperty(CullId))
            {
                target.SetFloat(CullId, source.GetFloat(CullId));
            }

            bool clip = source.IsKeywordEnabled("_ALPHATEST_ON") || (source.HasProperty(AlphaClipId) && source.GetFloat(AlphaClipId) > 0.5f);
            bool transparent = (source.HasProperty(SurfaceId) && source.GetFloat(SurfaceId) > 0.5f) || source.renderQueue > (int)UnityEngine.Rendering.RenderQueue.GeometryLast;
            if (clip || transparent)
            {
                target.EnableKeyword("_ALPHATEST_ON");
                target.SetFloat(AlphaClipId, 1f);
                target.SetFloat(CutoffId, clip && source.HasProperty(CutoffId) ? source.GetFloat(CutoffId) : 0.5f);
            }
        }

        /// <summary>A readable copy of <paramref name="mesh"/> with a transform applied to positions and normals.</summary>
        public static Mesh TransformMesh(Mesh mesh, Matrix4x4 localToRoot, string suffix)
        {
            Mesh baked = UnityEngine.Object.Instantiate(mesh);
            baked.name = mesh.name + suffix;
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
    }
}
