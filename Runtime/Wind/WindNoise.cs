using LowPolyWorldbuilder.Core;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Wind
{
    /// <summary>
    /// The tileable gust noise of the wind system (WI-02): <see cref="Size"/> × <see cref="Size"/> bytes generated from
    /// <see cref="Noise.Fbm"/>. The GPU samples it as the <c>_LPW_WindNoise</c> texture (bilinear, repeat); the CPU samples
    /// the same bytes with the same filtering, so <see cref="WindSystem.Sample(float3)"/> matches the shaders.
    /// </summary>
    public sealed class WindNoise
    {
        /// <summary>Texels per side.</summary>
        public const int Size = 64;

        /// <summary>Noise features per tile side.</summary>
        public const float Features = 4f;

        private readonly byte[] _values = new byte[Size * Size];

        /// <summary>Generates the noise for <paramref name="seed"/> (deterministic).</summary>
        public WindNoise(uint seed)
        {
            var raw = new float[Size * Size];
            float min = float.MaxValue, max = float.MinValue;
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    // Blend four shifted copies so the tile wraps without seams.
                    float u = x / (float)Size, v = y / (float)Size;
                    float n = Fbm(u, v, seed) * (1f - u) * (1f - v) + Fbm(u - 1f, v, seed) * u * (1f - v) +
                              Fbm(u, v - 1f, seed) * (1f - u) * v + Fbm(u - 1f, v - 1f, seed) * u * v;
                    raw[y * Size + x] = n;
                    min = math.min(min, n);
                    max = math.max(max, n);
                }
            }

            float range = math.max(max - min, 1e-6f);
            for (int i = 0; i < raw.Length; i++)
            {
                _values[i] = (byte)math.clamp((int)math.round((raw[i] - min) / range * 255f), 0, 255);
            }
        }

        /// <summary>The texel values, row by row.</summary>
        public byte[] Values => _values;

        /// <summary>The value at tile coordinate <paramref name="uv"/> (1 = one tile), 0 to 1, bilinear with wrap like the GPU.</summary>
        public float Sample(float2 uv)
        {
            float2 p = uv * Size - 0.5f;
            float2 cell = math.floor(p);
            float2 f = p - cell;
            int x0 = Wrap((int)cell.x), y0 = Wrap((int)cell.y);
            int x1 = (x0 + 1) & (Size - 1), y1 = (y0 + 1) & (Size - 1);
            float a = math.lerp(_values[y0 * Size + x0], _values[y0 * Size + x1], f.x);
            float b = math.lerp(_values[y1 * Size + x0], _values[y1 * Size + x1], f.x);
            return math.lerp(a, b, f.y) * (1f / 255f);
        }

        /// <summary>Creates the R8 texture of the noise (repeat, bilinear). The caller destroys it.</summary>
        public Texture2D CreateTexture()
        {
            var texture = new Texture2D(Size, Size, TextureFormat.R8, false, true)
            {
                name = "LPW Wind Noise", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave,
            };
            texture.SetPixelData(_values, 0);
            texture.Apply(false, true);
            return texture;
        }

        private static int Wrap(int i) => ((i % Size) + Size) % Size;

        private static float Fbm(float u, float v, uint seed) => Noise.Fbm(new float3(u * Features, v * Features, 0.5f), seed, 3);
    }
}
