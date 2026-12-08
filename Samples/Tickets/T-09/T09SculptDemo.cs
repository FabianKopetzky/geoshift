using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// T-09 demo: field ops through the runtime API. On start, scripted strokes raise a ring wall, lower a trench, stamp a
    /// crater and smooth half of the ring (with volume preservation); then a brush keeps sculpting a moving path, and the
    /// HUD shows how long each dab takes until it is visible. For the editor tools and undo, open
    /// <c>T-09_SculptSandbox</c> and pick <i>Raise / Lower</i> or <i>Smooth</i> in the scene view tool bar.
    /// </summary>
    public sealed class T09SculptDemo : MonoBehaviour
    {
        private const int LiveDabs = 400;

        private NativeScope _scope;
        private TerrainField _field;
        private FieldMeshView _view;
        private FieldOpRunner _runner;
        private PaletteBinder _palette;
        private Material _material;
        private float[] _soft;
        private float[] _crater;
        private int _liveDab;
        private double _lastOpMs;
        private double _lastVisibleMs;
        private double _maxVisibleMs;

        private void Start()
        {
            _scope = new NativeScope("T09SculptDemo");
            _field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 4096, -1, SyntheticTerrainSource.GrassMaterial);
            for (int z = -1; z <= 0; z++)
            {
                for (int x = -1; x <= 0; x++)
                {
                    TileOperations.FillFlat(_field, new int2(x, z), 8, 0.4f, SyntheticTerrainSource.GrassMaterial);
                }
            }

            _runner = new FieldOpRunner(_scope);
            _soft = Falloff(false);
            _crater = Falloff(true);

            // Ring wall, then smooth its eastern half.
            for (int pass = 0; pass < 5; pass++)
            {
                for (int i = 0; i < 48; i++)
                {
                    float a = i * (2f * math.PI / 48f);
                    Dab(new float3(math.cos(a) * 26f, 0.4f, math.sin(a) * 26f), 7f, BrushOpMode.Raise, _soft);
                }
            }

            for (int pass = 0; pass < 3; pass++)
            {
                for (int i = -12; i <= 12; i++)
                {
                    float a = i * (math.PI / 24f);
                    Dab(new float3(math.cos(a) * 26f, 3f, math.sin(a) * 26f), 8f, BrushOpMode.Smooth, _soft);
                }
            }

            // Trench and crater.
            for (int pass = 0; pass < 4; pass++)
            {
                for (float x = -50f; x <= 50f; x += 1.5f)
                {
                    Dab(new float3(x, 0.4f, -44f), 5f, BrushOpMode.Lower, _soft);
                }
            }

            for (int pass = 0; pass < 6; pass++)
            {
                Dab(new float3(40f, 0.4f, 40f), 12f, BrushOpMode.Raise, _crater);
            }

            _palette = new PaletteBinder();
            _material = new Material(WorldResources.Load().TerrainShader) { name = "LPW Terrain (T-09 demo)" };
            _view = new FieldMeshView(_field, transform, new FieldMeshViewSettings { Material = _material, MaxSectionsPerFrame = 64 });
            _view.MarkAllDirty();

            Camera cam = Camera.main;
            if (cam != null)
            {
                cam.transform.position = new Vector3(-20f, 48f, -88f);
                cam.transform.LookAt(new Vector3(6f, 0f, 0f));
                cam.farClipPlane = 1000f;
            }
        }

        private void Update()
        {
            Camera cam = Camera.main;
            float3 viewer = cam != null ? (float3)cam.transform.position : float3.zero;
            if (_liveDab < LiveDabs && _view.PendingCount == 0)
            {
                // A brush wandering inside the ring, raising and lowering in turns.
                float t = _liveDab * 0.05f;
                var centre = new float3(math.sin(t) * 14f, 0f, math.sin(t * 1.7f) * 12f);
                centre.y = Surface(centre.xz);
                BrushOpMode mode = (_liveDab / 100) % 2 == 0 ? BrushOpMode.Raise : BrushOpMode.Lower;
                var sw = Stopwatch.StartNew();
                Dab(centre, 6f, mode, _soft);
                _view.Update(viewer);
                _lastVisibleMs = sw.Elapsed.TotalMilliseconds;
                _maxVisibleMs = math.max(_maxVisibleMs, _lastVisibleMs);
                _liveDab++;
            }
            else
            {
                _view.Update(viewer);
            }
        }

        private float Surface(float2 xz)
        {
            return TileOperations.TrySurfaceHeight(_field, (int2)math.round(xz), 40f, 60, out float h) ? h : 0f;
        }

        private void Dab(float3 centre, float radius, BrushOpMode mode, float[] falloff)
        {
            var shape = new BrushShape
            {
                Kind = BrushShapeKind.Sphere,
                Center = centre,
                Rotation = quaternion.identity,
                Extents = radius,
            };
            shape.SetFalloff(falloff);
            FieldOpResult r = _runner.Apply(_field, BrushOp.Create(shape, mode, 1f, _field.VoxelSize));
            _lastOpMs = r.Milliseconds;
        }

        private static float[] Falloff(bool crater)
        {
            var table = new float[BrushShape.FalloffResolution];
            for (int i = 0; i < table.Length; i++)
            {
                float t = i / (float)(table.Length - 1);
                table[i] = crater ? math.lerp(-0.8f, 0.7f, math.smoothstep(0.2f, 0.7f, t)) * (1f - math.smoothstep(0.75f, 1f, t)) : 1f - math.smoothstep(0f, 1f, t);
            }

            return table;
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 460, 70), GUI.skin.box);
            GUILayout.Label($"T-09 field ops: last dab {_lastOpMs:F2} ms, visible after {_lastVisibleMs:F1} ms (max {_maxVisibleMs:F1} ms)");
            GUILayout.Label($"Live dabs {_liveDab}/{LiveDabs}. Ring raised and half smoothed, trench lowered, crater stamped.");
            GUILayout.EndArea();
        }

        private void OnDestroy()
        {
            _view?.Dispose();
            _palette?.Dispose();
            if (_material != null)
            {
                Destroy(_material);
            }

            _runner?.Dispose();
            _field?.Dispose();
            _scope?.Dispose();
        }
    }
}
