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
    /// <summary>What the T-11 demo camera looks at.</summary>
    public enum T11View
    {
        /// <summary>The mountain from outside, with both tunnel portals and the entrance.</summary>
        Outside,

        /// <summary>Inside the tunnel, looking along its floor.</summary>
        Tunnel,

        /// <summary>Inside the chamber.</summary>
        Chamber,
    }

    /// <summary>
    /// T-11 demo: builds the test mountain (34 m high, 128 m wide), then carves with the cave ops the tool commits: a
    /// 124 m tunnel through it with noise, wobble and a flat floor (<see cref="CapsuleSweepOp"/>), a chamber on the way
    /// (<see cref="EllipsoidOp"/>), and an entrance from the south face into the chamber. <see cref="View"/> picks the
    /// camera. For the editor tool open <c>T-11_CaveMountain</c> and pick <i>Cave</i> in the scene view tool bar.
    /// </summary>
    public sealed class T11CaveDemo : MonoBehaviour
    {
        /// <summary>Ground height around the mountain in metres.</summary>
        public const float GroundHeight = 2f;

        /// <summary>Camera choice.</summary>
        public T11View View = T11View.Outside;

        private NativeScope _scope;
        private TerrainField _field;
        private FieldMeshView _meshView;
        private PaletteBinder _palette;
        private Material _material;
        private string _report = "";

        /// <summary>Height of the test mountain at a column (metres).</summary>
        public static float MountainHeight(float2 xz)
        {
            float r = math.length(xz);
            float ridges = 1.5f * Noise.Fbm(new float3(xz * 0.05f, 0f), 11u, 3);
            return math.max(GroundHeight, 34f - 0.55f * r + ridges);
        }

        /// <summary>Fills the 128 m square around the origin with the test mountain in rock.</summary>
        public static void BuildMountain(TerrainField field)
        {
            var min = new int2(-64, -64);
            var size = new int2(128, 128);
            HeightfieldSource heights = HeightfieldSource.CreateFlat(min, size, GroundHeight, SyntheticTerrainSource.RockMaterial, Allocator.TempJob);
            try
            {
                for (int z = 0; z < size.y; z++)
                {
                    for (int x = 0; x < size.x; x++)
                    {
                        int2 column = min + new int2(x, z);
                        heights.SetHeight(column, MountainHeight((float2)column * field.VoxelSize));
                    }
                }

                FieldGenerator.Generate(field, heights, heights.BrickBounds(field.VoxelSize, field.BrickSize));
            }
            finally
            {
                heights.Dispose();
            }
        }

        /// <summary>Carves the demo tunnel, chamber and entrance.</summary>
        /// <returns>A short timing report.</returns>
        public static string CarveCaves(FieldOpRunner runner, TerrainField field, in TileExtent extent)
        {
            float vs = field.VoxelSize;
            var shape = new CaveShapeSettings { RadiusNoise = 0.2f, Wobble = 0.8f, NoiseScale = 10f, Floor = 0.4f, Seed = 5u, Blend = 0.5f };
            float3[] nodes = { new float3(-62f, 4f, -6f), new float3(-18f, 7f, -2f), new float3(4f, 8f, 3f), new float3(30f, 6f, 0f), new float3(62f, 4f, -4f) };
            float[] radii = { 3.5f, 3.2f, 3.5f, 3.2f, 3.5f };
            FieldOpResult tunnel = runner.Apply(field, CapsuleSweepOp.Create(nodes, radii, shape, CaveOpMode.Subtract, vs), extent, FieldOpSettings.Default);

            var chamberShape = shape;
            chamberShape.Floor = 0.45f;
            FieldOpResult chamber = runner.Apply(field, EllipsoidOp.Create(new float3(4f, 10f, 3f), new float3(9f, 6f, 8f), quaternion.identity, chamberShape,
                CaveOpMode.Subtract, vs), extent, FieldOpSettings.Default);

            // Entrance: from the south face, inward and slightly down into the chamber.
            var face = new float3(4f, 10f, -40f);
            face.y = math.max(MountainHeight(face.xz) - 6f, 8f);
            var profile = new BrushShape { Kind = BrushShapeKind.Sphere, Center = face, Rotation = quaternion.identity, Extents = 3f };
            profile.SetConstantFalloff(1f);
            float3 inward = math.normalize(new float3(0f, -0.1f, 1f));
            FieldOpResult entrance = runner.Apply(field, SweptOp.Create(face - inward * 8f, face + inward * 36f, 3f, profile, 0.8f, SweptOpMode.Subtract, 0.5f, vs),
                extent, FieldOpSettings.Default);
            return $"tunnel {tunnel.Milliseconds:F0} ms, chamber {chamber.Milliseconds:F0} ms, entrance {entrance.Milliseconds:F0} ms";
        }

        private void Start()
        {
            _scope = new NativeScope("T11CaveDemo");
            _field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 8192, -1, SyntheticTerrainSource.RockMaterial);
            BuildMountain(_field);
            using (var runner = new FieldOpRunner(_scope))
            {
                _report = CarveCaves(runner, _field, default);
            }

            _palette = new PaletteBinder();
            _material = new Material(WorldResources.Load().TerrainShader) { name = "LPW Terrain (T-11 demo)" };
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
                case T11View.Tunnel:
                    cam.fieldOfView = 70f;
                    cam.transform.position = new Vector3(-30f, 6.5f, -4.5f);
                    cam.transform.LookAt(new Vector3(-12f, 6.5f, -1f));
                    break;
                case T11View.Chamber:
                    cam.fieldOfView = 80f;
                    cam.transform.position = new Vector3(-3f, 9f, -1f);
                    cam.transform.LookAt(new Vector3(9f, 8f, 6f));
                    break;
                default:
                    cam.transform.position = new Vector3(-70f, 28f, -78f);
                    cam.transform.LookAt(new Vector3(0f, 8f, 0f));
                    break;
            }

            if (View != T11View.Outside)
            {
                // A light that travels with the camera, so the cave interior is visible.
                var lamp = new GameObject("Cave Lamp").AddComponent<Light>();
                lamp.type = LightType.Point;
                lamp.range = 40f;
                lamp.intensity = 3f;
                lamp.transform.SetParent(cam.transform, false);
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
            GUILayout.Label($"T-11 {View}: {_report}");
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
