using System;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Brushes
{
    /// <summary>Direction of the by-normal surface filter (MP-11).</summary>
    public enum NormalFilterDirection : byte
    {
        /// <summary>Surfaces facing up (floors).</summary>
        Up = 0,

        /// <summary>Surfaces facing down (ceilings, overhang undersides).</summary>
        Down = 1,

        /// <summary>Surfaces facing sideways (walls).</summary>
        Sideways = 2,

        /// <summary>Surfaces facing the camera's view direction.</summary>
        TowardsCamera = 3,
    }

    /// <summary>Settings of the material paint tools (T-14), saved with the brush session (UX-06).</summary>
    [Serializable]
    public sealed class PaintSettings
    {
        [SerializeField] private int _activeMaterial = 1;
        [SerializeField] private bool _sculptWithActiveMaterial;
        [SerializeField] private SurfaceFilter _filter = SurfaceFilter.CameraFacing;
        [SerializeField] private NormalFilterDirection _normalDirection = NormalFilterDirection.Down;
        [SerializeField] private float _normalAngle = 45f;
        [SerializeField] private int _replaceFrom = 2;
        [SerializeField] private float _fillMaxAngle = 45f;
        [SerializeField] private bool _fillSameMaterial = true;
        [SerializeField] private float _fillMaxDistance;
        [SerializeField] private int _tintHue;
        [SerializeField] private int _tintBrightness = -2;

        /// <summary>Palette index painted by Paint, Fill and Replace, and forced by sculpt tools when enabled.</summary>
        public int ActiveMaterial { get => _activeMaterial; set => _activeMaterial = math.clamp(value, 0, 31); }

        /// <summary>Sculpt tools give new terrain the active material instead of inheriting it (ST-17 override).</summary>
        public bool SculptWithActiveMaterial { get => _sculptWithActiveMaterial; set => _sculptWithActiveMaterial = value; }

        /// <summary>Surface filter of the brush paint tools (MP-11).</summary>
        public SurfaceFilter Filter { get => _filter; set => _filter = value; }

        /// <summary>Direction of the by-normal filter.</summary>
        public NormalFilterDirection NormalDirection { get => _normalDirection; set => _normalDirection = value; }

        /// <summary>Half angle of the by-normal filter in degrees.</summary>
        public float NormalAngle { get => _normalAngle; set => _normalAngle = math.clamp(value, 1f, 180f); }

        /// <summary>Material Replace changes into the active material.</summary>
        public int ReplaceFrom { get => _replaceFrom; set => _replaceFrom = math.clamp(value, 0, 31); }

        /// <summary>Fill: largest angle from the clicked surface's normal in degrees (180 = any).</summary>
        public float FillMaxAngle { get => _fillMaxAngle; set => _fillMaxAngle = math.clamp(value, 1f, 180f); }

        /// <summary>Fill: only surfaces with the clicked material.</summary>
        public bool FillSameMaterial { get => _fillSameMaterial; set => _fillSameMaterial = value; }

        /// <summary>Fill: largest distance from the click in metres (0 = unlimited).</summary>
        public float FillMaxDistance { get => _fillMaxDistance; set => _fillMaxDistance = math.max(0f, value); }

        /// <summary>Tint brush hue, 0 (none) to 15.</summary>
        public int TintHue { get => _tintHue; set => _tintHue = math.clamp(value, 0, 15); }

        /// <summary>Tint brush brightness step, -8 to 7.</summary>
        public int TintBrightness { get => _tintBrightness; set => _tintBrightness = math.clamp(value, -8, 7); }

        /// <summary>Target tint code of the tint brush.</summary>
        public byte TintCode => (byte)((_tintHue << 4) | (_tintBrightness & 15));

        /// <summary>The fill thresholds as runner settings.</summary>
        public FillSettings Fill => new FillSettings
        {
            MaxAngle = _fillMaxAngle,
            SameMaterial = _fillSameMaterial,
            MaxDistance = _fillMaxDistance,
            Band = PaintOp.DefaultBand,
        };

        /// <summary>World direction of the by-normal filter (Sideways is handled as "not up or down").</summary>
        public float3 NormalFilterVector(float3 viewDirection)
        {
            switch (_normalDirection)
            {
                case NormalFilterDirection.Up:
                    return new float3(0f, 1f, 0f);
                case NormalFilterDirection.Down:
                    return new float3(0f, -1f, 0f);
                case NormalFilterDirection.TowardsCamera:
                    return -math.normalizesafe(viewDirection);
                default:
                    return float3.zero;
            }
        }
    }
}
