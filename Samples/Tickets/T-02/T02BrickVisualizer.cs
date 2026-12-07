using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// T-02 demo: generates a 512 × 512 m piece of the synthetic benchmark terrain into a sparse field and shows its
    /// bricks: dense (surface) bricks in green, uniform solid bricks in brown, absent (air) bricks not at all.
    /// Switch the brick size to see how memory and brick counts change. Meshing arrives in T-03.
    /// </summary>
    public sealed class T02BrickVisualizer : MonoBehaviour
    {
        [SerializeField] private float _voxelSize = 2f;
        [SerializeField] private float _halfExtent = 256f;
        [SerializeField] private int _caves = 12;
        [SerializeField] private bool _showUniform = true;

        private readonly List<Matrix4x4> _dense = new List<Matrix4x4>();
        private readonly List<Matrix4x4> _uniform = new List<Matrix4x4>();
        private readonly Matrix4x4[] _batch = new Matrix4x4[1023];
        private Mesh _cube;
        private Material _denseMaterial;
        private Material _uniformMaterial;
        private int _brickShift = FieldConstants.BrickShift;
        private string _stats = "";

        private void Start()
        {
            var primitive = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _cube = primitive.GetComponent<MeshFilter>().sharedMesh;
            Destroy(primitive);
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            _denseMaterial = new Material(shader) { color = new Color(0.35f, 0.8f, 0.35f), enableInstancing = true };
            _uniformMaterial = new Material(shader) { color = new Color(0.45f, 0.32f, 0.2f), enableInstancing = true };

            Camera cam = Camera.main;
            if (cam != null)
            {
                cam.transform.SetPositionAndRotation(new Vector3(-_halfExtent * 1.3f, _halfExtent * 0.9f, -_halfExtent * 1.3f),
                    Quaternion.Euler(28f, 45f, 0f));
                cam.farClipPlane = 5000f;
            }

            Generate();
        }

        private void Generate()
        {
            _dense.Clear();
            _uniform.Clear();
            using (var scope = new NativeScope("T-02 Demo"))
            {
                var field = new TerrainField(scope, _voxelSize, _brickShift);
                SyntheticTerrainSource source = SyntheticTerrainSource.Create(20261207u, _halfExtent, _caves, Allocator.Persistent);
                try
                {
                    FieldGenerationStats stats = FieldGenerator.Generate(field, source, source.BrickBounds(_voxelSize, field.BrickSize));
                    float brickWorld = field.BrickSize * _voxelSize;
                    var coords = new NativeList<int3>(field.BrickCount, Allocator.Temp);
                    field.GetBrickCoords(coords);
                    foreach (int3 c in coords)
                    {
                        Vector3 center = (Vector3)(float3)(((float3)c + 0.5f) * brickWorld);
                        BrickState state = field.GetBrickState(c);
                        float scale = brickWorld * (state == BrickState.Dense ? 0.8f : 0.5f);
                        (state == BrickState.Dense ? _dense : _uniform).Add(Matrix4x4.TRS(center, Quaternion.identity, Vector3.one * scale));
                    }

                    coords.Dispose();
                    long bytes = field.EstimateMemoryBytes();
                    _stats = $"Brick size {field.BrickSize}³ ({brickWorld:F0} m)\n" +
                             $"Dense bricks: {field.DenseBrickCount:N0}\nUniform bricks: {field.UniformBrickCount:N0}\n" +
                             $"Memory: {bytes / 1048576.0:F1} MB ({bytes / (4.0 * _halfExtent * _halfExtent / 1e6) / 1048576.0:F1} MB per km²)\n" +
                             $"Generated in {stats.Milliseconds:F0} ms (Burst jobs)";
                }
                finally
                {
                    source.Dispose();
                    field.Dispose();
                }
            }
        }

        private void Update()
        {
            Draw(_dense, _denseMaterial);
            if (_showUniform)
            {
                Draw(_uniform, _uniformMaterial);
            }
        }

        private void Draw(List<Matrix4x4> matrices, Material material)
        {
            for (int start = 0; start < matrices.Count; start += _batch.Length)
            {
                int n = Mathf.Min(_batch.Length, matrices.Count - start);
                matrices.CopyTo(start, _batch, 0, n);
                Graphics.RenderMeshInstanced(new RenderParams(material), _cube, 0, _batch, n);
            }
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 320, 230), GUI.skin.box);
            GUILayout.Label("T-02 Sparse terrain field");
            GUILayout.Label(_stats);
            GUILayout.BeginHorizontal();
            foreach (int shift in new[] { 3, 4, 5 })
            {
                if (GUILayout.Toggle(_brickShift == shift, (1 << shift) + "³", GUI.skin.button) && _brickShift != shift)
                {
                    _brickShift = shift;
                    Generate();
                }
            }

            GUILayout.EndHorizontal();
            _showUniform = GUILayout.Toggle(_showUniform, "Show uniform solid bricks");
            GUILayout.EndArea();
        }

        private void OnDestroy()
        {
            Destroy(_denseMaterial);
            Destroy(_uniformMaterial);
        }
    }
}
