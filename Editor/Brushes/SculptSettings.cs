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

    /// <summary>Settings of the sculpt tools (T-09, T-10), saved with the brush session (UX-06).</summary>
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
