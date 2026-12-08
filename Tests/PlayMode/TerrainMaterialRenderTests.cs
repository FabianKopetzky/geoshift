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
    /// T-13 render checks: a checker-textured slab above gradient-blended ground, rendered from the front (vertical
    /// wall) and from below (ceiling). Captures go to <c>Logs/LPW/Screens/T-13_*.png</c>.
    /// </summary>
    public class TerrainMaterialRenderTests
    {
        private const int Width = 480;
        private const int Height = 270;

        // Earlier PlayMode tests leave their demo scene loaded: render only this test's objects.
        private const int Layer = 31;

        private NativeScope _scope;
        private TerrainField _field;
        private FieldMeshView _view;
        private PaletteBinder _binder;
        private MaterialPalette _palette;
        private Material _material;
        private Texture2D _checker;
        private GameObject _root;
        private Camera _camera;
        private Light _light;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _scope = new NativeScope("TerrainMaterialRenderTests");
            _field = new TerrainField(_scope, 1f);
            for (int z = -24; z < 24; z++)
            {
                for (int y = -3; y < 17; y++)
                {
                    for (int x = -24; x < 24; x++)
                    {
                        float ground = y - 0.5f;
                        float3 q = math.abs(new float3(x, y - 11f, z - 10f)) - new float3(10f, 3f, 10f);
                        float slab = math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f);
                        byte blend = (byte)math.clamp((x + 20) * 255 / 40, 0, 255);
                        Voxel v = slab < ground
                            ? new Voxel(Voxel.Quantize(slab), 2, 2, 0, 0)
                            : new Voxel(Voxel.Quantize(ground), 1, 4, blend, 0);
                        _field.SetVoxel(new int3(x, y, z), v);
                    }
                }
            }

            _field.CommitEdits();

            _checker = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            _checker.SetPixels32(new[] { new Color32(230, 30, 30, 255), new Color32(30, 30, 230, 255), new Color32(30, 30, 230, 255), new Color32(230, 30, 30, 255) });
            _checker.Apply();

            _palette = MaterialPalette.CreateDefault();
            _palette.TextureSize = PaletteTextureSize.Size256;
            _palette[2].Type = PaletteEntryType.Textured;
            _palette[2].Side = new PaletteSurface { Albedo = _checker, Scale = 2f, Sharpness = 8f };
            _palette.MarkChanged();
            _binder = new PaletteBinder(_palette);

            _root = new GameObject("T-13 Render Test");
            _material = new Material(WorldResources.Load().TerrainShader);
            _view = new FieldMeshView(_field, _root.transform, new FieldMeshViewSettings
            {
                Material = _material,
                MaxSectionsPerFrame = 256,
                HideFlags = HideFlags.DontSave,
                Layer = Layer,
            });
            _view.MarkAllDirty();

            var light = new GameObject("Light", typeof(Light));
            light.transform.SetParent(_root.transform);
            light.transform.rotation = Quaternion.Euler(50f, 30f, 0f);
            _light = light.GetComponent<Light>();
            _light.type = LightType.Directional;
            _light.cullingMask = 1 << Layer;

            var cameraObject = new GameObject("Camera", typeof(Camera));
            cameraObject.transform.SetParent(_root.transform);
            _camera = cameraObject.GetComponent<Camera>();
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Color.black;
            _camera.fieldOfView = 60f;
            _camera.cullingMask = 1 << Layer;

            for (int i = 0; i < 20 && _view.PendingCount > 0 || i < 2; i++)
            {
                _view.Update(float3.zero);
                yield return null;
            }

            Assert.That(_view.PendingCount, Is.EqualTo(0));
        }

        [TearDown]
        public void TearDown()
        {
            _view.Dispose();
            _field.Dispose();
            _binder.Dispose();
            Object.Destroy(_root);
            Object.Destroy(_material);
            Object.Destroy(_checker);
            Object.Destroy(_palette);
            _scope.AssertNoLeaks();
            _scope.Dispose();
        }

        private Color32[] Capture(string name)
        {
            var rt = new RenderTexture(Width, Height, 24);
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

        /// <summary>1 red checker cell, 2 blue, 0 neither.</summary>
        private static int Classify(Color32 c)
        {
            if (c.r > 30 && c.r > c.b * 2 && c.r > c.g * 2)
            {
                return 1;
            }

            return c.b > 30 && c.b > c.r * 2 && c.b > c.g * 2 ? 2 : 0;
        }

        /// <summary>Changes between red and blue cells along a pixel line (ignores other pixels in between).</summary>
        private static int Transitions(Color32[] pixels, int x0, int y0, int dx, int dy, int count)
        {
            int last = 0;
            int changes = 0;
            for (int i = 0; i < count; i++)
            {
                int k = Classify(pixels[(y0 + dy * i) * Width + x0 + dx * i]);
                if (k == 0)
                {
                    continue;
                }

                if (last != 0 && k != last)
                {
                    changes++;
                }

                last = k;
            }

            return changes;
        }

        [UnityTest]
        public IEnumerator TexturedWallAndCeilingDoNotStretch()
        {
            // Wall: the slab's front face (normal -Z), 6 m tall, 20 m wide; checker cells are 1 m.
            _camera.transform.SetPositionAndRotation(new Vector3(0f, 11f, -9f), Quaternion.identity);
            yield return null;
            Color32[] wall = Capture("T-13_TexturedWall");
            Assert.That(Transitions(wall, 0, Height / 2, 1, 0, Width), Is.GreaterThanOrEqualTo(6), "Checker across the wall");
            Assert.That(Transitions(wall, Width / 2, 0, 0, 1, Height), Is.GreaterThanOrEqualTo(3), "Checker up the wall (no vertical stretching)");

            // Ceiling: the slab's underside (normal -Y), seen from below and lit from below.
            _light.transform.rotation = Quaternion.Euler(-60f, 30f, 0f);
            _light.shadows = LightShadows.None;
            _camera.transform.SetPositionAndRotation(new Vector3(0f, 3f, 10f), Quaternion.Euler(-90f, 0f, 0f));
            yield return null;
            Color32[] ceiling = Capture("T-13_TexturedCeiling");
            Assert.That(Transitions(ceiling, 0, Height / 2, 1, 0, Width), Is.GreaterThanOrEqualTo(3), "Checker across the ceiling");
            Assert.That(Transitions(ceiling, Width / 2, 0, 0, 1, Height), Is.GreaterThanOrEqualTo(2), "Checker along the ceiling");
        }

        [UnityTest]
        public IEnumerator BlendModeSwitchIsInstantWithoutRemesh()
        {
            _camera.transform.SetPositionAndRotation(new Vector3(0f, 14f, -26f), Quaternion.Euler(28f, 0f, 0f));
            yield return null;
            long meshed = _view.TotalSectionsMeshed;
            Color32[] blended = Capture("T-13_Blended");
            _binder.Sync(_palette, MaterialBlendMode.HardEdged);
            Color32[] hard = Capture("T-13_HardEdged");
            _binder.Sync(_palette, MaterialBlendMode.Blended);
            Color32[] again = Capture("T-13_BlendedAgain");

            int changed = 0;
            int restored = 0;
            for (int i = 0; i < blended.Length; i++)
            {
                Color32 a = blended[i];
                Color32 b = hard[i];
                Color32 c = again[i];
                changed += math.abs(a.r - b.r) + math.abs(a.g - b.g) + math.abs(a.b - b.b) > 24 ? 1 : 0;
                restored += a.r == c.r && a.g == c.g && a.b == c.b ? 1 : 0;
            }

            Assert.That(changed, Is.GreaterThan(Width * Height / 20), "Hard-Edged changes the gradient ground");
            Assert.That(restored, Is.EqualTo(blended.Length), "Switching back restores the image exactly");
            Assert.That(_view.TotalSectionsMeshed, Is.EqualTo(meshed), "No remesh");
        }
    }
}
#endif
