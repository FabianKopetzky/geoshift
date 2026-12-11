using System;
using LowPolyWorldbuilder.Wind;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// The wind settings a converted foliage material carries (T-27): mode, mask source, mask height and response. Values
    /// are quantised (heights to centimetres, responses to hundredths), so variants of nearly the same size share a material.
    /// </summary>
    public readonly struct FoliageMaterialWind : IEquatable<FoliageMaterialWind>
    {
        private readonly int _height;
        private readonly int _response;

        /// <summary>Creates the settings.</summary>
        public FoliageMaterialWind(WindMode mode, WindMaskSource mask, float height, float response)
        {
            Mode = mode;
            Mask = mask;
            _height = (int)math.round(math.max(0.01f, height) * 100f);
            _response = (int)math.round(math.max(0f, response) * 100f);
        }

        /// <summary>Wind mode (None in the default value).</summary>
        public WindMode Mode { get; }

        /// <summary>Mask source.</summary>
        public WindMaskSource Mask { get; }

        /// <summary>Height of the mesh top above the pivot in metres (flexibility 1 there).</summary>
        public float Height => _height * 0.01f;

        /// <summary>Motion scale.</summary>
        public float Response => _response * 0.01f;

        /// <inheritdoc/>
        public bool Equals(FoliageMaterialWind other) => Mode == other.Mode && (Mode == WindMode.None || (Mask == other.Mask && _height == other._height && _response == other._response));

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is FoliageMaterialWind other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => Mode == WindMode.None ? 0 : ((int)Mode * 31 + (int)Mask) * 1000003 ^ _height * 131 ^ _response;
    }
}
