using System;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Brushes
{
    /// <summary>Direction Extrude pulls terrain (ST-05).</summary>
    public enum ExtrudeDirection : byte
    {
        /// <summary>Along the surface normal at the click.</summary>
        SurfaceNormal = 0,

        /// <summary>Towards the camera.</summary>
        View = 1,

        /// <summary>World X, on the side the surface faces.</summary>
        AxisX = 2,

        /// <summary>World Y, on the side the surface faces.</summary>
        AxisY = 3,

        /// <summary>World Z, on the side the surface faces.</summary>
        AxisZ = 4,
    }

    /// <summary>Mode of the Cave tool (ST-08).</summary>
    public enum CaveMode : byte
    {
        /// <summary>Carve a tube along a path of nodes (preview, then commit).</summary>
        Tunnel = 0,

        /// <summary>Carve a noisy ellipsoid (preview, then commit).</summary>
        Chamber = 1,

        /// <summary>Drag from the surface to carve inward along the view direction.</summary>
        Entrance = 2,

        /// <summary>Carve noisy spheres along a brush stroke.</summary>
        Freehand = 3,
    }

    /// <summary>Settings of the sculpt tools (T-09 to T-12), saved with the brush session (UX-06).</summary>
    [Serializable]
    public sealed class SculptSettings
    {
        [SerializeField] private PushDirection _direction = PushDirection.AveragedNormal;
        [SerializeField] private float _blend = 0.5f;
        [SerializeField] private bool _preserveVolume = true;
        [SerializeField] private PlaneMode _flattenMode = PlaneMode.Both;
        [SerializeField] private bool _flattenHorizontal;
        [SerializeField] private float _levelHeight = 10f;
        [SerializeField] private PlaneMode _levelMode = PlaneMode.Both;
        [SerializeField] private bool _levelLimit;
        [SerializeField] private float _levelMaxCut = 4f;
        [SerializeField] private float _levelMaxFill = 4f;
        [SerializeField] private ExtrudeDirection _extrudeDirection = ExtrudeDirection.SurfaceNormal;
        [SerializeField] private float _extrudeTip = 0.35f;
        [SerializeField] private float _undercutTip = 0.7f;
        [SerializeField] private float _undercutLip = 0.2f;
        [SerializeField] private CaveMode _caveMode = CaveMode.Tunnel;
        [SerializeField] private float _caveRadiusNoise = 0.25f;
        [SerializeField] private float _caveWobble = 1f;
        [SerializeField] private float _caveNoiseScale = 8f;
        [SerializeField] private float _caveFloor = 0.4f;
        [SerializeField] private int _caveSeed = 1;
        [SerializeField] private float _caveSlopeLimit = 35f;
        [SerializeField] private float _caveDepth = 1f;
        [SerializeField] private Vector3 _chamberRadii = new Vector3(8f, 5f, 8f);
        [SerializeField] private float _cliffHeight = 20f;
        [SerializeField] private float _cliffFaceAngle = 80f;
        [SerializeField] private float _cliffPlateau = 12f;
        [SerializeField] private float _cliffLayer = 5f;
        [SerializeField] private float _cliffLedge = 2.5f;
        [SerializeField] private float _cliffTalus = 0.3f;
        [SerializeField] private float _cliffRoughness = 0.8f;
        [SerializeField] private float _cliffErosion = 2f;
        [SerializeField] private float _cliffNoiseScale = 6f;
        [SerializeField] private int _cliffSeed = 1;
        [SerializeField] private bool _cliffFlip;
        [SerializeField] private int _cliffFaceMaterial = 2;

        /// <summary>Direction Raise and Lower push the surface (ST-01).</summary>
        public PushDirection Direction { get => _direction; set => _direction = value; }

        /// <summary>Blend of added or removed terrain into the existing surface, 0 to 1 (ST-16).</summary>
        public float Blend { get => _blend; set => _blend = math.saturate(value); }

        /// <summary>Smooth keeps the enclosed volume (ST-02).</summary>
        public bool PreserveVolume { get => _preserveVolume; set => _preserveVolume = value; }

        /// <summary>Flatten cuts, fills or both (ST-03).</summary>
        public PlaneMode FlattenMode { get => _flattenMode; set => _flattenMode = value; }

        /// <summary>Flatten's plane is horizontal instead of following the surface normal at the first click (ST-03).</summary>
        public bool FlattenHorizontal { get => _flattenHorizontal; set => _flattenHorizontal = value; }

        /// <summary>Level's target height in metres (ST-04).</summary>
        public float LevelHeight { get => _levelHeight; set => _levelHeight = math.isfinite(value) ? value : 0f; }

        /// <summary>Level cuts, fills or both.</summary>
        public PlaneMode LevelMode { get => _levelMode; set => _levelMode = value; }

        /// <summary>Level limits how far the surface moves (<see cref="LevelMaxCut"/>, <see cref="LevelMaxFill"/>).</summary>
        public bool LevelLimit { get => _levelLimit; set => _levelLimit = value; }

        /// <summary>Largest downward move of Level in metres, when <see cref="LevelLimit"/> is on.</summary>
        public float LevelMaxCut { get => _levelMaxCut; set => _levelMaxCut = math.max(0.1f, value); }

        /// <summary>Largest upward move of Level in metres, when <see cref="LevelLimit"/> is on.</summary>
        public float LevelMaxFill { get => _levelMaxFill; set => _levelMaxFill = math.max(0.1f, value); }

        /// <summary>Direction Extrude pulls terrain (ST-05).</summary>
        public ExtrudeDirection ExtrudeDirection { get => _extrudeDirection; set => _extrudeDirection = value; }

        /// <summary>Extrude's smallest radius fraction at the tip, 0 to 1 (with the brush falloff shaping the profile).</summary>
        public float ExtrudeTip { get => _extrudeTip; set => _extrudeTip = math.saturate(value); }

        /// <summary>Undercut's smallest radius fraction at the back of the carve, 0 to 1.</summary>
        public float UndercutTip { get => _undercutTip; set => _undercutTip = math.saturate(value); }

        /// <summary>Undercut's lip size as a fraction of the brush radius, 0 (no lip) to 0.5 (ST-06).</summary>
        public float UndercutLip { get => _undercutLip; set => _undercutLip = math.clamp(value, 0f, 0.5f); }

        /// <summary>Cave tool mode (ST-08).</summary>
        public CaveMode CaveMode { get => _caveMode; set => _caveMode = value; }

        /// <summary>Cave radius variation as a fraction of the radius, 0 to 1.</summary>
        public float CaveRadiusNoise { get => _caveRadiusNoise; set => _caveRadiusNoise = math.saturate(value); }

        /// <summary>Cave wall wobble (domain warp) in metres.</summary>
        public float CaveWobble { get => _caveWobble; set => _caveWobble = math.clamp(value, 0f, 16f); }

        /// <summary>Wavelength of the cave noise in metres.</summary>
        public float CaveNoiseScale { get => _caveNoiseScale; set => _caveNoiseScale = math.clamp(value, 0.5f, 256f); }

        /// <summary>Floor flattening, 0 (round) to 1 (floor at the centre line).</summary>
        public float CaveFloor { get => _caveFloor; set => _caveFloor = math.saturate(value); }

        /// <summary>Seed of the cave noise.</summary>
        public int CaveSeed { get => _caveSeed; set => _caveSeed = value; }

        /// <summary>Tunnel segments steeper than this (degrees) are marked as not walkable.</summary>
        public float CaveSlopeLimit { get => _caveSlopeLimit; set => _caveSlopeLimit = math.clamp(value, 1f, 90f); }

        /// <summary>How far a clicked tunnel node or chamber goes into the terrain, in radii (DECISIONS T11-1).</summary>
        public float CaveDepth { get => _caveDepth; set => _caveDepth = math.clamp(value, 0f, 10f); }

        /// <summary>Semi-axes of a new chamber in metres.</summary>
        public float3 ChamberRadii { get => _chamberRadii; set => _chamberRadii = math.max(value, 0.5f); }

        /// <summary>Height of a new cliff node in metres (ST-07).</summary>
        public float CliffHeight { get => _cliffHeight; set => _cliffHeight = math.clamp(value, 1f, 256f); }

        /// <summary>Cliff face angle in degrees from horizontal.</summary>
        public float CliffFaceAngle { get => _cliffFaceAngle; set => _cliffFaceAngle = math.clamp(value, 30f, 85f); }

        /// <summary>Depth of the cliff's plateau in metres before it blends back into the terrain.</summary>
        public float CliffPlateau { get => _cliffPlateau; set => _cliffPlateau = math.clamp(value, 0f, 200f); }

        /// <summary>Rock layer thickness in metres (ledge spacing).</summary>
        public float CliffLayer { get => _cliffLayer; set => _cliffLayer = math.clamp(value, 0.5f, 64f); }

        /// <summary>Ledge depth in metres; 0 for no strata.</summary>
        public float CliffLedge { get => _cliffLedge; set => _cliffLedge = math.clamp(value, 0f, 16f); }

        /// <summary>Talus height as a fraction of the cliff height.</summary>
        public float CliffTalus { get => _cliffTalus; set => _cliffTalus = math.saturate(value); }

        /// <summary>Face roughness amplitude in metres.</summary>
        public float CliffRoughness { get => _cliffRoughness; set => _cliffRoughness = math.clamp(value, 0f, 16f); }

        /// <summary>Erosion noise amplitude in metres.</summary>
        public float CliffErosion { get => _cliffErosion; set => _cliffErosion = math.clamp(value, 0f, 32f); }

        /// <summary>Wavelength of the cliff noise in metres.</summary>
        public float CliffNoiseScale { get => _cliffNoiseScale; set => _cliffNoiseScale = math.clamp(value, 1f, 128f); }

        /// <summary>Seed of the cliff noise.</summary>
        public int CliffSeed { get => _cliffSeed; set => _cliffSeed = value; }

        /// <summary>Puts the cliff's high side on the right of the drawing direction.</summary>
        public bool CliffFlip { get => _cliffFlip; set => _cliffFlip = value; }

        /// <summary>Palette material of the cliff face and talus, or -1 to keep the terrain's material.</summary>
        public int CliffFaceMaterial { get => _cliffFaceMaterial; set => _cliffFaceMaterial = math.clamp(value, -1, 255); }

        /// <summary>The cliff settings as op parameters.</summary>
        public CliffShapeSettings CliffShape => new CliffShapeSettings
        {
            FaceAngle = _cliffFaceAngle,
            PlateauDepth = _cliffPlateau,
            LayerThickness = _cliffLayer,
            LedgeDepth = _cliffLedge,
            Talus = _cliffTalus,
            Roughness = _cliffRoughness,
            Erosion = _cliffErosion,
            NoiseScale = _cliffNoiseScale,
            Seed = (uint)_cliffSeed,
            FlipSide = _cliffFlip,
            FaceMaterial = _cliffFaceMaterial,
        };

        /// <summary>The cave noise, floor and blend settings as op parameters.</summary>
        public CaveShapeSettings CaveShape => new CaveShapeSettings
        {
            RadiusNoise = _caveRadiusNoise,
            Wobble = _caveWobble,
            NoiseScale = _caveNoiseScale,
            Floor = _caveFloor,
            Seed = (uint)_caveSeed,
            Blend = _blend,
        };
    }

    /// <summary>Timing of the last sculpt dabs, shown in the brush overlay (T-09 review gate).</summary>
    public struct SculptTimings
    {
        /// <summary>Time to apply the last dab to the field, in milliseconds.</summary>
        public double LastOpMs;

        /// <summary>Time from the last measured dab until its result was meshed, in milliseconds.</summary>
        public double LastVisibleMs;

        /// <summary>Slowest dab-to-visible time of the current or last stroke.</summary>
        public double StrokeMaxVisibleMs;

        /// <summary>Bricks written by the last dab.</summary>
        public int LastBricksWritten;

        /// <summary>Dabs measured in the current or last stroke.</summary>
        public int StrokeDabs;
    }
}
