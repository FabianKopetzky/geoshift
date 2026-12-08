using System;
using UnityEngine;

namespace LowPolyWorldbuilder.Terrain.Materials
{
    /// <summary>
    /// Encoding of the voxel <c>Tint</c> byte (MP-04, DECISIONS.md T13-2): the high nibble is a hue (0 = no colour,
    /// 1 to 15 = hues around the colour wheel), the low nibble a signed brightness step (-8 to +7). 0 is neutral.
    /// The terrain shader decodes it per vertex into a multiplicative colour (<see cref="Multiplier"/>), so tints
    /// interpolate smoothly across triangles.
    /// </summary>
    public static class TintCode
    {
        /// <summary>The neutral tint (no colour, no brightness change).</summary>
        public const byte Neutral = 0;

        /// <summary>Number of hues (1 to 15; 0 means no hue).</summary>
        public const int HueCount = 15;

        /// <summary>Darkest brightness step.</summary>
        public const int MinBrightness = -8;

        /// <summary>Brightest brightness step.</summary>
        public const int MaxBrightness = 7;

        /// <summary>Relative brightness change per step (shader constant <c>LPW_TINT_BRIGHTNESS_STEP</c>).</summary>
        public const float BrightnessStep = 0.07f;

        /// <summary>How strongly a hue colours the surface, 0 to 1 (shader constant <c>LPW_TINT_HUE_STRENGTH</c>).</summary>
        public const float HueStrength = 0.35f;

        /// <summary>Encodes a hue (0 to 15) and a brightness step (-8 to 7).</summary>
        public static byte Encode(int hue, int brightness)
        {
            if (hue < 0 || hue > HueCount)
            {
                throw new ArgumentOutOfRangeException(nameof(hue));
            }

            if (brightness < MinBrightness || brightness > MaxBrightness)
            {
                throw new ArgumentOutOfRangeException(nameof(brightness));
            }

            return (byte)((hue << 4) | (brightness & 15));
        }

        /// <summary>The hue of a tint code, 0 (none) to 15.</summary>
        public static int Hue(byte code) => code >> 4;

        /// <summary>The signed brightness step of a tint code, -8 to 7.</summary>
        public static int Brightness(byte code)
        {
            int b = code & 15;
            return b >= 8 ? b - 16 : b;
        }

        /// <summary>The colour of a hue at full strength (0 gives white).</summary>
        public static Color HueColor(int hue) => hue <= 0 ? Color.white : Color.HSVToRGB((hue - 1f) / HueCount, 1f, 1f);

        /// <summary>The multiplicative colour the shader applies for a tint code (linear values, alpha 1).</summary>
        public static Color Multiplier(byte code)
        {
            int hue = Hue(code);
            Color c = hue == 0 ? Color.white : Color.Lerp(Color.white, HueColor(hue), HueStrength);
            float brightness = 1f + Brightness(code) * BrightnessStep;
            return new Color(c.r * brightness, c.g * brightness, c.b * brightness, 1f);
        }
    }
}
