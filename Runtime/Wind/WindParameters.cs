using System;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Wind
{
    /// <summary>The global wind of a <see cref="WindSystem"/> (WI-01): direction and strength plus how it varies.</summary>
    [Serializable]
    public struct WindParameters
    {
        /// <summary>Direction the wind blows to (world space, normalised on use).</summary>
        public float3 Direction;

        /// <summary>Wind strength. 1 bends a grass blade's tip by about a third of its height.</summary>
        public float Strength;

        /// <summary>Speed in metres per second at which gusts travel along the direction.</summary>
        public float Speed;

        /// <summary>Sideways variation, as a share of the strength.</summary>
        public float Turbulence;

        /// <summary>How much gusts vary the strength (0 steady; 1 varies between calm and four times the strength).</summary>
        public float Gust;

        /// <summary>Gust pulses per second.</summary>
        public float GustFrequency;

        /// <summary>Size in metres of one tile of the gust noise.</summary>
        public float NoiseScale;

        /// <summary>A moderate breeze along +X.</summary>
        public static WindParameters Default => new WindParameters
        {
            Direction = new float3(1f, 0f, 0f), Strength = 0.5f, Speed = 4f, Turbulence = 0.3f, Gust = 0.5f, GustFrequency = 0.15f, NoiseScale = 60f,
        };
    }
}
