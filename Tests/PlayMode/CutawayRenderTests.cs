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
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-15 render checks: a cave room under grass ground, seen from above. The cutaway (section box and plane) and the
    /// x-ray material change the picture without remeshing; switching them off restores the image exactly. The globals
    /// are set the way <c>Editor.Painting.SectionViewController</c> sets them. Captures: <c>Logs/LPW/Screens/T-15_*.png</c>.
    /// </summary>
    public class CutawayRenderTests
    {
        private const int Width = 320;
        private const int Height = 240;
        private const int Layer = 31;
        private const string ClipKeyword = "LPW_EDITOR_CLIP";
        private const string XRayShader = "Hidden/LowPolyWorldbuilder/TerrainXRay";

        private NativeScope _scope;
        private TerrainField _field;
        private FieldMeshView _view;
        private PaletteBinder _binder;
        private Material _material;
        private Material _xray;
        private GameObject _root;
        private Camera _camera;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _scope = new NativeScope("CutawayRenderTests");
            _field = new TerrainField(_scope, 1f);
            for (int z = -20; z < 20; z++)
            {
                for (int y = -2; y < 16; y++)
                {
                    for (int x = -24; x < 24; x++)
                    {
                        float ground = y - 12.5f;
                        float3 q = math.abs(new float3(x, y - 5f, z)) - new float3(15f, 3f, 6f);
                        float cave = math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f);
                        bool caveSide = -cave > ground;
                        byte m = caveSide ? (byte)4 : (byte)1; // sand inside the cave, grass outside
                        _field.SetVoxel(new int3(x, y, z), new Voxel(Voxel.Quantize(math.max(ground, -cave)), m, m, 0, 0));
                    }
                }
            }

            _field.CommitEdits();
            _binder = new PaletteBinder();
            _root = new GameObject("T-15 Render Test");
            _material = new Material(WorldResources.Load().TerrainShader);
            Shader xray = Shader.Find(XRayShader);
            Assert.That(xray, Is.Not.Null);
            _xray = new Material(xray);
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
            light.transform.rotation = Quaternion.Euler(60f, 30f, 0f);
            Light l = light.GetComponent<Light>();
            l.type = LightType.Directional;
            l.cullingMask = 1 << Layer;
            l.shadows = LightShadows.None;

            var cameraObject = new GameObject("Camera", typeof(Camera));
            cameraObject.transform.SetParent(_root.transform);
            _camera = cameraObject.GetComponent<Camera>();
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Color.black;
            _camera.fieldOfView = 60f;
            _camera.cullingMask = 1 << Layer;
            _camera.transform.SetPositionAndRotation(new Vector3(0f, 40f, -12f), Quaternion.Euler(70f, 0f, 0f));

            for (int i = 0; i < 20 && _view.PendingCount > 0 || i < 2; i++)
            {
                _view.Update(float3.zero);
                yield return null;
            }

            Assert.That(_view.PendingCount, Is.EqualTo(0));
            ClipOff();
        }

        [TearDown]
        public void TearDown()
        {
            ClipOff();
            _view.Dispose();
            _field.Dispose();
            _binder.Dispose();
            Object.Destroy(_root);
            Object.Destroy(_material);
            Object.Destroy(_xray);
            _scope.AssertNoLeaks();
            _scope.Dispose();
        }

        private static void ClipOff()
        {
            Shader.SetKeyword(GlobalKeyword.Create(ClipKeyword), false);
            Shader.SetGlobalVector("_LPW_ClipParams", Vector4.zero);
        }

        private static void ClipBox(Vector3 center, Vector3 size, bool flipped)
        {
            Shader.SetGlobalMatrix("_LPW_ClipBox", Matrix4x4.TRS(center, Quaternion.identity, size * 0.5f).inverse);
            Shader.SetGlobalVector("_LPW_ClipParams", new Vector4(2f, flipped ? 1f : 0f, 0f, 0f));
            Shader.SetKeyword(GlobalKeyword.Create(ClipKeyword), true);
        }

        private static void ClipPlane(Vector3 normal, Vector3 point)
        {
            Shader.SetGlobalVector("_LPW_ClipPlane", new Vector4(normal.x, normal.y, normal.z, -Vector3.Dot(normal, point)));
            Shader.SetGlobalVector("_LPW_ClipParams", new Vector4(1f, 0f, 0f, 0f));
            Shader.SetKeyword(GlobalKeyword.Create(ClipKeyword), true);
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

        private static float Changed(Color32[] a, Color32[] b)
        {
            int changed = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (math.abs(a[i].r - b[i].r) + math.abs(a[i].g - b[i].g) + math.abs(a[i].b - b[i].b) > 24)
                {
                    changed++;
                }
            }

            return changed / (float)a.Length;
        }

        /// <summary>Share of pixels that look like the sand cave floor (yellowish: red and green well above blue).</summary>
        private static float Sandy(Color32[] p)
        {
            int n = 0;
            foreach (Color32 c in p)
            {
                n += c.r > 60 && c.g > 50 && c.r > c.b + 25 && c.g > c.b + 20 && math.abs(c.r - c.g) < 50 ? 1 : 0;
            }

            return n / (float)p.Length;
        }

        private static int Black(Color32[] p)
        {
            int n = 0;
            foreach (Color32 c in p)
            {
                n += c.r + c.g + c.b < 6 ? 1 : 0;
            }

            return n;
        }

        [UnityTest]
        public IEnumerator CutawayAndXRayToggleWithoutRemeshing()
        {
            long meshed = _view.TotalSectionsMeshed;
            yield return null;
            Capture("T-15_Warmup"); // with an empty shader cache, the first draw after compiling has wrong colours (T45-7)
            Color32[] normal = Capture("T-15_Normal");
            Assert.That(Sandy(normal), Is.LessThan(0.02f), "The cave is hidden under the ground");

            // Section box around the cave, its top below the ground: the cave floor shows from above.
            ClipBox(new Vector3(0f, 5f, 0f), new Vector3(40f, 12f, 20f), false);
            yield return null;
            Color32[] boxed = Capture("T-15_CutawayBox");
            Assert.That(Changed(normal, boxed), Is.GreaterThan(0.2f));
            Assert.That(Sandy(boxed), Is.GreaterThan(0.1f), "Cave floor visible");

            // Flipped: the inside of the box is removed instead; the cave is gone with it, the ground around stays.
            ClipBox(new Vector3(0f, 5f, 0f), new Vector3(40f, 12f, 20f), true);
            yield return null;
            Color32[] flipped = Capture("T-15_CutawayBoxFlipped");
            Assert.That(Changed(boxed, flipped), Is.GreaterThan(0.2f));

            // Plane: everything above y = 7 removed.
            ClipPlane(Vector3.up, new Vector3(0f, 7f, 0f));
            yield return null;
            Color32[] plane = Capture("T-15_CutawayPlane");
            Assert.That(Sandy(plane), Is.GreaterThan(0.1f), "Cave floor visible through the plane cut");

            ClipOff();
            yield return null;
            Color32[] restored = Capture("T-15_Restored");
            Assert.That(Changed(normal, restored), Is.EqualTo(0f), "Cutaway off restores the image");

            // X-ray: the terrain material is swapped; background shows through the dither and the cave shows inside.
            _view.Material = _xray;
            yield return null;
            Color32[] xray = Capture("T-15_XRay");
            Assert.That(Changed(normal, xray), Is.GreaterThan(0.2f));
            Assert.That(Black(xray), Is.GreaterThan(Black(normal) + Width * Height / 10), "See-through dither");
            Assert.That(Sandy(xray), Is.GreaterThan(Sandy(normal) + 0.03f), "Interior surfaces visible (the cave floor through the ground)");
            _view.Material = _material;
            yield return null;
            Assert.That(Changed(normal, Capture("T-15_XRayOff")), Is.EqualTo(0f));

            // Hiding the terrain keeps the meshes.
            _view.Visible = false;
            yield return null;
            Assert.That(Black(Capture("T-15_Hidden")), Is.EqualTo(Width * Height));
            _view.Visible = true;
            _view.Update(float3.zero);
            Assert.That(_view.TotalSectionsMeshed, Is.EqualTo(meshed), "Nothing was remeshed");
        }
    }
}
#endif
