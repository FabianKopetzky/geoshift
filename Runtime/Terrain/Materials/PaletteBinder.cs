using System;
using UnityEngine;

namespace LowPolyWorldbuilder.Terrain.Materials
{
    /// <summary>
    /// Owns the 32 × 1 palette lookup texture and binds it globally as <c>_LPW_PaletteTex</c> for the terrain shader
    /// (T-05). A stub until the material palette asset arrives in T-13: colours are set directly.
    /// </summary>
    public sealed class PaletteBinder : IDisposable
    {
        /// <summary>Number of palette entries (material indices 0 to 31).</summary>
        public const int Size = 32;

        /// <summary>Name of the global shader texture.</summary>
        public const string PaletteTextureName = "_LPW_PaletteTex";

        private static readonly int PaletteTextureId = Shader.PropertyToID(PaletteTextureName);

        private readonly Color32[] _colors = new Color32[Size];
        private Texture2D _texture;

        /// <summary>Creates a binder with the test palette (<see cref="FillTestPalette"/>).</summary>
        public PaletteBinder()
        {
            _texture = new Texture2D(Size, 1, TextureFormat.RGBA32, false, false)
            {
                name = "LPW Palette",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave,
            };
            FillTestPalette(_colors);
            Apply();
        }

        /// <summary>The palette texture.</summary>
        public Texture2D Texture => _texture;

        /// <summary>Colour of a palette entry.</summary>
        public Color32 GetColor(int index) => _colors[index];

        /// <summary>Sets a palette entry; call <see cref="Apply"/> afterwards.</summary>
        public void SetColor(int index, Color32 color)
        {
            if (index < 0 || index >= Size)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            _colors[index] = color;
        }

        /// <summary>Uploads the colours to the texture and binds it globally.</summary>
        public void Apply()
        {
            _texture.SetPixels32(_colors);
            _texture.Apply(false, false);
            Bind();
        }

        /// <summary>Binds the texture as the global <c>_LPW_PaletteTex</c>.</summary>
        public void Bind()
        {
            Shader.SetGlobalTexture(PaletteTextureId, _texture);
        }

        /// <summary>
        /// Writes the test palette: 0 neutral grey, 1 grass, 2 rock, 3 cave rock, 4 sand, 5 snow, 6 dirt, 7 moss, then a
        /// hue ramp for the remaining indices.
        /// </summary>
        public static void FillTestPalette(Color32[] colors)
        {
            colors[0] = new Color32(150, 150, 150, 255);
            colors[1] = new Color32(112, 160, 72, 255);
            colors[2] = new Color32(128, 118, 106, 255);
            colors[3] = new Color32(82, 74, 70, 255);
            colors[4] = new Color32(214, 196, 140, 255);
            colors[5] = new Color32(238, 242, 246, 255);
            colors[6] = new Color32(122, 92, 62, 255);
            colors[7] = new Color32(76, 120, 60, 255);
            for (int i = 8; i < colors.Length; i++)
            {
                colors[i] = Color.HSVToRGB((i - 8f) / (colors.Length - 8f), 0.55f, 0.85f);
            }
        }

        /// <summary>Destroys the texture.</summary>
        public void Dispose()
        {
            if (_texture == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(_texture);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(_texture);
            }

            _texture = null;
        }
    }
}
