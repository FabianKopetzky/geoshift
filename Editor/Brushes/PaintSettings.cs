using System;
using LowPolyWorldbuilder.Terrain.Fields;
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
        [SerializeField] private int _floorMaterial = 6;
        [SerializeField] private int _wallMaterial = 3;
        [SerializeField] private int _ceilingMaterial = 2;
        [SerializeField] private float _floorAngle = 40f;
        [SerializeField] private float _ceilingAngle = 40f;
        [SerializeField] private float _classTransition = 10f;
        [SerializeField] private Vector3 _classBoxCenter;
        [SerializeField] private Vector3 _classBoxSize;
        [SerializeField] private float _classBoxYaw;
        [SerializeField] private string _ruleSetGuid = "";
        [SerializeField] private bool _rulePreview = true;

        /// <summary>Status line of the last Surface Classes application (session only, shown in the brush overlay).</summary>
        [NonSerialized] public string SurfaceClassesStatus = "Click a surface to centre the box, then press Enter or Apply.";

        /// <summary>The material rule set used by the Rule Paint tool and the Material Rules panel (T-40), by asset GUID.</summary>
        public Terrain.Materials.MaterialRuleSet RuleSet
        {
            get
            {
                string path = string.IsNullOrEmpty(_ruleSetGuid) ? null : UnityEditor.AssetDatabase.GUIDToAssetPath(_ruleSetGuid);
                return string.IsNullOrEmpty(path) ? null : UnityEditor.AssetDatabase.LoadAssetAtPath<Terrain.Materials.MaterialRuleSet>(path);
            }
            set => _ruleSetGuid = value != null && UnityEditor.AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out string guid, out long _) ? guid : "";
        }

        /// <summary>Show the coloured preview of the rule set in the visible region (T-40).</summary>
        public bool RulePreview { get => _rulePreview; set => _rulePreview = value; }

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

        /// <summary>Surface Classes: floor material (default 6, Dirt).</summary>
        public int FloorMaterial { get => _floorMaterial; set => _floorMaterial = math.clamp(value, 0, 31); }

        /// <summary>Surface Classes: wall material (default 3, Cave Rock).</summary>
        public int WallMaterial { get => _wallMaterial; set => _wallMaterial = math.clamp(value, 0, 31); }

        /// <summary>Surface Classes: ceiling material (default 2, Rock).</summary>
        public int CeilingMaterial { get => _ceilingMaterial; set => _ceilingMaterial = math.clamp(value, 0, 31); }

        /// <summary>Surface Classes: largest angle of a floor normal from up, in degrees.</summary>
        public float FloorAngle { get => _floorAngle; set => _floorAngle = math.clamp(value, 0f, 90f); }

        /// <summary>Surface Classes: largest angle of a ceiling normal from down, in degrees.</summary>
        public float CeilingAngle { get => _ceilingAngle; set => _ceilingAngle = math.clamp(value, 0f, 90f); }

        /// <summary>Surface Classes: blend width at class boundaries, in degrees (DECISIONS T15-3).</summary>
        public float ClassTransition { get => _classTransition; set => _classTransition = math.clamp(value, 0f, 60f); }

        /// <summary>Surface Classes box centre (metres).</summary>
        public Vector3 ClassBoxCenter { get => _classBoxCenter; set => _classBoxCenter = value; }

        /// <summary>Surface Classes box size (metres); zero until the tool first places it.</summary>
        public Vector3 ClassBoxSize { get => _classBoxSize; set => _classBoxSize = Vector3.Max(value, Vector3.zero); }

        /// <summary>Surface Classes box rotation around up, in degrees.</summary>
        public float ClassBoxYaw { get => _classBoxYaw; set => _classBoxYaw = Mathf.Repeat(value, 360f); }

        /// <summary>The Surface Classes op for the current box and settings.</summary>
        public PaintOp SurfaceClassesOp(float voxelSize)
        {
            var shape = new BrushShape
            {
                Kind = BrushShapeKind.Box,
                Center = _classBoxCenter,
                Rotation = quaternion.RotateY(math.radians(_classBoxYaw)),
                Extents = (float3)(Vector3)(_classBoxSize * 0.5f),
            };
            shape.SetConstantFalloff(1f);
            return PaintOp.CreateSurfaceClasses(shape, (byte)_floorMaterial, (byte)_wallMaterial, (byte)_ceilingMaterial, _floorAngle, _ceilingAngle,
                _classTransition, voxelSize);
        }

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
