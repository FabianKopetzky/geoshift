using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// T-04 demo: a <see cref="FieldMeshView"/> renders a 256 × 256 m terrain (1 m voxels). Every frame a sphere moving
    /// on a circle is subtracted from the field; only the sections around it remesh (counter on screen). Stopping
    /// play mode disposes the view, which releases every pooled object and all native memory.
    /// </summary>
    public sealed class T04RemeshDemo : MonoBehaviour
    {
        [SerializeField] private float _carveRadius = 5f;
        [SerializeField] private float _pathRadius = 60f;
        [SerializeField] private float _speed = 0.35f;
        [SerializeField] private int _sectionBricks = 4;

        private NativeScope _scope;
        private TerrainField _field;
        private FieldMeshView _view;
        private Material _material;
        private float _angle;
        private float _frameMs;
        private int _maxRemeshed;
        private Transform _marker;

        private void Start()
        {
            _scope = new NativeScope("T04Demo");
            SyntheticTerrainSource terrain = SyntheticTerrainSource.Create(11u, 128f, 0, Allocator.Persistent);
            terrain.SolidGround = true;
            terrain.GroundY = -8f;
            terrain.HillAmplitude = 30f;
            terrain.HillWavelength = 110f;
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

            _material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.55f, 0.62f, 0.45f) };
            _view = new FieldMeshView(_field, transform, new FieldMeshViewSettings
            {
                SectionBricks = _sectionBricks,
                Material = _material,
                MaxSectionsPerFrame = 64,
                HideFlags = HideFlags.DontSave,
            });
            _view.MarkAllDirty();

            var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(marker.GetComponent<Collider>());
            marker.GetComponent<Renderer>().sharedMaterial = new Material(_material) { color = new Color(0.9f, 0.4f, 0.3f, 1f) };
            marker.transform.localScale = Vector3.one * 1.5f;
            _marker = marker.transform;

            Camera cam = Camera.main;
            if (cam != null)
            {
                cam.transform.SetPositionAndRotation(new Vector3(0f, 120f, -150f), Quaternion.Euler(38f, 0f, 0f));
                cam.farClipPlane = 2000f;
            }
        }

        private void Update()
        {
            _frameMs = Mathf.Lerp(_frameMs, Time.unscaledDeltaTime * 1000f, 0.1f);
            _angle += _speed * Time.deltaTime;
            var center = new float3(math.cos(_angle) * _pathRadius, 0f, math.sin(_angle) * _pathRadius);
            center.y = SurfaceHeight(center.xz);
            Carve(center, _carveRadius);
            _marker.position = center;

            Camera cam = Camera.main;
            _view.Update(cam != null ? (float3)cam.transform.position : float3.zero);
            if (Time.frameCount > 10)
            {
                _maxRemeshed = math.max(_maxRemeshed, _view.SectionsMeshedLastUpdate);
            }
        }

        /// <summary>Highest solid voxel in the column (searched from above), so the sphere follows the terrain and its trench.</summary>
        private float SurfaceHeight(float2 xz)
        {
            var sampler = new FieldSampler(_field.Snapshot);
            var column = (int2)math.floor(xz);
            for (int y = 80; y > -8; y--)
            {
                if (sampler.GetVoxel(new int3(column.x, y, column.y)).IsSolid)
                {
                    return y;
                }
            }

            return 0f;
        }

        private void Carve(float3 center, float radius)
        {
            int3 min = (int3)math.floor(center - radius - 2f);
            int3 max = (int3)math.ceil(center + radius + 2f);
            for (int z = min.z; z <= max.z; z++)
            {
                for (int y = min.y; y <= max.y; y++)
                {
                    for (int x = min.x; x <= max.x; x++)
                    {
                        var p = new int3(x, y, z);
                        Voxel old = _field.GetVoxel(p);
                        float carved = radius - math.distance((float3)p, center);
                        if (carved > old.DistanceVoxels)
                        {
                            _field.SetVoxel(p, Voxel.FromDistance(carved, old.MatA));
                        }
                    }
                }
            }

            _field.CommitEdits();
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 360, 140), GUI.skin.box);
            GUILayout.Label("T-04 incremental remeshing");
            GUILayout.Label($"Sections remeshed this frame: {_view.SectionsMeshedLastUpdate} (max {_maxRemeshed})");
            GUILayout.Label($"Visible sections: {_view.ActiveSectionCount}, triangles: {_view.TriangleCount:N0}");
            GUILayout.Label($"Total remeshes: {_view.TotalSectionsMeshed:N0}, pending: {_view.PendingCount}");
            GUILayout.Label($"Frame: {_frameMs:F1} ms ({1000f / math.max(_frameMs, 0.01f):F0} FPS)");
            GUILayout.EndArea();
        }

        private void OnDestroy()
        {
            _view?.Dispose();
            _field?.Dispose();
            _scope?.AssertNoLeaks();
            _scope?.Dispose();
            Destroy(_material);
        }
    }
}
