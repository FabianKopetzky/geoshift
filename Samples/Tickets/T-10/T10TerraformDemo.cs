using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>What the T-10 demo camera looks at.</summary>
    public enum T10View
    {
        /// <summary>The whole cliff wall.</summary>
        Overview,

        /// <summary>The extruded ledge.</summary>
        Extrude,

        /// <summary>The undercut overhang with its lip.</summary>
        Undercut,

        /// <summary>The flattened (tilted) plane on a mound.</summary>
        Flatten,

        /// <summary>The levelled platform.</summary>
        Level,
    }

    /// <summary>
    /// T-10 demo: builds the cliff-wall test terrain, then applies the four terraform ops with the parameters the editor
    /// tools would produce: Extrude pulls a ledge out of the wall, Undercut carves an overhang with a lip, Flatten cuts a
    /// tilted plane into a mound, Level raises a platform to 9 m. <see cref="View"/> picks the camera. For the editor
    /// tools open <c>T-10_CliffWall</c> and pick Flatten, Level, Extrude or Undercut in the scene view tool bar.
    /// </summary>
    public sealed class T10TerraformDemo : MonoBehaviour
    {
        /// <summary>Ground height of the test terrain in metres.</summary>
        public const float GroundHeight = 2f;

        /// <summary>Top of the cliff in metres.</summary>
        public const float CliffTop = 30f;

        /// <summary>The cliff face lies at this z (it faces -z).</summary>
        public const float CliffFaceZ = 14f;

        /// <summary>Camera choice.</summary>
        public T10View View = T10View.Overview;

        private NativeScope _scope;
        private TerrainField _field;
        private FieldMeshView _meshView;
        private PaletteBinder _palette;
        private Material _material;
        private string _report = "";

        /// <summary>
        /// Adds the cliff: a block from the ground to <see cref="CliffTop"/>, 88 m wide along x, with its face at
        /// <see cref="CliffFaceZ"/>, built with a Level fill in rock.
        /// </summary>
        public static void BuildCliff(FieldOpRunner runner, TerrainField field, in TileExtent extent)
        {
            var box = new BrushShape { Kind = BrushShapeKind.Box, Center = new float3(0f, GroundHeight, CliffFaceZ + 12f), Rotation = quaternion.identity, Extents = new float3(44f, 20f, 12f) };
            box.SetFalloff(Falloff(0.92f));
            var settings = new FieldOpSettings { MaterialOverride = SyntheticTerrainSource.RockMaterial };
            runner.Apply(field, HeightOp.Create(box, CliffTop, PlaneMode.FillOnly, 1f, field.VoxelSize), extent, settings);
        }

        /// <summary>Applies the four demo edits (ledge, overhang, flattened mound, levelled platform).</summary>
        /// <returns>A short timing report.</returns>
        public static string ApplyEdits(FieldOpRunner runner, TerrainField field, in TileExtent extent)
        {
            float vs = field.VoxelSize;
            var settings = FieldOpSettings.Default;

            // Extrude: a straight ledge (constant falloff, tip 1) out of the wall.
            BrushShape ledge = Brush(new float3(-26f, 16f, CliffFaceZ), 3.5f, Falloff(1f));
            SweptOp extrude = SweptOp.Extrude(new float3(-26f, 16f, CliffFaceZ), new float3(0f, 0f, -1f), 10f, 3.5f, ledge, 1f, 0.5f, vs);
            FieldOpResult e = runner.Apply(field, extrude, extent, FieldOpSettings.AtSurface(field, new float3(-26f, 16f, CliffFaceZ)));

            // Undercut: carve 9 m into the wall with a soft profile and a lip at the top of the opening.
            BrushShape cut = Brush(new float3(-2f, 7f, CliffFaceZ), 5f, Falloff(0f));
            SweptOp undercut = SweptOp.Undercut(new float3(-2f, 7f, CliffFaceZ), new float3(0f, 0f, -1f), 9f, 5f, cut, 0.7f, 0.25f, 0.5f, vs, new float3(0f, 0f, 1f));
            FieldOpResult u = runner.Apply(field, undercut, extent, settings);
            FieldOpSettings grass = FieldOpSettings.AtSurface(field, new float3(30f, GroundHeight, -16f));

            // Flatten: raise a bumpy mound, then flatten it to a plane tilted about 11 degrees.
            var mound = new float3(20f, GroundHeight, -16f);
            float[] soft = Falloff(0f);
            for (int i = 0; i < 10; i++)
            {
                runner.Apply(field, BrushOp.Create(Brush(mound + new float3(i % 3 * 3f - 3f, 0f, i % 2 * 4f - 2f), 9f, soft), BrushOpMode.Raise, 1f, vs), extent, grass);
            }

            var planePoint = new float3(20f, 6f, -16f);
            float3 planeNormal = math.normalize(new float3(0.2f, 1f, 0f));
            FieldOpResult f = default;
            float[] firm = Falloff(0.7f);
            for (float z = -30f; z <= -2f; z += 4f)
            {
                for (float x = 6f; x <= 34f; x += 4f)
                {
                    var c = new float3(x, 0f, z);
                    c -= planeNormal * math.dot(c - planePoint, planeNormal);
                    f = runner.Apply(field, PlaneOp.Create(Brush(c, 6f, firm), planePoint, planeNormal, PlaneMode.Both, 1f, vs), extent, grass);
                }
            }

            // Level: a platform at 9 m on the flat ground.
            FieldOpResult l = default;
            for (float x = 34f; x <= 46f; x += 4f)
            {
                l = runner.Apply(field, HeightOp.Create(Brush(new float3(x, GroundHeight, -8f), 6f, firm), 9f, PlaneMode.Both, 1f, vs), extent, grass);
            }

            return $"Extrude {e.Milliseconds:F1} ms, Undercut {u.Milliseconds:F1} ms, Flatten dab {f.Milliseconds:F1} ms, Level dab {l.Milliseconds:F1} ms";
        }

        private void Start()
        {
            _scope = new NativeScope("T10TerraformDemo");
            _field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 4096, -1, SyntheticTerrainSource.GrassMaterial);
            for (int z = -1; z <= 0; z++)
            {
                for (int x = -1; x <= 0; x++)
                {
                    TileOperations.FillFlat(_field, new int2(x, z), 8, GroundHeight, SyntheticTerrainSource.GrassMaterial);
                }
            }

            using (var runner = new FieldOpRunner(_scope))
            {
                BuildCliff(runner, _field, default);
                _report = ApplyEdits(runner, _field, default);
            }

            _palette = new PaletteBinder();
            _material = new Material(WorldResources.Load().TerrainShader) { name = "LPW Terrain (T-10 demo)" };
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
            switch (View)
            {
                case T10View.Extrude:
                    cam.transform.position = new Vector3(-50f, 22f, -14f);
                    cam.transform.LookAt(new Vector3(-26f, 14f, 8f));
                    break;
                case T10View.Undercut:
                    cam.transform.position = new Vector3(-24f, 6f, -10f);
                    cam.transform.LookAt(new Vector3(-2f, 8f, 16f));
                    break;
                case T10View.Flatten:
                    cam.transform.position = new Vector3(4f, 22f, -44f);
                    cam.transform.LookAt(new Vector3(20f, 5f, -16f));
                    break;
                case T10View.Level:
                    cam.transform.position = new Vector3(22f, 20f, -36f);
                    cam.transform.LookAt(new Vector3(40f, 6f, -8f));
                    break;
                default:
                    cam.transform.position = new Vector3(-6f, 46f, -78f);
                    cam.transform.LookAt(new Vector3(6f, 8f, 4f));
                    break;
            }
        }

        private void Update()
        {
            Camera cam = Camera.main;
            _meshView.Update(cam != null ? (float3)cam.transform.position : float3.zero);
        }

        private static BrushShape Brush(float3 centre, float radius, float[] falloff)
        {
            var shape = new BrushShape { Kind = BrushShapeKind.Sphere, Center = centre, Rotation = quaternion.identity, Extents = radius };
            shape.SetFalloff(falloff);
            return shape;
        }

        /// <summary>Falloff table: 1 up to <paramref name="hardness"/>, then a smooth step down to 0 at the edge.</summary>
        private static float[] Falloff(float hardness)
        {
            var table = new float[BrushShape.FalloffResolution];
            for (int i = 0; i < table.Length; i++)
            {
                float t = i / (float)(table.Length - 1);
                table[i] = hardness >= 1f ? 1f : 1f - math.smoothstep(hardness, 1f, t);
            }

            return table;
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 520, 50), GUI.skin.box);
            GUILayout.Label($"T-10 {View}: {_report}");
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
