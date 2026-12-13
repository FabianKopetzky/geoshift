using System;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Brushes
{
    /// <summary>
    /// Settings of the advanced terraform tools (T-38): Terrace, Erode, Naturalize, Roughen, Path / Ramp and the primitive
    /// stamps. Saved with the <see cref="BrushSession"/>.
    /// </summary>
    [Serializable]
    public sealed class TerraformSettings
    {
        [SerializeField] private float _terraceInterval = 4f;
        [SerializeField] private float _terraceOffset;
        [SerializeField] private float _terraceSlope = 0.3f;
        [SerializeField] private ErodeMode _erodeMode = ErodeMode.Thermal;
        [SerializeField] private float _erodeTalus = 32f;
        [SerializeField] private int _erodeIterations = 40;
        [SerializeField] private bool _erodeRegion;
        [SerializeField] private float _erodeRegionRadius = 30f;
        [SerializeField] private float _naturalizeScale = 3f;
        [SerializeField] private float _naturalizeAmplitude = 0.5f;
        [SerializeField] private int _naturalizeSeed = 1;
        [SerializeField] private RoughenKind _roughenKind = RoughenKind.Ridged;
        [SerializeField] private RoughenDirection _roughenDirection = RoughenDirection.Both;
        [SerializeField] private float _roughenScale = 4f;
        [SerializeField] private float _roughenAmplitude = 1f;
        [SerializeField] private int _roughenSeed = 1;
        [SerializeField] private float _rampWidth = 6f;
        [SerializeField] private float _rampSlope = 35f;
        [SerializeField] private float _rampReach = 24f;
        [SerializeField] private StampShape _stampShape = StampShape.Sphere;
        [SerializeField] private StampMode _stampMode = StampMode.Add;
        [SerializeField] private Vector3 _stampSize = new Vector3(6f, 6f, 6f);
        [SerializeField] private float _stampSmooth = 2f;

        /// <summary>Terrace: height between shelves in metres.</summary>
        public float TerraceInterval { get => _terraceInterval; set => _terraceInterval = math.clamp(value, 0.5f, 10f); }

        /// <summary>Terrace: world height of a shelf in metres.</summary>
        public float TerraceOffset { get => _terraceOffset; set => _terraceOffset = math.isfinite(value) ? value : 0f; }

        /// <summary>Terrace: riser share of the interval (0.02 steep steps, 1 gentle waves).</summary>
        public float TerraceSlope { get => _terraceSlope; set => _terraceSlope = math.clamp(value, 0.02f, 1f); }

        /// <summary>Erode: thermal, hydraulic or both.</summary>
        public ErodeMode ErodeMode { get => _erodeMode; set => _erodeMode = value; }

        /// <summary>Erode: angle of repose in degrees.</summary>
        public float ErodeTalus { get => _erodeTalus; set => _erodeTalus = math.clamp(value, 10f, 80f); }

        /// <summary>Erode: iterations of a region run.</summary>
        public int ErodeIterations { get => _erodeIterations; set => _erodeIterations = math.clamp(value, 1, 1000); }

        /// <summary>Erode: a click erodes a whole region (many iterations, with progress) instead of painting.</summary>
        public bool ErodeRegion { get => _erodeRegion; set => _erodeRegion = value; }

        /// <summary>Erode: radius of the region in metres.</summary>
        public float ErodeRegionRadius { get => _erodeRegionRadius; set => _erodeRegionRadius = math.clamp(value, 2f, 120f); }

        /// <summary>Naturalize: noise wavelength in metres.</summary>
        public float NaturalizeScale { get => _naturalizeScale; set => _naturalizeScale = math.clamp(value, 0.5f, 32f); }

        /// <summary>Naturalize: amplitude in voxels (at most 0.5).</summary>
        public float NaturalizeAmplitude { get => _naturalizeAmplitude; set => _naturalizeAmplitude = math.clamp(value, 0f, RoughenOp.NaturalizeMaxVoxels); }

        /// <summary>Naturalize: noise seed.</summary>
        public int NaturalizeSeed { get => _naturalizeSeed; set => _naturalizeSeed = value; }

        /// <summary>Roughen: noise type.</summary>
        public RoughenKind RoughenKind { get => _roughenKind; set => _roughenKind = value; }

        /// <summary>Roughen: raise, lower or both.</summary>
        public RoughenDirection RoughenDirection { get => _roughenDirection; set => _roughenDirection = value; }

        /// <summary>Roughen: noise wavelength in metres.</summary>
        public float RoughenScale { get => _roughenScale; set => _roughenScale = math.clamp(value, 0.5f, 64f); }

        /// <summary>Roughen: amplitude of one application in metres.</summary>
        public float RoughenAmplitude { get => _roughenAmplitude; set => _roughenAmplitude = math.clamp(value, 0f, 4f); }

        /// <summary>Roughen: noise seed.</summary>
        public int RoughenSeed { get => _roughenSeed; set => _roughenSeed = value; }

        /// <summary>Ramp: half width of new nodes in metres.</summary>
        public float RampWidth { get => _rampWidth; set => _rampWidth = math.clamp(value, 0.5f, 40f); }

        /// <summary>Ramp: embankment slope in degrees.</summary>
        public float RampSlope { get => _rampSlope; set => _rampSlope = math.clamp(value, 10f, 80f); }

        /// <summary>Ramp: horizontal reach of the embankments in metres.</summary>
        public float RampReach { get => _rampReach; set => _rampReach = math.clamp(value, 2f, 80f); }

        /// <summary>Stamp: primitive.</summary>
        public StampShape StampShape { get => _stampShape; set => _stampShape = value; }

        /// <summary>Stamp: add, subtract, smooth union or smooth subtract.</summary>
        public StampMode StampMode { get => _stampMode; set => _stampMode = value; }

        /// <summary>Stamp: half extents or radii in metres.</summary>
        public Vector3 StampSize { get => _stampSize; set => _stampSize = Vector3.Max(value, new Vector3(0.25f, 0.25f, 0.25f)); }

        /// <summary>Stamp: blend width of the smooth modes in metres.</summary>
        public float StampSmooth { get => _stampSmooth; set => _stampSmooth = math.clamp(value, 0f, 16f); }
    }
}
