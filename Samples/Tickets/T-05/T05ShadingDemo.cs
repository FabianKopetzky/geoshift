using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// T-05 demo: one field (a hilly patch with a cave, a sphere and a torus) shown three times side by side with the
    /// terrain shader in Faceted, Smooth and Hybrid style, coloured by the test palette. The buttons switch all three to
    /// one style instantly (a material property, no remesh); "Side by side" restores the comparison.
    /// </summary>
    public sealed class T05ShadingDemo : MonoBehaviour
    {
        private static readonly string[] StyleNames = { "Faceted", "Smooth", "Hybrid" };

        [SerializeField] private float _jitter = 0.8f;
        [SerializeField] private float _spacing = 76f;

        private NativeScope _scope;
        private TerrainField _field;
        private PaletteBinder _palette;
        private readonly FieldMeshView[] _views = new FieldMeshView[3];
        private readonly Material[] _materials = new Material[3];
        private float _hybridAngle = 12f;
        private int _remeshCountAtStart = -1;

        private void Start()
        {
            _scope = new NativeScope("T05Demo");
            SyntheticTerrainSource terrain = SyntheticTerrainSource.Create(5u, 36f, 1, Allocator.Persistent);
            terrain.SolidGround = true;
            terrain.GroundY = -8f;
            terrain.HillAmplitude = 26f;
            terrain.HillWavelength = 45f;
            _field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 4096,
                terrain.GroundBrickY(1f, FieldConstants.BrickSize), SyntheticTerrainSource.RockMaterial);
            try
            {
                FieldGenerator.Generate(_field, terrain, terrain.BrickBounds(1f, _field.BrickSize));
            }
            finally
            {
                terrain.Dispose();
            }

            var sphere = new SphereFieldSource { Center = new float3(-16f, 44f, 0f), Radius = 8f, Material = 4 };
            FieldGenerator.Generate(_field, sphere, sphere.BrickBounds(1f, _field.BrickSize));
            var torus = new TorusFieldSource { Center = new float3(16f, 44f, 0f), MajorRadius = 9f, MinorRadius = 3.5f, Material = 5 };
            FieldGenerator.Generate(_field, torus, torus.BrickBounds(1f, _field.BrickSize));

            _palette = new PaletteBinder();
            WorldResources resources = WorldResources.Load();
            for (int i = 0; i < 3; i++)
            {
                _materials[i] = new Material(resources.TerrainShader) { name = "LPW Terrain " + StyleNames[i] };
                _materials[i].SetFloat("_ShadingStyle", i);
                var root = new GameObject(StyleNames[i]).transform;
                root.SetParent(transform, false);
                root.localPosition = new Vector3((i - 1) * _spacing, 0f, 0f);
                _views[i] = new FieldMeshView(_field, root, new FieldMeshViewSettings
                {
                    Material = _materials[i],
                    Mesh = new MeshSettings { Jitter = _jitter, Seed = 3u },
                    MaxSectionsPerFrame = 256,
                    HideFlags = HideFlags.DontSave,
                });
                _views[i].MarkAllDirty();
            }

            Camera cam = Camera.main;
            if (cam != null)
            {
                cam.transform.SetPositionAndRotation(new Vector3(0f, 62f, -100f), Quaternion.Euler(25f, 0f, 0f));
                cam.farClipPlane = 2000f;
            }
        }

        private void Update()
        {
            Camera cam = Camera.main;
            float3 viewer = cam != null ? (float3)cam.transform.position : float3.zero;
            foreach (FieldMeshView view in _views)
            {
                view.Update(viewer);
            }
        }

        private void SetAll(int style)
        {
            _remeshCountAtStart = (int)_views[0].TotalSectionsMeshed;
            foreach (Material m in _materials)
            {
                m.SetFloat("_ShadingStyle", style);
            }
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 420, 150), GUI.skin.box);
            GUILayout.Label("T-05 terrain shader: Faceted | Smooth | Hybrid (left to right)");
            GUILayout.BeginHorizontal();
            for (int i = 0; i < 3; i++)
            {
                if (GUILayout.Button("All " + StyleNames[i]))
                {
                    SetAll(i);
                }
            }

            if (GUILayout.Button("Side by side"))
            {
                for (int i = 0; i < 3; i++)
                {
                    _materials[i].SetFloat("_ShadingStyle", i);
                }
            }

            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Hybrid angle " + _hybridAngle.ToString("F0") + "°", GUILayout.Width(120));
            float angle = GUILayout.HorizontalSlider(_hybridAngle, 1f, 60f);
            if (!Mathf.Approximately(angle, _hybridAngle))
            {
                _hybridAngle = angle;
                foreach (Material m in _materials)
                {
                    m.SetFloat("_HybridAngle", angle);
                }
            }

            GUILayout.EndHorizontal();
            if (_remeshCountAtStart >= 0)
            {
                GUILayout.Label("Remeshes since the style switch: " + (_views[0].TotalSectionsMeshed - _remeshCountAtStart));
            }

            GUILayout.EndArea();
        }

        private void OnDestroy()
        {
            foreach (FieldMeshView view in _views)
            {
                view?.Dispose();
            }

            foreach (Material m in _materials)
            {
                Destroy(m);
            }

            _palette?.Dispose();
            _field?.Dispose();
            _scope?.Dispose();
        }
    }
}
