using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>What the T-12 demo camera looks at.</summary>
    public enum T12View
    {
        /// <summary>The whole cliff from the low side.</summary>
        Overview,

        /// <summary>Close to the face: ledges, roughness and the talus.</summary>
        Face,

        /// <summary>From the plateau, along the top edge.</summary>
        Plateau,
    }

    /// <summary>
    /// T-12 demo: gentle rolling terrain (about 3°), then one <see cref="CliffOp"/> with default settings along a 4-node
    /// curve of about 105 m, as the Cliff tool commits it. <see cref="View"/> picks the camera. For the editor tool open
    /// <c>T-12_GentleHills</c> and pick <i>Cliff</i> in the scene view tool bar.
    /// </summary>
    public sealed class T12CliffDemo : MonoBehaviour
    {
        /// <summary>Camera choice.</summary>
        public T12View View = T12View.Overview;

        private NativeScope _scope;
        private TerrainField _field;
        private FieldMeshView _meshView;
        private PaletteBinder _palette;
        private Material _material;
        private string _report = "";

        /// <summary>Height of the gentle test terrain at a column (metres).</summary>
        public static float GroundHeight(float2 xz)
        {
            return 6f + 0.03f * xz.x + 2.5f * Noise.Fbm(new float3(xz * 0.012f, 0f), 12u, 3);
        }

        /// <summary>The demo cliff's nodes (on the terrain) for a world centred on the origin.</summary>
        public static float3[] CliffNodes()
        {
            var xz = new[] { new float2(-52f, -14f), new float2(-18f, -6f), new float2(18f, -12f), new float2(52f, -4f) };
            var nodes = new float3[xz.Length];
            for (int i = 0; i < xz.Length; i++)
            {
                nodes[i] = new float3(xz[i].x, GroundHeight(xz[i]), xz[i].y);
            }

            return nodes;
        }

        /// <summary>Fills the square of <paramref name="halfSize"/> metres around the origin with the gentle terrain in grass.</summary>
        public static void BuildTerrain(TerrainField field, int halfSize)
        {
            var min = new int2(-halfSize, -halfSize);
            var size = new int2(2 * halfSize, 2 * halfSize);
            HeightfieldSource heights = HeightfieldSource.CreateFlat(min, size, 6f, SyntheticTerrainSource.GrassMaterial, Allocator.TempJob);
            try
            {
                for (int z = 0; z < size.y; z++)
                {
                    for (int x = 0; x < size.x; x++)
                    {
                        int2 column = min + new int2(x, z);
                        heights.SetHeight(column, GroundHeight((float2)column * field.VoxelSize));
                    }
                }

                FieldGenerator.Generate(field, heights, heights.BrickBounds(field.VoxelSize, field.BrickSize));
            }
            finally
            {
                heights.Dispose();
            }
        }

        /// <summary>Builds the demo cliff with default settings and 20 m height, fitted to the terrain like the tool does.</summary>
        public static string BuildCliff(FieldOpRunner runner, TerrainField field, in TileExtent extent)
        {
            float3[] nodes = CliffNodes();
            var heights = new float[nodes.Length];
            for (int i = 0; i < heights.Length; i++)
            {
                heights[i] = 20f;
            }

            CliffOp op = CliffOp.Create(nodes, heights, CliffShapeSettings.Default, CliffOpMode.Lift, field.VoxelSize);
            op.FitToTerrain(field);
            FieldOpResult r = runner.Apply(field, op, extent, FieldOpSettings.Default);
            return $"cliff {r.Milliseconds:F0} ms, {r.BricksWritten} bricks";
        }

        private void Start()
        {
            _scope = new NativeScope("T12CliffDemo");
            _field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 8192, -1, SyntheticTerrainSource.GrassMaterial);
            BuildTerrain(_field, 96);
            using (var runner = new FieldOpRunner(_scope))
            {
                _report = BuildCliff(runner, _field, default);
            }

            _palette = new PaletteBinder();
            _material = new Material(WorldResources.Load().TerrainShader) { name = "LPW Terrain (T-12 demo)" };
            _meshView = new FieldMeshView(_field, transform, new FieldMeshViewSettings { Material = _material, MaxSectionsPerFrame = 4096 });
            _meshView.MarkAllDirty();
            PlaceCamera();
        }

        private void PlaceCamera()
        {
            Camera cam = Camera.main;
            if (cam == null)
            {
                return;
            }

            cam.farClipPlane = 1000f;
            cam.nearClipPlane = 0.1f;
            switch (View)
            {
                case T12View.Face:
                    cam.transform.position = new Vector3(-30f, 14f, -40f);
                    cam.transform.LookAt(new Vector3(-12f, 14f, -2f));
                    break;
                case T12View.Plateau:
                    cam.transform.position = new Vector3(-45f, 38f, 24f);
                    cam.transform.LookAt(new Vector3(20f, 24f, -4f));
                    break;
                default:
                    cam.transform.position = new Vector3(-40f, 35f, -95f);
                    cam.transform.LookAt(new Vector3(0f, 14f, 0f));
                    break;
            }
        }

        private void Update()
        {
            Camera cam = Camera.main;
            _meshView.Update(cam != null ? (float3)cam.transform.position : float3.zero);
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 520, 50), GUI.skin.box);
            GUILayout.Label($"T-12 {View}: {_report}");
            GUILayout.EndArea();
        }

        private void OnDestroy()
        {
            _meshView?.Dispose();
            _palette?.Dispose();
            if (_material != null)
            {
                Destroy(_material);
            }

            _field?.Dispose();
            _scope?.Dispose();
        }
    }
}
