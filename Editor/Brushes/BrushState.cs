using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Brushes
{
    /// <summary>
    /// The current brush settings shared by every world tool (BR-01): the selected preset, radius and strength, the
    /// invert toggle, and the modifiers held right now. Turns a <see cref="BrushDab"/> into a placed <see cref="BrushShape"/>.
    /// </summary>
    [Serializable]
    public sealed class BrushState
    {
        /// <summary>Smallest brush radius in metres.</summary>
        public const float MinSize = 0.25f;

        /// <summary>Largest brush radius in metres.</summary>
        public const float MaxSize = 256f;

        [SerializeField] private BrushDefinition _brush;
        [SerializeField] private float _size = 4f;
        [SerializeField] private float _strength = 0.5f;
        [SerializeField] private bool _invert;
        [SerializeField] private bool _airPlacement;
        [SerializeField] private float _airDistance = 20f;
        [SerializeField] private SymmetryMode _symmetry;
        [SerializeField] private Vector3 _symmetryCenter;
        [SerializeField] private float _symmetryAngle;
        [SerializeField] private int _radialCount = 4;
        [SerializeField] private bool _pressureSize;
        [SerializeField] private bool _pressureStrength = true;
        [SerializeField] private float _pressureMinimum = 0.15f;

        /// <summary>Symmetry of every brush stroke (BR-09, T-42).</summary>
        public SymmetryMode Symmetry { get => _symmetry; set => _symmetry = value; }

        /// <summary>Pivot of the symmetry: the mirror planes and the radial axis pass through it.</summary>
        public Vector3 SymmetryCenter { get => _symmetryCenter; set => _symmetryCenter = value; }

        /// <summary>Yaw in degrees of the vertical mirror plane of <see cref="SymmetryMode.Plane"/> (0 = the plane x = centre).</summary>
        public float SymmetryAngle { get => _symmetryAngle; set => _symmetryAngle = value; }

        /// <summary>Copies of <see cref="SymmetryMode.Radial"/>, 2 to 32.</summary>
        public int RadialCount { get => _radialCount; set => _radialCount = math.clamp(value, 2, 32); }

        /// <summary>Pen pressure scales the brush size (BR-10).</summary>
        public bool PressureSize { get => _pressureSize; set => _pressureSize = value; }

        /// <summary>Pen pressure scales the strength (BR-10).</summary>
        public bool PressureStrength { get => _pressureStrength; set => _pressureStrength = value; }

        /// <summary>Share of size and strength kept at the lightest pressure, 0 to 1.</summary>
        public float PressureMinimum { get => _pressureMinimum; set => _pressureMinimum = math.saturate(value); }

        /// <summary>Pen pressure of the current stroke, 0 to 1 (1 for the mouse). Set by the tools, not saved.</summary>
        public float Pressure { get; set; } = 1f;

        /// <summary>Scale pressure gives a mapped quantity: 1 when the mapping is off.</summary>
        public float PressureScale(bool mapped) => mapped ? math.lerp(_pressureMinimum, 1f, math.saturate(Pressure)) : 1f;

        /// <summary>
        /// The symmetric copies of a dab (BR-09), the dab itself first. Mirrors reflect position, normal and view direction
        /// across the plane; radial copies rotate them about the vertical axis through <see cref="SymmetryCenter"/>.
        /// </summary>
        /// <param name="dab">The dab under the cursor.</param>
        /// <param name="view">Camera forward direction.</param>
        /// <param name="output">Cleared, then filled with (dab, view direction) pairs.</param>
        public void SymmetricDabs(in BrushDab dab, float3 view, List<(BrushDab Dab, float3 View)> output)
        {
            output.Clear();
            output.Add((dab, view));
            float3 c = _symmetryCenter;
            switch (_symmetry)
            {
                case SymmetryMode.MirrorX:
                    output.Add(Mirror(dab, view, c, new float3(1f, 0f, 0f)));
                    break;
                case SymmetryMode.MirrorZ:
                    output.Add(Mirror(dab, view, c, new float3(0f, 0f, 1f)));
                    break;
                case SymmetryMode.MirrorXZ:
                    (BrushDab Dab, float3 View) x = Mirror(dab, view, c, new float3(1f, 0f, 0f));
                    output.Add(x);
                    output.Add(Mirror(dab, view, c, new float3(0f, 0f, 1f)));
                    output.Add(Mirror(x.Dab, x.View, c, new float3(0f, 0f, 1f)));
                    break;
                case SymmetryMode.Plane:
                    float a = math.radians(_symmetryAngle);
                    output.Add(Mirror(dab, view, c, new float3(math.cos(a), 0f, -math.sin(a))));
                    break;
                case SymmetryMode.Radial:
                    for (int i = 1; i < _radialCount; i++)
                    {
                        quaternion q = quaternion.RotateY(i * 2f * math.PI / _radialCount);
                        BrushDab copy = dab;
                        copy.Position = c + math.mul(q, dab.Position - c);
                        copy.Normal = math.mul(q, dab.Normal);
                        output.Add((copy, math.mul(q, view)));
                    }

                    break;
            }
        }

        private static (BrushDab, float3) Mirror(in BrushDab dab, float3 view, float3 center, float3 n)
        {
            BrushDab copy = dab;
            copy.Position = dab.Position - 2f * math.dot(dab.Position - center, n) * n;
            copy.Normal = dab.Normal - 2f * math.dot(dab.Normal, n) * n;
            return (copy, view - 2f * math.dot(view, n) * n);
        }

        /// <summary>Selected preset; may be null (a soft sphere is used).</summary>
        public BrushDefinition Brush { get => _brush; set => _brush = value; }

        /// <summary>Brush radius in metres.</summary>
        public float Size { get => _size; set => _size = math.clamp(value, MinSize, MaxSize); }

        /// <summary>Strength (opacity) from 0 to 1.</summary>
        public float Strength { get => _strength; set => _strength = math.saturate(value); }

        /// <summary>Invert toggle (subtract instead of add). Holding Ctrl flips it for one stroke.</summary>
        public bool Invert { get => _invert; set => _invert = value; }

        /// <summary>
        /// Air placement (BR-07): when the cursor ray hits no terrain, the brush is placed <see cref="AirDistance"/> metres
        /// along the view ray, so terrain can be added or carved in free space.
        /// </summary>
        public bool AirPlacement { get => _airPlacement; set => _airPlacement = value; }

        /// <summary>Distance along the view ray for air placement, in metres.</summary>
        public float AirDistance { get => _airDistance; set => _airDistance = math.clamp(value, 0.5f, 5000f); }

        /// <summary>Ctrl (Cmd on macOS) is held: invert this stroke.</summary>
        public bool InvertHeld { get; set; }

        /// <summary>Shift is held: smooth instead of the tool's own action (BR-08).</summary>
        public bool SmoothHeld { get; set; }

        /// <summary>Invert in effect right now.</summary>
        public bool EffectiveInvert => _invert != InvertHeld;

        /// <summary>Distance between dabs in metres for the current preset and size.</summary>
        public float SpacingMetres => (_brush != null ? _brush.Spacing : 0.25f) * _size;

        /// <summary>Scales the size by a factor (the <c>[</c> and <c>]</c> shortcuts).</summary>
        public void ScaleSize(float factor) => Size = _size * factor;

        /// <summary>Changes the strength by an amount.</summary>
        public void AddStrength(float amount) => Strength = _strength + amount;

        /// <summary>
        /// The rotation whose local Y is the brush axis for the preset's alignment.
        /// </summary>
        /// <param name="normal">Surface normal at the dab.</param>
        /// <param name="viewDirection">Camera forward direction.</param>
        public quaternion Frame(float3 normal, float3 viewDirection)
        {
            BrushAlignment alignment = _brush != null ? _brush.Alignment : BrushAlignment.SurfaceNormal;
            float3 axis = alignment switch
            {
                BrushAlignment.WorldUp => new float3(0f, 1f, 0f),
                BrushAlignment.ViewDirection => -math.normalizesafe(viewDirection, new float3(0f, 0f, 1f)),
                _ => math.normalizesafe(normal, new float3(0f, 1f, 0f)),
            };

            // Keep the brush's local Z pointing roughly along world Z (or X when the axis is close to Z), so rotation
            // and images stay stable while the cursor moves.
            float3 reference = math.abs(axis.z) < 0.9f ? new float3(0f, 0f, 1f) : new float3(1f, 0f, 0f);
            float3 x = math.normalize(math.cross(axis, reference));
            float3 z = math.cross(x, axis);
            return new quaternion(new float3x3(x, axis, z));
        }

        /// <summary>
        /// Places the preset at a dab with the per-dab jitter (BR-02). Jitter comes from <see cref="Hash"/> of the stroke
        /// seed and the dab index, so a stroke is reproducible.
        /// </summary>
        /// <param name="dab">The dab.</param>
        /// <param name="viewDirection">Camera forward direction.</param>
        /// <param name="strokeSeed">Seed of the stroke.</param>
        /// <param name="strength">Strength of this dab after jitter, 0 to 1.</param>
        /// <param name="applyJitter">False for the cursor preview, which shows the brush without jitter.</param>
        public BrushShape CreateShape(in BrushDab dab, float3 viewDirection, uint strokeSeed, out float strength, bool applyJitter = true)
        {
            var rng = new Rng(Hash.Hash32(dab.Index, strokeSeed), strokeSeed);
            float sizeJitter = _brush != null && applyJitter ? _brush.SizeJitter : 0f;
            float rotationJitter = _brush != null && applyJitter ? _brush.RotationJitter : 0f;
            float strengthJitter = _brush != null && applyJitter ? _brush.StrengthJitter : 0f;
            float radius = _size * (1f - sizeJitter * rng.NextFloat()) * (applyJitter ? PressureScale(_pressureSize) : 1f);
            float rotation = rotationJitter * rng.NextFloat(-1f, 1f);
            strength = _strength * (1f - strengthJitter * rng.NextFloat()) * (applyJitter ? PressureScale(_pressureStrength) : 1f);
            uint noiseSeed = rng.NextUInt();
            quaternion frame = Frame(dab.Normal, viewDirection);
            if (_brush != null)
            {
                return _brush.CreateShape(dab.Position, frame, radius, rotation, noiseSeed);
            }

            var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = dab.Position, Rotation = frame, Extents = radius };
            float[] table = new float[BrushShape.FalloffResolution];
            BrushDefinition.BakeFalloff(BrushDefinition.DefaultFalloff(), table);
            shape.SetFalloff(table);
            return shape;
        }
    }

    /// <summary>Symmetry of brush strokes (BR-09).</summary>
    public enum SymmetryMode
    {
        /// <summary>No symmetry.</summary>
        Off,

        /// <summary>Mirror across the plane x = centre.</summary>
        MirrorX,

        /// <summary>Mirror across the plane z = centre.</summary>
        MirrorZ,

        /// <summary>Mirror across both (four copies).</summary>
        MirrorXZ,

        /// <summary>Mirror across a vertical plane through the centre at an angle.</summary>
        Plane,

        /// <summary>N copies rotated about the vertical axis through the centre.</summary>
        Radial,
    }

    /// <summary>A named snapshot of the brush, sculpt and paint settings (UX-06).</summary>
    [Serializable]
    public sealed class ToolPreset
    {
        /// <summary>Preset name.</summary>
        public string Name;

        /// <summary>The settings as editor JSON (brush assets referenced by GUID).</summary>
        public string Json;
    }

    /// <summary>
    /// Holds the one <see cref="BrushState"/> of the editor session, saved in the user's preferences folder so brush,
    /// size and strength survive editor restarts.
    /// </summary>
    [FilePath("LowPolyWorldbuilder/BrushSession.asset", FilePathAttribute.Location.PreferencesFolder)]
    public sealed class BrushSession : ScriptableSingleton<BrushSession>
    {
        [SerializeField] private BrushState _state = new BrushState();
        [SerializeField] private SculptSettings _sculpt = new SculptSettings();
        [SerializeField] private TerraformSettings _terraform = new TerraformSettings();
        [SerializeField] private PaintSettings _paint = new PaintSettings();
        [SerializeField] private FoliagePaintSettings _foliage = new FoliagePaintSettings();
        [SerializeField] private List<ToolPreset> _presets = new List<ToolPreset>();

        /// <summary>The shared brush state.</summary>
        public BrushState State => _state;

        /// <summary>Settings of the sculpt tools.</summary>
        public SculptSettings Sculpt => _sculpt ??= new SculptSettings();

        /// <summary>Settings of the advanced terraform tools (T-38).</summary>
        public TerraformSettings Terraform => _terraform ??= new TerraformSettings();

        /// <summary>Settings of the material paint tools (T-14).</summary>
        public PaintSettings Paint => _paint ??= new PaintSettings();

        /// <summary>Settings and palette of the foliage tools (T-25).</summary>
        public FoliagePaintSettings Foliage => _foliage ??= new FoliagePaintSettings();

        /// <summary>Timing of the last sculpt dabs (not saved).</summary>
        [NonSerialized] public SculptTimings Timings;

        /// <summary>True while Level's eyedropper waits for a click to pick the target height (T-10, not saved).</summary>
        [NonSerialized] public bool EyedropperArmed;

        /// <summary>Raised after a setting changed through <see cref="NotifyChanged"/>.</summary>
        public event Action Changed;

        /// <summary>Saved tool presets (UX-06), in the order they were saved.</summary>
        public IReadOnlyList<ToolPreset> Presets => _presets ??= new List<ToolPreset>();

        /// <summary>
        /// Saves the current brush, sculpt and paint settings as a named preset (UX-06), replacing one of the same name.
        /// Presets live in the user's preferences folder with the session, so they persist across sessions and projects.
        /// </summary>
        public ToolPreset SavePreset(string presetName)
        {
            if (string.IsNullOrWhiteSpace(presetName))
            {
                throw new ArgumentException("A preset needs a name.", nameof(presetName));
            }

            var payload = new ToolPresetPayload { State = _state, Sculpt = Sculpt, Paint = Paint };
            var preset = new ToolPreset { Name = presetName.Trim(), Json = EditorJsonUtility.ToJson(payload) };
            int index = IndexOfPreset(preset.Name);
            if (index >= 0)
            {
                _presets[index] = preset;
            }
            else
            {
                _presets.Add(preset);
            }

            NotifyChanged();
            return preset;
        }

        /// <summary>Restores a saved preset's brush, sculpt and paint settings. False if there is none of that name.</summary>
        public bool ApplyPreset(string presetName)
        {
            int index = IndexOfPreset(presetName);
            if (index < 0)
            {
                return false;
            }

            var payload = new ToolPresetPayload { State = new BrushState(), Sculpt = new SculptSettings(), Paint = new PaintSettings() };
            EditorJsonUtility.FromJsonOverwrite(_presets[index].Json, payload);
            _state = payload.State ?? new BrushState();
            _sculpt = payload.Sculpt ?? new SculptSettings();
            _paint = payload.Paint ?? new PaintSettings();
            NotifyChanged();
            return true;
        }

        /// <summary>Deletes a saved preset. False if there is none of that name.</summary>
        public bool DeletePreset(string presetName)
        {
            int index = IndexOfPreset(presetName);
            if (index < 0)
            {
                return false;
            }

            _presets.RemoveAt(index);
            NotifyChanged();
            return true;
        }

        private int IndexOfPreset(string presetName)
        {
            _presets ??= new List<ToolPreset>();
            for (int i = 0; i < _presets.Count; i++)
            {
                if (string.Equals(_presets[i].Name, presetName, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        [Serializable]
        private sealed class ToolPresetPayload
        {
            public BrushState State;
            public SculptSettings Sculpt;
            public PaintSettings Paint;
        }

        /// <summary>Saves the state and tells listeners (overlay, cursor) to refresh.</summary>
        public void NotifyChanged()
        {
            Save(true);
            Changed?.Invoke();
        }
    }
}
