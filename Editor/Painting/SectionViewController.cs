using System;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Editor.Painting
{
    /// <summary>Cutaway shape of the <see cref="SectionViewController"/>.</summary>
    public enum SectionMode
    {
        /// <summary>No cutaway.</summary>
        Off = 0,

        /// <summary>Everything on the normal side of a plane is removed.</summary>
        Plane = 1,

        /// <summary>Everything outside a box is removed (a section box).</summary>
        Box = 2,
    }

    /// <summary>
    /// Editor cutaway and x-ray view (T-15, MP-20, MP-21). Holds a section plane or box and sets the global shader state
    /// the terrain shader reads: keyword <see cref="ClipKeyword"/>, <c>_LPW_ClipPlane</c>, <c>_LPW_ClipBox</c> and
    /// <c>_LPW_ClipParams</c>. X-ray swaps the terrain material for an editor-only dithered variant. Nothing is remeshed.
    /// Both are switched off in Play mode; the keyword's variants are stripped from builds (<see cref="ClipVariantStripper"/>).
    /// </summary>
    public sealed class SectionViewController : ScriptableSingleton<SectionViewController>
    {
        /// <summary>Shader keyword of the clip code path (editor only).</summary>
        public const string ClipKeyword = "LPW_EDITOR_CLIP";

        /// <summary>Name of the x-ray shader.</summary>
        public const string XRayShaderName = "Hidden/LowPolyWorldbuilder/TerrainXRay";

        /// <summary>Default box size in metres.</summary>
        public static readonly Vector3 DefaultBoxSize = new Vector3(40f, 24f, 40f);

        private static readonly int ClipPlaneId = Shader.PropertyToID("_LPW_ClipPlane");
        private static readonly int ClipBoxId = Shader.PropertyToID("_LPW_ClipBox");
        private static readonly int ClipParamsId = Shader.PropertyToID("_LPW_ClipParams");

        [SerializeField] private SectionMode _mode;
        [SerializeField] private bool _flipped;
        [SerializeField] private Vector3 _planePosition;
        [SerializeField] private Quaternion _planeRotation = Quaternion.identity;
        [SerializeField] private Vector3 _boxCenter;
        [SerializeField] private Vector3 _boxSize = DefaultBoxSize;
        [SerializeField] private float _boxYaw;
        [SerializeField] private bool _xray;
        [SerializeField] private bool _xraySwitchedFilter;

        [NonSerialized] private Material _xrayMaterial;
        [NonSerialized] private AuthoringContext _xrayContext;
        [NonSerialized] private int _version = 1;
        [NonSerialized] private int _appliedVersion;
        [NonSerialized] private bool _appliedPlaying;
        [NonSerialized] private bool _subscribed;

        /// <summary>Raised after any setting changed.</summary>
        public event Action Changed;

        /// <summary>The cutaway shape.</summary>
        public SectionMode Mode
        {
            get => _mode;
            set => Set(ref _mode, value);
        }

        /// <summary>True if the removed side is flipped (plane: the back side; box: the inside).</summary>
        public bool Flipped
        {
            get => _flipped;
            set => Set(ref _flipped, value);
        }

        /// <summary>A point on the section plane (metres).</summary>
        public Vector3 PlanePosition
        {
            get => _planePosition;
            set => Set(ref _planePosition, value);
        }

        /// <summary>Plane orientation; its up axis is the plane normal (the removed side).</summary>
        public Quaternion PlaneRotation
        {
            get => _planeRotation;
            set => Set(ref _planeRotation, value.normalized);
        }

        /// <summary>Plane normal: terrain on this side is removed (unless flipped).</summary>
        public Vector3 PlaneNormal => _planeRotation * Vector3.up;

        /// <summary>Box centre (metres).</summary>
        public Vector3 BoxCenter
        {
            get => _boxCenter;
            set => Set(ref _boxCenter, value);
        }

        /// <summary>Box size (metres, full edge lengths).</summary>
        public Vector3 BoxSize
        {
            get => _boxSize;
            set => Set(ref _boxSize, Vector3.Max(value, Vector3.one));
        }

        /// <summary>Box rotation around the world up axis, in degrees.</summary>
        public float BoxYaw
        {
            get => _boxYaw;
            set => Set(ref _boxYaw, Mathf.Repeat(value, 360f));
        }

        /// <summary>Box rotation.</summary>
        public Quaternion BoxRotation => Quaternion.Euler(0f, _boxYaw, 0f);

        /// <summary>
        /// X-ray view: the terrain is drawn dithered and semi-transparent with back faces, so interiors show through.
        /// Turning it on also switches the paint surface filter from camera-facing to all surfaces (MP-21).
        /// </summary>
        public bool XRay
        {
            get => _xray;
            set
            {
                if (_xray == value)
                {
                    return;
                }

                PaintSettings paint = BrushSession.instance.Paint;
                if (value && paint.Filter == SurfaceFilter.CameraFacing)
                {
                    paint.Filter = SurfaceFilter.AllSurfaces;
                    _xraySwitchedFilter = true;
                }
                else if (!value && _xraySwitchedFilter)
                {
                    if (paint.Filter == SurfaceFilter.AllSurfaces)
                    {
                        paint.Filter = SurfaceFilter.CameraFacing;
                    }

                    _xraySwitchedFilter = false;
                }

                Set(ref _xray, value);
                BrushSession.instance.NotifyChanged();
            }
        }

        /// <summary>The editor-only x-ray material (created on first use).</summary>
        public Material XRayMaterial
        {
            get
            {
                if (_xrayMaterial == null)
                {
                    Shader shader = Shader.Find(XRayShaderName);
                    _xrayMaterial = shader != null ? new Material(shader) { name = "LPW Terrain X-Ray", hideFlags = HideFlags.HideAndDontSave } : null;
                }

                return _xrayMaterial;
            }
        }

        /// <summary>True when the cutaway is drawn (on, and not in Play mode).</summary>
        public bool ClipActive => _mode != SectionMode.Off && !EditorApplication.isPlayingOrWillChangePlaymode;

        /// <summary>Box world-to-unit-box matrix (the box is [-1, 1]³ in that space).</summary>
        public Matrix4x4 BoxWorldToUnit => Matrix4x4.TRS(_boxCenter, BoxRotation, Vector3.Max(_boxSize * 0.5f, Vector3.one * 0.01f)).inverse;

        /// <summary>Plane as (normal, offset): <c>dot(normal, p) + offset &gt; 0</c> is removed.</summary>
        public Vector4 PlaneEquation
        {
            get
            {
                Vector3 n = PlaneNormal;
                return new Vector4(n.x, n.y, n.z, -Vector3.Dot(n, _planePosition));
            }
        }

        /// <summary>Centres the box (and the plane) on a point, with a size.</summary>
        public void FrameBox(Vector3 center, Vector3 size)
        {
            _boxCenter = center;
            _boxSize = Vector3.Max(size, Vector3.one);
            _planePosition = center;
            MarkChanged();
        }

        /// <summary>Swaps the removed side.</summary>
        public void Flip() => Flipped = !Flipped;

        /// <summary>
        /// Sets the global clip state the terrain shaders read. <paramref name="mode"/> Off disables the keyword.
        /// Stateless: tests call it directly.
        /// </summary>
        public static void SetClipGlobals(SectionMode mode, bool flipped, Vector4 plane, Matrix4x4 worldToBox)
        {
            var keyword = GlobalKeyword.Create(ClipKeyword);
            if (mode == SectionMode.Off)
            {
                Shader.SetKeyword(keyword, false);
                Shader.SetGlobalVector(ClipParamsId, Vector4.zero);
                return;
            }

            Shader.SetGlobalVector(ClipPlaneId, plane);
            Shader.SetGlobalMatrix(ClipBoxId, worldToBox);
            Shader.SetGlobalVector(ClipParamsId, new Vector4((float)mode, flipped ? 1f : 0f, 0f, 0f));
            Shader.SetKeyword(keyword, true);
        }

        /// <summary>Applies the current state now (normally done every editor update when something changed).</summary>
        public void Apply()
        {
            bool playing = EditorApplication.isPlayingOrWillChangePlaymode;
            SetClipGlobals(playing ? SectionMode.Off : _mode, _flipped, PlaneEquation, BoxWorldToUnit);
            ApplyXRay(playing);
            _appliedVersion = _version;
            _appliedPlaying = playing;
            SceneView.RepaintAll();
        }

        private void ApplyXRay(bool playing)
        {
            AuthoringContext context = WorldTool.FindContext();
            bool wanted = _xray && !playing;
            if (_xrayContext != null && _xrayContext != context)
            {
                ClearOverride(_xrayContext);
                _xrayContext = null;
            }

            if (context == null)
            {
                return;
            }

            if (wanted && XRayMaterial != null)
            {
                context.MaterialOverride = XRayMaterial;
                _xrayContext = context;
            }
            else if (_xrayContext == context)
            {
                ClearOverride(context);
                _xrayContext = null;
            }
        }

        private static void ClearOverride(AuthoringContext context)
        {
            try
            {
                context.MaterialOverride = null;
            }
            catch (Exception)
            {
                // The context was disposed (world closed); nothing to restore.
            }
        }

        private void Tick()
        {
            bool playing = EditorApplication.isPlayingOrWillChangePlaymode;
            if (_appliedVersion != _version || _appliedPlaying != playing)
            {
                Apply();
                return;
            }

            // A world opened after the x-ray was switched on gets the override too.
            if (_xray && !playing && WorldTool.FindContext() != _xrayContext)
            {
                ApplyXRay(false);
            }
        }

        private void DrawOutline(SceneView view)
        {
            if (!ClipActive || Event.current.type != EventType.Repaint)
            {
                return;
            }

            Color old = Handles.color;
            Handles.color = new Color(1f, 0.6f, 0.1f, 0.9f);
            if (_mode == SectionMode.Box)
            {
                using (new Handles.DrawingScope(Handles.color, Matrix4x4.TRS(_boxCenter, BoxRotation, Vector3.one)))
                {
                    Handles.DrawWireCube(Vector3.zero, _boxSize);
                }
            }
            else
            {
                Vector3 n = PlaneNormal;
                Vector3 u = _planeRotation * Vector3.right * 30f;
                Vector3 v = _planeRotation * Vector3.forward * 30f;
                Vector3 p = _planePosition;
                Handles.DrawPolyLine(p - u - v, p + u - v, p + u + v, p - u + v, p - u - v);
                Handles.DrawLine(p, p + n * (_flipped ? -6f : 6f));
            }

            Handles.color = old;
        }

        private void Set<T>(ref T field, T value)
        {
            if (Equals(field, value))
            {
                return;
            }

            field = value;
            MarkChanged();
        }

        private void MarkChanged()
        {
            _version++;
            Changed?.Invoke();
            SceneView.RepaintAll();
        }

        private void OnEnable()
        {
            if (_subscribed)
            {
                return;
            }

            _subscribed = true;
            EditorApplication.update += Tick;
            SceneView.duringSceneGui += DrawOutline;
            _appliedVersion = 0;
        }

        private void OnDisable()
        {
            EditorApplication.update -= Tick;
            SceneView.duringSceneGui -= DrawOutline;
            _subscribed = false;
            if (_xrayMaterial != null)
            {
                DestroyImmediate(_xrayMaterial);
            }
        }

        /// <summary>Creates the editor view state after every domain reload, so the cutaway and x-ray persist.</summary>
        [InitializeOnLoadMethod]
        private static void Bootstrap()
        {
            EditorApplication.delayCall += () =>
            {
                instance.MarkChanged();
                _ = EditorLayerRegistry.instance;
            };
        }
    }
}
