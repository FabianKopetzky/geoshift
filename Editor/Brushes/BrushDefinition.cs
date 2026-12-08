using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Brushes
{
    /// <summary>Which axis a brush stamp is aligned to (BR-05): its local Y, the axis images are projected along.</summary>
    public enum BrushAlignment
    {
        /// <summary>The surface normal at the cursor.</summary>
        SurfaceNormal = 0,

        /// <summary>World up.</summary>
        WorldUp = 1,

        /// <summary>Towards the camera, against the view direction.</summary>
        ViewDirection = 2,
    }

    /// <summary>
    /// A brush preset (BR-02, BR-04, BR-05), saved and shared as an asset: shape, proportions, falloff curve, spacing,
    /// rotation, per-dab jitter, noise and an optional grayscale image. One brush system serves every tool (BR-01): tools
    /// get a blittable <see cref="BrushShape"/> from <see cref="CreateShape"/>. Size and strength are not part of the
    /// preset; they live in <see cref="BrushState"/> and are shared across brushes.
    /// </summary>
    [CreateAssetMenu(menuName = "Low Poly Worldbuilder/Brush", fileName = "New Brush", order = 2)]
    public sealed unsafe class BrushDefinition : ScriptableObject
    {
        /// <summary>Largest image mask edge length; larger textures are downsampled.</summary>
        public const int MaxImageSize = 256;

        [SerializeField] private BrushShapeKind _shape = BrushShapeKind.Sphere;
        [SerializeField] private Vector3 _proportions = Vector3.one;
        [SerializeField] private AnimationCurve _falloff = DefaultFalloff();
        [SerializeField, Range(0.05f, 2f)] private float _spacing = 0.25f;
        [SerializeField, Range(-180f, 180f)] private float _rotation;
        [SerializeField] private BrushAlignment _alignment = BrushAlignment.SurfaceNormal;
        [SerializeField, Range(0f, 1f)] private float _sizeJitter;
        [SerializeField, Range(0f, 180f)] private float _rotationJitter;
        [SerializeField, Range(0f, 1f)] private float _strengthJitter;
        [SerializeField, Range(0f, 1f)] private float _noiseAmount;
        [SerializeField, Min(0.01f)] private float _noiseScale = 0.5f;
        [SerializeField] private Texture2D _image;

        private readonly float[] _falloffTable = new float[BrushShape.FalloffResolution];
        private bool _falloffBaked;
        private NativeScope _scope;
        private NativeArray<byte> _mask;
        private int _maskSize;
        private Texture2D _maskSource;

        /// <summary>Volume of the stamp.</summary>
        public BrushShapeKind Shape { get => _shape; set { _shape = value; Invalidate(); } }

        /// <summary>Half extents relative to the brush radius (X, Y = brush axis, Z). (1, 1, 1) is round.</summary>
        public Vector3 Proportions { get => _proportions; set => _proportions = value; }

        /// <summary>Weight over the normalised distance from the centre (0 centre, 1 edge). Values below 0 push the other way.</summary>
        public AnimationCurve Falloff { get => _falloff; set { _falloff = value; Invalidate(); } }

        /// <summary>Distance between dabs as a fraction of the brush radius (BR-02).</summary>
        public float Spacing { get => _spacing; set => _spacing = value; }

        /// <summary>Rotation around the brush axis in degrees.</summary>
        public float Rotation { get => _rotation; set => _rotation = value; }

        /// <summary>Axis the stamp is aligned to.</summary>
        public BrushAlignment Alignment { get => _alignment; set => _alignment = value; }

        /// <summary>Random size reduction per dab, 0 to 1 of the radius.</summary>
        public float SizeJitter { get => _sizeJitter; set => _sizeJitter = value; }

        /// <summary>Random rotation per dab, up to this many degrees either way.</summary>
        public float RotationJitter { get => _rotationJitter; set => _rotationJitter = value; }

        /// <summary>Random strength reduction per dab, 0 to 1.</summary>
        public float StrengthJitter { get => _strengthJitter; set => _strengthJitter = value; }

        /// <summary>How much noise cuts into the weight (Rocky brush).</summary>
        public float NoiseAmount { get => _noiseAmount; set => _noiseAmount = value; }

        /// <summary>Noise feature size relative to the brush radius.</summary>
        public float NoiseScale { get => _noiseScale; set => _noiseScale = value; }

        /// <summary>Grayscale image for <see cref="BrushShapeKind.Image"/> brushes (any import settings).</summary>
        public Texture2D Image { get => _image; set { _image = value; Invalidate(); } }

        /// <summary>The falloff curve baked into <see cref="BrushShape.FalloffResolution"/> entries.</summary>
        public float[] FalloffTable
        {
            get
            {
                if (!_falloffBaked)
                {
                    BakeFalloff(_falloff, _falloffTable);
                    _falloffBaked = true;
                }

                return _falloffTable;
            }
        }

        /// <summary>The default soft falloff: 1 at the centre, smooth down to 0 at the edge.</summary>
        public static AnimationCurve DefaultFalloff() => new AnimationCurve(new Keyframe(0f, 1f, 0f, 0f), new Keyframe(1f, 0f, 0f, 0f));

        /// <summary>Samples a curve into a lookup table, clamped to [-1, 1]. A missing curve gives a constant 1.</summary>
        public static void BakeFalloff(AnimationCurve curve, float[] table)
        {
            for (int i = 0; i < table.Length; i++)
            {
                float t = i / (float)(table.Length - 1);
                table[i] = curve == null || curve.length == 0 ? 1f : math.clamp(curve.Evaluate(t), -1f, 1f);
            }
        }

        /// <summary>
        /// Builds the blittable stamp for one dab.
        /// </summary>
        /// <param name="center">World position of the stamp.</param>
        /// <param name="frame">Rotation whose local Y is the brush axis (see <see cref="BrushAlignment"/>), before the preset's own rotation.</param>
        /// <param name="radius">Brush radius in metres.</param>
        /// <param name="extraRotation">Additional rotation around the axis in degrees (jitter).</param>
        /// <param name="noiseSeed">Seed for the noise pattern.</param>
        public BrushShape CreateShape(float3 center, quaternion frame, float radius, float extraRotation = 0f, uint noiseSeed = 0u)
        {
            var shape = new BrushShape
            {
                Kind = _shape,
                Center = center,
                Rotation = math.mul(frame, quaternion.AxisAngle(new float3(0f, 1f, 0f), math.radians(_rotation + extraRotation))),
                Extents = math.max((float3)_proportions, 0.01f) * radius,
                NoiseAmount = _noiseAmount,
                NoiseFrequency = 1f / math.max(_noiseScale * radius, 1e-3f),
                NoiseSeed = noiseSeed,
            };
            shape.SetFalloff(FalloffTable);
            if (_shape == BrushShapeKind.Image && EnsureMask())
            {
                shape.ImageMask = (System.IntPtr)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(_mask);
                shape.ImageSize = _maskSize;
            }

            return shape;
        }

        /// <summary>Drops cached data so it is rebuilt from the current settings.</summary>
        public void Invalidate()
        {
            _falloffBaked = false;
            _maskSource = null;
        }

        private bool EnsureMask()
        {
            if (_image == null)
            {
                return false;
            }

            if (_maskSource == _image && _mask.IsCreated)
            {
                return true;
            }

            Color32[] pixels = ReadGrayscale(_image, MaxImageSize, out int size);
            _scope ??= new NativeScope("Brush " + name);
            if (_mask.IsCreated && _mask.Length != size * size)
            {
                _scope.Free(ref _mask);
            }

            if (!_mask.IsCreated)
            {
                _mask = _scope.AllocateArray<byte>(size * size, Allocator.Persistent, "Brush.ImageMask");
            }

            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 c = pixels[i];
                _mask[i] = (byte)((c.r * 54 + c.g * 183 + c.b * 19) >> 8);
            }

            _maskSize = size;
            _maskSource = _image;
            return true;
        }

        /// <summary>
        /// Reads a texture as a square pixel array of at most <paramref name="maxSize"/> pixels per edge. Non-readable
        /// textures go through a temporary render texture.
        /// </summary>
        public static Color32[] ReadGrayscale(Texture2D texture, int maxSize, out int size)
        {
            size = math.clamp(math.max(texture.width, texture.height), 2, maxSize);
            if (texture.isReadable && texture.width == size && texture.height == size)
            {
                return texture.GetPixels32();
            }

            RenderTexture previous = RenderTexture.active;
            RenderTexture rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var copy = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            try
            {
                Graphics.Blit(texture, rt);
                RenderTexture.active = rt;
                copy.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                copy.Apply();
                return copy.GetPixels32();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                DestroyImmediate(copy);
            }
        }

        private void OnValidate() => Invalidate();

        private void OnDisable()
        {
            if (_mask.IsCreated)
            {
                _scope.Free(ref _mask);
            }

            _scope?.Dispose();
            _scope = null;
            _maskSource = null;
        }
    }
}
