#if UNITY_EDITOR
using System.Collections;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// Rocky shading style render check: rolling ground, a boulder and a cliff ridge, rendered Faceted and Rocky.
    /// Captures go to <c>Logs/LPW/Screens/Rocky_*.png</c>.
    /// </summary>
    public class RockyRenderTests
    {
        private const int Width = 960;
        private const int Height = 540;

        // Earlier PlayMode tests leave their demo scene loaded: render only this test's objects.
        private const int Layer = 31;

        private NativeScope _scope;
        private TerrainField _field;
        private PaletteBinder _binder;
        private MaterialPalette _palette;
        private Material _material;
        private GameObject _root;
        private Camera _camera;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("RockyRenderTests");
            _field = new TerrainField(_scope, 1f);
            for (int z = -40; z < 40; z++)
            {
                for (int x = -48; x < 48; x++)
                {
                    float hills = 3f + 2.5f * math.sin(x * 0.11f) * math.cos(z * 0.09f) + 1.5f * math.sin((x + z) * 0.05f);
                    for (int y = -4; y < 30; y++)
                    {
                        float ground = y - hills;
                        float boulder = math.length(new float3(x + 14f, y - 6f, z - 2f) * new float3(1f, 1.2f, 1f)) - 9f;
                        float3 q = math.abs(new float3(x - 22f, y - 6f, z - 6f)) - new float3(7f, 12f, 18f);
                        float ridge = math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f) - 2f;
                        float rock = math.min(boulder, ridge);
                        Voxel v = rock < ground
                            ? new Voxel(Voxel.Quantize(rock), 2, 2, 0, 0)
                            : new Voxel(Voxel.Quantize(ground), 1, 1, 0, 0);
                        _field.SetVoxel(new int3(x, y, z), v);
                    }
                }
            }

            _field.CommitEdits();
            _palette = MaterialPalette.CreateDefault();
            _binder = new PaletteBinder(_palette);
            _material = new Material(WorldResources.Load().TerrainShader);
            _root = new GameObject("Rocky Render Test");

            var light = new GameObject("Light", typeof(Light));
            light.transform.SetParent(_root.transform);
            light.transform.rotation = Quaternion.Euler(40f, -35f, 0f);
            Light l = light.GetComponent<Light>();
            l.type = LightType.Directional;
            l.cullingMask = 1 << Layer;
            l.shadows = LightShadows.Soft;

            var cameraObject = new GameObject("Camera", typeof(Camera));
            cameraObject.transform.SetParent(_root.transform);
            _camera = cameraObject.GetComponent<Camera>();
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0.55f, 0.7f, 0.85f);
            _camera.fieldOfView = 50f;
            _camera.cullingMask = 1 << Layer;
            _camera.transform.SetPositionAndRotation(new Vector3(-4f, 24f, -44f), Quaternion.Euler(24f, 0f, 0f));
        }

        [TearDown]
        public void TearDown()
        {
            _field.Dispose();
            _binder.Dispose();
            Object.Destroy(_root);
            Object.Destroy(_material);
            Object.Destroy(_palette);
            _scope.AssertNoLeaks();
            _scope.Dispose();
        }

        private IEnumerator Render(ShadingStyle style, MeshSettings mesh, string name, Color32[][] output, int slot)
        {
            _material.SetFloat("_ShadingStyle", (float)style);
            var parent = new GameObject(name);
            parent.transform.SetParent(_root.transform);
            var view = new FieldMeshView(_field, parent.transform, new FieldMeshViewSettings
            {
                Material = _material,
                Mesh = mesh,
                MaxSectionsPerFrame = 256,
                HideFlags = HideFlags.DontSave,
                Layer = Layer,
            });
            try
            {
                view.MarkAllDirty();
                for (int i = 0; i < 20 && view.PendingCount > 0 || i < 2; i++)
                {
                    view.Update(float3.zero);
                    yield return null;
                }

                Assert.That(view.PendingCount, Is.EqualTo(0));
                output[slot] = Capture(name);
            }
            finally
            {
                view.Dispose();
                Object.Destroy(parent);
            }
        }

        private Color32[] Capture(string name)
        {
            var rt = new RenderTexture(Width, Height, 24) { antiAliasing = 4 };
            RenderTexture previous = RenderTexture.active;
            try
            {
                _camera.targetTexture = rt;
                _camera.Render();
                RenderTexture.active = rt;
                var texture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                texture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                texture.Apply();
                string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "LPW", "Screens"));
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, name + ".png"), texture.EncodeToPNG());
                Color32[] pixels = texture.GetPixels32();
                Object.Destroy(texture);
                return pixels;
            }
            finally
            {
                _camera.targetTexture = null;
                RenderTexture.active = previous;
                rt.Release();
                Object.Destroy(rt);
            }
        }

        [UnityTest]
        public IEnumerator RockyChangesTheSurfaceAgainstFaceted()
        {
            var images = new Color32[2][];
            var plain = new MeshSettings { Jitter = 0.5f, Seed = 11u };
            MeshSettings rocky = plain;
            rocky.Jitter = 0f; // as WorldAsset.CreateMeshSettings in the Rocky style
            rocky.Rock = new RockFacets { CellVoxels = 8f, Relief = 0.5f, Detail = 0.3f, Bevel = 0.35f, Seed = 12u };
            yield return Render(ShadingStyle.Faceted, plain, "Rocky_Faceted", images, 0);
            yield return Render(ShadingStyle.Rocky, rocky, "Rocky_Rocky", images, 1);

            int changed = 0;
            for (int i = 0; i < images[0].Length; i++)
            {
                Color32 a = images[0][i];
                Color32 b = images[1][i];
                changed += math.abs(a.r - b.r) + math.abs(a.g - b.g) + math.abs(a.b - b.b) > 24 ? 1 : 0;
            }

            Assert.That(changed, Is.GreaterThan(Width * Height / 10), "The rock facets change the lit surface");
        }
    }
}
#endif
