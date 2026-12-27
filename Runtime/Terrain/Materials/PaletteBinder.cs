using System;
using UnityEngine;

namespace LowPolyWorldbuilder.Terrain.Materials
{
    /// <summary>
    /// Binds a <see cref="MaterialPalette"/> to the terrain shader (T-13): a lookup texture with the entry parameters and
    /// one <see cref="Texture2DArray"/> per texture kind (albedo, normal, mask), all set as global shader properties, so
    /// the SRP Batcher stays valid for every terrain renderer. Works in the editor and at runtime.
    /// </summary>
    /// <remarks>
    /// <para><see cref="Sync"/> is cheap when nothing changed; call it once per frame from the owner. The parameter
    /// texture is rebuilt on every palette change, the arrays only when the set of textures (or their contents)
    /// changes. Textures of any size, format and import setting are resampled on the GPU to the palette's
    /// <see cref="MaterialPalette.TextureSize"/>.</para>
    /// <para>Material indices beyond the palette's entries show a generated hue ramp, so missing entries are visible.</para>
    /// </remarks>
    public sealed class PaletteBinder : IDisposable
    {
        /// <summary>Number of palette entries the shader addresses (material indices 0 to 31).</summary>
        public const int Size = MaterialPalette.MaxEntries;

        /// <summary>Rows of the parameter texture (one column per entry; layout in <c>LPWCommon.hlsl</c>).</summary>
        public const int ParamRows = 5;

        /// <summary>Global parameter lookup texture (RGBA float, <see cref="Size"/> × <see cref="ParamRows"/>).</summary>
        public const string ParamsTextureName = "_LPW_PaletteParams";

        /// <summary>Global albedo texture array.</summary>
        public const string AlbedoArrayName = "_LPW_AlbedoArray";

        /// <summary>Global normal map texture array.</summary>
        public const string NormalArrayName = "_LPW_NormalArray";

        /// <summary>Global mask map texture array.</summary>
        public const string MaskArrayName = "_LPW_MaskArray";

        /// <summary>Global blend mode float (<see cref="MaterialBlendMode"/>).</summary>
        public const string BlendModeName = "_LPW_BlendMode";

        private static readonly int ParamsId = Shader.PropertyToID(ParamsTextureName);
        private static readonly int AlbedoId = Shader.PropertyToID(AlbedoArrayName);
        private static readonly int NormalId = Shader.PropertyToID(NormalArrayName);
        private static readonly int MaskId = Shader.PropertyToID(MaskArrayName);
        private static readonly int BlendModeId = Shader.PropertyToID(BlendModeName);
        private static readonly int BlendNoiseId = Shader.PropertyToID("_LPW_BlendNoise");

        private readonly Color[] _params = new Color[Size * ParamRows];
        private readonly TextureSlices _albedo = new TextureSlices(true);
        private readonly TextureSlices _normal = new TextureSlices(false);
        private readonly TextureSlices _mask = new TextureSlices(false);
        private Texture2D _paramsTexture;
        private MaterialPalette _fallback;
        private MaterialPalette _palette;
        private MaterialBlendMode _blendMode;
        private int _boundVersion = -1;
        private int _boundTextureHash;
        private bool _ownsNothingYet = true;

        /// <summary>Creates a binder for the default palette (<see cref="MaterialPalette.CreateDefault"/>), Blended.</summary>
        public PaletteBinder() : this(null)
        {
        }

        /// <summary>Creates a binder and binds the palette.</summary>
        /// <param name="palette">The palette; null uses the default palette.</param>
        /// <param name="blendMode">The material blend mode.</param>
        public PaletteBinder(MaterialPalette palette, MaterialBlendMode blendMode = MaterialBlendMode.Blended)
        {
            _paramsTexture = new Texture2D(Size, ParamRows, TextureFormat.RGBAFloat, false, true)
            {
                name = "LPW Palette Parameters",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave,
            };
            Sync(palette, blendMode);
        }

        /// <summary>The palette currently bound (the default palette when none was given).</summary>
        public MaterialPalette Palette => _palette;

        /// <summary>The bound blend mode.</summary>
        public MaterialBlendMode BlendMode => _blendMode;

        /// <summary>The parameter lookup texture.</summary>
        public Texture2D ParamsTexture => _paramsTexture;

        /// <summary>The albedo array (one slice per distinct albedo texture, at least one slice).</summary>
        public Texture2DArray AlbedoArray => _albedo.Array;

        /// <summary>The normal map array.</summary>
        public Texture2DArray NormalArray => _normal.Array;

        /// <summary>The mask map array.</summary>
        public Texture2DArray MaskArray => _mask.Array;

        /// <summary>Number of times the parameter texture was rebuilt.</summary>
        public int ParamsBuildCount { get; private set; }

        /// <summary>Number of times the texture arrays were rebuilt.</summary>
        public int ArrayBuildCount { get; private set; }

        /// <summary>
        /// Binds <paramref name="palette"/> (null: the default palette) with a blend mode, rebuilding only what changed.
        /// </summary>
        /// <returns>True if the parameter texture or the arrays were rebuilt.</returns>
        public bool Sync(MaterialPalette palette, MaterialBlendMode blendMode)
        {
            if (palette == null)
            {
                if (_fallback == null)
                {
                    _fallback = MaterialPalette.CreateDefault();
                }

                palette = _fallback;
            }

            bool changed = false;
            int textureHash = TextureHash(palette);
            if (palette != _palette || palette.Version != _boundVersion || textureHash != _boundTextureHash || _ownsNothingYet)
            {
                if (textureHash != _boundTextureHash || _ownsNothingYet || palette != _palette)
                {
                    BuildArrays(palette);
                    _boundTextureHash = textureHash;
                }

                _palette = palette;
                _boundVersion = palette.Version;
                BuildParams(palette);
                _ownsNothingYet = false;
                changed = true;
            }

            if (changed || blendMode != _blendMode)
            {
                _blendMode = blendMode;
                Bind();
            }

            return changed;
        }

        /// <summary>Rebuilds everything from the current palette.</summary>
        public void Rebuild()
        {
            _ownsNothingYet = true;
            Sync(_palette == _fallback ? null : _palette, _blendMode);
        }

        /// <summary>Sets the global shader properties (call after another binder bound a different palette).</summary>
        public void Bind()
        {
            Shader.SetGlobalTexture(ParamsId, _paramsTexture);
            Shader.SetGlobalTexture(AlbedoId, _albedo.Array);
            Shader.SetGlobalTexture(NormalId, _normal.Array);
            Shader.SetGlobalTexture(MaskId, _mask.Array);
            Shader.SetGlobalFloat(BlendModeId, (float)_blendMode);
            Shader.SetGlobalVector(BlendNoiseId, _palette != null ? new Vector4(_palette.BlendNoise, 1f / Mathf.Max(0.1f, _palette.BlendNoiseScale), 0f, 0f) : Vector4.zero);
        }

        /// <summary>The parameters of one entry as the shader sees them (row 0 to <see cref="ParamRows"/> - 1).</summary>
        public Color GetParam(int index, int row) => _params[row * Size + index];

        private void BuildParams(MaterialPalette palette)
        {
            int count = Math.Min(palette.Count, Size);
            for (int i = 0; i < Size; i++)
            {
                // The indices the tools use by default show the first entry until the palette has them.
                PaletteEntry entry = i < count ? palette[i] : i < 8 && count > 0 ? palette[0] : null;
                if (entry == null)
                {
                    Color ramp = i < 8 ? new Color32(150, 150, 150, 255) : Color.HSVToRGB((i - 8f) / (Size - 8f), 0.55f, 0.85f);
                    WriteSurface(i, 0, ramp.linear, -1, -1, -1, 4f);
                    WriteSurface(i, 2, ramp.linear, -1, -1, -1, 4f);
                    _params[4 * Size + i] = new Color(2f, 3f, 0f, 1f);
                    continue;
                }

                WriteEntrySurface(i, 0, entry, entry.Side);
                PaletteSurface top = entry.UseTopSurface ? entry.Top : entry.Side;
                WriteEntrySurface(i, 2, entry, top);

                // Top weight = smoothstep(start, end, normal.y): normal.y = cos(slope angle).
                float angle = Mathf.Clamp(entry.TopBlendAngle, 0f, 90f);
                float soft = Mathf.Max(0.01f, entry.TopBlendSoftness);
                float start = Mathf.Cos(Mathf.Min(90f, angle + soft) * Mathf.Deg2Rad);
                float end = Mathf.Cos(Mathf.Max(0f, angle - soft) * Mathf.Deg2Rad);
                if (end <= start)
                {
                    end = start + 1e-3f;
                }

                // Row 4: top start, top end, has top, normal strength.
                _params[4 * Size + i] = new Color(entry.UseTopSurface ? start : 2f, entry.UseTopSurface ? end : 3f, entry.UseTopSurface ? 1f : 0f,
                    entry.Side.NormalStrength);
            }

            _paramsTexture.SetPixels(_params);
            _paramsTexture.Apply(false, false);
            ParamsBuildCount++;
        }

        private void WriteEntrySurface(int index, int row, PaletteEntry entry, PaletteSurface surface)
        {
            bool textured = entry.IsTextured;
            int albedo = textured ? _albedo.SliceOf(surface.Albedo) : -1;
            int normal = textured ? _normal.SliceOf(surface.Normal) : -1;
            int mask = textured ? _mask.SliceOf(surface.Mask) : -1;
            WriteSurface(index, row, surface.Tint.linear, albedo, normal, mask, surface.Scale, surface.Sharpness);
        }

        private void WriteSurface(int index, int row, Color linearColor, int albedo, int normal, int mask, float scale, float sharpness = 4f)
        {
            _params[row * Size + index] = new Color(linearColor.r, linearColor.g, linearColor.b, albedo);
            _params[(row + 1) * Size + index] = new Color(1f / Mathf.Max(0.01f, scale), Mathf.Max(1f, sharpness), normal, mask);
        }

        private void BuildArrays(MaterialPalette palette)
        {
            int size = (int)palette.TextureSize;
            _albedo.Begin(size);
            _normal.Begin(size);
            _mask.Begin(size);
            int count = Math.Min(palette.Count, Size);
            for (int i = 0; i < count; i++)
            {
                PaletteEntry entry = palette[i];
                if (entry == null || !entry.IsTextured)
                {
                    continue;
                }

                AddSurface(entry.Side);
                if (entry.UseTopSurface)
                {
                    AddSurface(entry.Top);
                }
            }

            _albedo.Build("LPW Albedo Array");
            _normal.Build("LPW Normal Array");
            _mask.Build("LPW Mask Array");
            ArrayBuildCount++;
        }

        private void AddSurface(PaletteSurface surface)
        {
            _albedo.Add(surface.Albedo);
            _normal.Add(surface.Normal);
            _mask.Add(surface.Mask);
        }

        /// <summary>Hash over the textures the arrays are built from, including their update counters and the size.</summary>
        private static int TextureHash(MaterialPalette palette)
        {
            unchecked
            {
                int hash = (int)palette.TextureSize * 31 + palette.GetEntityId().GetHashCode();
                int count = Math.Min(palette.Count, Size);
                for (int i = 0; i < count; i++)
                {
                    PaletteEntry entry = palette[i];
                    if (entry == null || !entry.IsTextured)
                    {
                        hash = hash * 31 + 7;
                        continue;
                    }

                    hash = HashSurface(HashSurface(hash, entry.Side), entry.UseTopSurface ? entry.Top : null);
                }

                return hash;
            }
        }

        private static int HashSurface(int hash, PaletteSurface surface)
        {
            unchecked
            {
                if (surface == null)
                {
                    return hash * 31 + 11;
                }

                hash = HashTexture(hash, surface.Albedo);
                hash = HashTexture(hash, surface.Normal);
                return HashTexture(hash, surface.Mask);
            }
        }

        private static int HashTexture(int hash, Texture texture)
        {
            unchecked
            {
                return texture == null ? hash * 31 + 13 : (hash * 31 + texture.GetEntityId().GetHashCode()) * 31 + (int)texture.updateCount;
            }
        }

        /// <summary>Destroys the textures (and the default palette if one was created).</summary>
        public void Dispose()
        {
            DestroyObject(_paramsTexture);
            _paramsTexture = null;
            _albedo.Dispose();
            _normal.Dispose();
            _mask.Dispose();
            DestroyObject(_fallback);
            _fallback = null;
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

        /// <summary>Distinct textures of one kind and the array built from them.</summary>
        private sealed class TextureSlices : IDisposable
        {
            private readonly bool _srgb;
            private readonly System.Collections.Generic.List<Texture2D> _textures = new System.Collections.Generic.List<Texture2D>();
            private int _size;

            public TextureSlices(bool srgb)
            {
                _srgb = srgb;
            }

            public Texture2DArray Array { get; private set; }

            public void Begin(int size)
            {
                _size = size;
                _textures.Clear();
            }

            public void Add(Texture2D texture)
            {
                if (texture != null && !_textures.Contains(texture))
                {
                    _textures.Add(texture);
                }
            }

            public int SliceOf(Texture2D texture) => texture == null ? -1 : _textures.IndexOf(texture);

            public void Build(string name)
            {
                DestroyObject(Array);
                Array = null;
                if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                {
                    return; // headless player or server (-nographics): nothing is drawn, textures cannot be created (T-22)
                }

                int slices = Math.Max(1, _textures.Count);
                int size = _textures.Count == 0 ? 4 : _size;
                Array = new Texture2DArray(size, size, slices, TextureFormat.RGBA32, true, !_srgb)
                {
                    name = name,
                    filterMode = FilterMode.Trilinear,
                    wrapMode = TextureWrapMode.Repeat,
                    anisoLevel = 4,
                    hideFlags = HideFlags.DontSave,
                };

                if (_textures.Count == 0)
                {
                    var white = new Color32[size * size];
                    for (int i = 0; i < white.Length; i++)
                    {
                        white[i] = new Color32(255, 255, 255, 255);
                    }

                    Array.SetPixels32(white, 0, 0);
                    Array.Apply(true, false);
                    return;
                }

                var temp = new Texture2D(size, size, TextureFormat.RGBA32, true, !_srgb) { hideFlags = HideFlags.DontSave };
                RenderTexture rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32,
                    _srgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
                RenderTexture previous = RenderTexture.active;
                try
                {
                    for (int s = 0; s < _textures.Count; s++)
                    {
                        Graphics.Blit(_textures[s], rt);
                        RenderTexture.active = rt;
                        temp.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                        temp.Apply(true, false);
                        for (int mip = 0; mip < temp.mipmapCount; mip++)
                        {
                            Array.SetPixels32(temp.GetPixels32(mip), s, mip);
                        }
                    }
                }
                finally
                {
                    RenderTexture.active = previous;
                    RenderTexture.ReleaseTemporary(rt);
                    DestroyObject(temp);
                }

                Array.Apply(false, false);
            }

            public void Dispose()
            {
                DestroyObject(Array);
                Array = null;
                _textures.Clear();
            }
        }
    }
}
