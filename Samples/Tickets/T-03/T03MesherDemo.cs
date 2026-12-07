using System.Collections.Generic;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// T-03 demo: builds a field directly (1 m voxels, implicit ground) with a 192 × 192 m noise terrain with caves, a
    /// floating sphere and a floating torus, and meshes it with Surface Nets in 32 m sections. The jitter slider remeshes
    /// everything. Smooth normals only; faceted shading arrives with the terrain shader (T-05).
    /// </summary>
    public sealed class T03MesherDemo : MonoBehaviour
    {
        private const int SectionBricks = 4;

        [SerializeField] private float _jitter = 0.5f;
        [SerializeField] private float _halfExtent = 96f;

        private NativeScope _scope;
        private TerrainField _field;
        private MeshUploader _uploader;
        private MeshBuildResult _result;
        private readonly List<Mesh> _meshes = new List<Mesh>();
        private readonly List<GameObject> _sections = new List<GameObject>();
        private Material _terrainMaterial;
        private Material _shapeMaterial;
        private float _appliedJitter = -1f;
        private string _stats = "";

        private void Start()
        {
            _scope = new NativeScope("T03Demo");
            SyntheticTerrainSource terrain = SyntheticTerrainSource.Create(7u, _halfExtent, 4, Allocator.Persistent);
            terrain.SolidGround = true;
            terrain.GroundY = -8f;
            terrain.HillAmplitude = 42f;
            terrain.HillWavelength = 70f;
            _field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1 << 14,
                terrain.GroundBrickY(1f, FieldConstants.BrickSize), SyntheticTerrainSource.RockMaterial);
            try
            {
                FieldGenerator.Generate(_field, terrain, terrain.BrickBounds(1f, _field.BrickSize));
            }
            finally
            {
                terrain.Dispose();
            }

            var sphere = new SphereFieldSource { Center = new float3(-30f, 75f, -20f), Radius = 11f, Material = 4 };
            FieldGenerator.Generate(_field, sphere, sphere.BrickBounds(1f, _field.BrickSize));
            var torus = new TorusFieldSource { Center = new float3(30f, 75f, -20f), MajorRadius = 12f, MinorRadius = 4.5f, Material = 5 };
            FieldGenerator.Generate(_field, torus, torus.BrickBounds(1f, _field.BrickSize));

            _uploader = new MeshUploader();
            _result = MeshBuildResult.Create(Allocator.Persistent, 4096);
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            _terrainMaterial = new Material(shader) { color = new Color(0.55f, 0.62f, 0.45f) };
            _shapeMaterial = new Material(shader) { color = new Color(0.85f, 0.8f, 0.72f) };

            Camera cam = Camera.main;
            if (cam != null)
            {
                cam.transform.SetPositionAndRotation(new Vector3(0f, 105f, -150f), Quaternion.Euler(26f, 0f, 0f));
                cam.farClipPlane = 2000f;
            }

            Remesh();
        }

        private void Update()
        {
            if (!Mathf.Approximately(_jitter, _appliedJitter))
            {
                Remesh();
            }
        }

        private void Remesh()
        {
            _appliedJitter = _jitter;
            var settings = new MeshSettings { Jitter = _jitter, Seed = 99u };
            IntAabb bounds = _field.DenseBrickBounds;
            int3 sectionMin = CoordMath.FloorDiv(bounds.Min, SectionBricks);
            int3 sectionMax = CoordMath.FloorDiv(bounds.Max, SectionBricks);
            int used = 0;
            long triangles = 0;
            var stopwatch = Stopwatch.StartNew();
            for (int z = sectionMin.z; z <= sectionMax.z; z++)
            {
                for (int y = sectionMin.y; y <= sectionMax.y; y++)
                {
                    for (int x = sectionMin.x; x <= sectionMax.x; x++)
                    {
                        int3 brickMin = new int3(x, y, z) * SectionBricks;
                        SurfaceNetsMesher.Build(_field.Snapshot, brickMin, brickMin + SectionBricks - 1, settings, ref _result);
                        if (_result.IsEmpty)
                        {
                            continue;
                        }

                        triangles += _result.TriangleCount;
                        Mesh mesh = GetSection(used++, y >= 2 ? _shapeMaterial : _terrainMaterial, _result.Origin);
                        _uploader.Upload(_result, mesh);
                    }
                }
            }

            double ms = stopwatch.Elapsed.TotalMilliseconds;
            for (int i = used; i < _sections.Count; i++)
            {
                _sections[i].SetActive(false);
            }

            _stats = $"Bricks: {_field.BrickCount:N0} ({_field.DenseBrickCount:N0} dense), field memory {_field.EstimateMemoryBytes() / 1048576.0:F1} MB\n" +
                     $"Sections: {used}, triangles: {triangles:N0}\nMeshing and upload: {ms:F1} ms";
        }

        private Mesh GetSection(int index, Material material, float3 origin)
        {
            if (index == _sections.Count)
            {
                var go = new GameObject("Section " + index);
                go.transform.SetParent(transform, false);
                var mesh = new Mesh { name = "LPW Section " + index };
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>();
                _sections.Add(go);
                _meshes.Add(mesh);
            }

            GameObject section = _sections[index];
            section.SetActive(true);
            section.transform.localPosition = origin;
            section.GetComponent<MeshRenderer>().sharedMaterial = material;
            return _meshes[index];
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 420, 160), GUI.skin.box);
            GUILayout.Label("T-03 Surface Nets mesher");
            GUILayout.Label(_stats);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Jitter " + _jitter.ToString("F2"), GUILayout.Width(80));
            _jitter = GUILayout.HorizontalSlider(_jitter, 0f, 1f);
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void OnDestroy()
        {
            foreach (Mesh mesh in _meshes)
            {
                Destroy(mesh);
            }

            Destroy(_terrainMaterial);
            Destroy(_shapeMaterial);
            _result.Dispose();
            _field?.Dispose();
            _scope?.Dispose();
        }
    }
}
