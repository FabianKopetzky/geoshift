using System;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Brushes
{
    /// <summary>Settings shared by the sculpt tools (T-09), saved with the brush session (UX-06).</summary>
    [Serializable]
    public sealed class SculptSettings
    {
        [SerializeField] private PushDirection _direction = PushDirection.AveragedNormal;
        [SerializeField] private float _blend = 0.5f;
        [SerializeField] private bool _preserveVolume = true;

        /// <summary>Direction Raise and Lower push the surface (ST-01).</summary>
        public PushDirection Direction { get => _direction; set => _direction = value; }

        /// <summary>Blend of added or removed terrain into the existing surface, 0 to 1 (ST-16).</summary>
        public float Blend { get => _blend; set => _blend = math.saturate(value); }

        /// <summary>Smooth keeps the enclosed volume (ST-02).</summary>
        public bool PreserveVolume { get => _preserveVolume; set => _preserveVolume = value; }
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
