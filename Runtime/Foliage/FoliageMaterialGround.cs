using System;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// The ground colour blending a converted foliage material carries (FO-35, T-28): strength and the height (object
    /// space, metres above the pivot) up to which the base blends toward the ground's palette colour. Values are
    /// quantised (strength to hundredths, height to centimetres), so variants of nearly the same size share a material.
    /// </summary>
    public readonly struct FoliageMaterialGround : IEquatable<FoliageMaterialGround>
    {
        private readonly int _strength;
        private readonly int _height;

        /// <summary>Creates the settings.</summary>
        public FoliageMaterialGround(float strength, float height)
        {
            _strength = (int)math.round(math.saturate(strength) * 100f);
            _height = (int)math.round(math.max(0.01f, height) * 100f);
        }

        /// <summary>Blend strength at the base, 0 (none) to 1 (the ground colour).</summary>
        public float Strength => _strength * 0.01f;

        /// <summary>Height above the pivot in metres where the blend fades out.</summary>
        public float Height => _height * 0.01f;

        /// <summary>True if the material blends at all.</summary>
        public bool IsActive => _strength > 0;

        /// <inheritdoc/>
        public bool Equals(FoliageMaterialGround other) => _strength == other._strength && (_strength == 0 || _height == other._height);

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is FoliageMaterialGround other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => _strength == 0 ? 0 : _strength * 7919 ^ _height;
    }
}
