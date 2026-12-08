using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-15: Surface Classes on a 30 m cave, cutaway globals, keyword stripping, layer toggles and x-ray.</summary>
    public class CavePaintingTests
    {
        private const byte Grass = 1;
        private const byte Rock = 2;
        private const byte CaveRock = 3;
        private const byte Dirt = 6;

        private NativeScope _scope;
        private PaintRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("CavePaintingTests");
            _runner = new PaintRunner(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.Dispose();
            _scope.AssertNoLeaks();
            _scope.Dispose();
        }

        /// <summary>Ground up to y = 20.5 (grass) with a 30 × 8 × 10 m cave room centred at (0, 8, 0).</summary>
        private TerrainField CaveWorld()
        {
            var field = new TerrainField(_scope, 1f);
            for (int z = -12; z < 12; z++)
            {
                for (int y = -2; y < 24; y++)
                {
                    for (int x = -22; x < 22; x++)
                    {
                        float ground = y - 20.5f;
                        float3 q = math.abs(new float3(x, y - 8f, z)) - new float3(15f, 4f, 5f);
                        float cave = math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f);
                        field.SetVoxel(new int3(x, y, z), new Voxel(Voxel.Quantize(math.max(ground, -cave)), Grass, Grass, 0, 0));
                    }
                }
            }

            field.CommitEdits();
            return field;
        }

        private static PaintOp CaveClasses(float transition = 10f)
        {
            var box = new BrushShape { Kind = BrushShapeKind.Box, Center = new float3(0f, 8f, 0f), Rotation = quaternion.identity, Extents = new float3(17f, 6f, 7f) };
            box.SetConstantFalloff(1f);
            return PaintOp.CreateSurfaceClasses(box, Dirt, CaveRock, Rock, 40f, 40f, transition, 1f);
        }

        private static byte DominantAt(TerrainField field, int3 v) => MaterialMix.Dominant(field.GetVoxel(v).MaterialBits);

        [Test]
        public void ClassWeightsFollowTheNormalAngle()
        {
            PaintOp op = CaveClasses();
            Assert.That(op.ClassWeights(new float3(0f, 1f, 0f)), Is.EqualTo(new float3(1f, 0f, 0f)));
            Assert.That(op.ClassWeights(new float3(0f, -1f, 0f)), Is.EqualTo(new float3(0f, 0f, 1f)));
            Assert.That(op.ClassWeights(new float3(1f, 0f, 0f)), Is.EqualTo(new float3(0f, 1f, 0f)));

            // On the floor angle: half floor, half wall.
            float a = math.radians(40f);
            float3 boundary = op.ClassWeights(new float3(math.sin(a), math.cos(a), 0f));
            Assert.That(boundary.x, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(boundary.y, Is.EqualTo(0.5f).Within(1e-3f));

            // Hard boundary with no transition.
            PaintOp hard = CaveClasses(0f);
            float b = math.radians(38f);
            Assert.That(hard.ClassWeights(new float3(math.sin(b), math.cos(b), 0f)).x, Is.EqualTo(1f));
            float c = math.radians(42f);
            Assert.That(hard.ClassWeights(new float3(math.sin(c), math.cos(c), 0f)).y, Is.EqualTo(1f));
        }

        [Test]
        public void OneSurfaceClassesCommandDressesAThirtyMetreCave()
        {
            using (TerrainField field = CaveWorld())
            {
                FieldOpResult result = _runner.Apply(field, CaveClasses());
                Assert.That(result.BricksWritten, Is.GreaterThan(0));

                int floor = 0, wall = 0, ceiling = 0, total = 0;
                for (int x = -13; x <= 13; x++)
                {
                    for (int z = -3; z <= 3; z++)
                    {
                        total++;
                        floor += DominantAt(field, new int3(x, 4, z)) == Dirt ? 1 : 0;
                        ceiling += DominantAt(field, new int3(x, 12, z)) == Rock ? 1 : 0;
                    }

                    for (int y = 6; y <= 10; y++)
                    {
                        wall += DominantAt(field, new int3(x, y, 5)) == CaveRock ? 1 : 0;
                        wall += DominantAt(field, new int3(x, y, -5)) == CaveRock ? 1 : 0;
                    }
                }

                for (int z = -3; z <= 3; z++)
                {
                    for (int y = 6; y <= 10; y++)
                    {
                        wall += DominantAt(field, new int3(15, y, z)) == CaveRock ? 1 : 0;
                        wall += DominantAt(field, new int3(-15, y, z)) == CaveRock ? 1 : 0;
                    }
                }

                int wallTotal = 27 * 5 * 2 + 7 * 5 * 2;
                Assert.That(floor, Is.EqualTo(total), "Floor");
                Assert.That(ceiling, Is.EqualTo(total), "Ceiling");
                Assert.That(wall, Is.EqualTo(wallTotal), "Walls");
                Assert.That(DominantAt(field, new int3(0, 20, 0)), Is.EqualTo(Grass), "Ground outside the box keeps its material");
                Assert.That(DominantAt(field, new int3(0, 8, 0)), Is.EqualTo(Grass), "Air inside the cave is not painted");
            }
        }

        [Test]
        public void SurfaceClassesKeepTintAndBlendAtBoundaries()
        {
            using (TerrainField field = CaveWorld())
            {
                int3 corner = new int3(0, 4, 5); // floor meets wall
                Voxel before = field.GetVoxel(corner);
                field.SetVoxel(corner, new Voxel(before.Distance, Grass, Grass, 0, 0x35));
                field.CommitEdits();
                _runner.Apply(field, CaveClasses(30f));
                uint bits = field.GetVoxel(corner).MaterialBits;
                Assert.That(bits >> 24, Is.EqualTo(0x35u), "Tint kept");
                Assert.That(MaterialMix.Contains(bits, Dirt) || MaterialMix.Contains(bits, CaveRock), Is.True);
            }
        }

        [Test]
        public void SurfaceClassesIsOneUndoStep()
        {
            using (TerrainField field = CaveWorld())
            using (var stack = new FieldUndoStack(field))
            {
                ulong initial = field.ComputeContentHash();
                stack.BeginRecording();
                _runner.Apply(field, CaveClasses(), default, stack);
                Assert.That(stack.EndRecording("Surface Classes"), Is.True);
                Assert.That(field.ComputeContentHash(), Is.Not.EqualTo(initial));
                Undo.PerformUndo();
                stack.Synchronize();
                Assert.That(field.ComputeContentHash(), Is.EqualTo(initial));
            }
        }

        [Test]
        public void PaintSettingsBuildTheSurfaceClassesBox()
        {
            var settings = new PaintSettings
            {
                ClassBoxCenter = new Vector3(0f, 8f, 0f),
                ClassBoxSize = new Vector3(34f, 12f, 14f),
                FloorMaterial = Dirt,
                WallMaterial = CaveRock,
                CeilingMaterial = Rock,
            };
            PaintOp op = settings.SurfaceClassesOp(1f);
            Assert.That(op.Mode, Is.EqualTo(PaintMode.SurfaceClasses));
            Assert.That(op.Filter, Is.EqualTo(SurfaceFilter.AllSurfaces));
            Assert.That(op.Shape.Kind, Is.EqualTo(BrushShapeKind.Box));
            Assert.That(op.Shape.Extents, Is.EqualTo(new float3(17f, 6f, 7f)));
            using (TerrainField viaSettings = CaveWorld())
            using (TerrainField direct = CaveWorld())
            {
                _runner.Apply(viaSettings, op);
                _runner.Apply(direct, CaveClasses());
                Assert.That(viaSettings.ComputeContentHash(), Is.EqualTo(direct.ComputeContentHash()));
            }
        }

        // ---- Cutaway, stripping, x-ray ------------------------------------------------------------------------------

        [Test]
        public void ClipGlobalsToggleTheKeyword()
        {
            var keyword = GlobalKeyword.Create(SectionViewController.ClipKeyword);
            try
            {
                SectionViewController.SetClipGlobals(SectionMode.Box, true, new Vector4(0f, 1f, 0f, -3f), Matrix4x4.identity);
                Assert.That(Shader.IsKeywordEnabled(keyword), Is.True);
                Assert.That(Shader.GetGlobalVector("_LPW_ClipParams"), Is.EqualTo(new Vector4(2f, 1f, 0f, 0f)));
                Assert.That(Shader.GetGlobalVector("_LPW_ClipPlane"), Is.EqualTo(new Vector4(0f, 1f, 0f, -3f)));
                SectionViewController.SetClipGlobals(SectionMode.Off, false, default, Matrix4x4.identity);
                Assert.That(Shader.IsKeywordEnabled(keyword), Is.False);
            }
            finally
            {
                SectionViewController.instance.Apply();
            }
        }

        [Test]
        public void ControllerAppliesPlaneAndBox()
        {
            SectionViewController section = SectionViewController.instance;
            SectionMode oldMode = section.Mode;
            bool oldFlip = section.Flipped;
            var keyword = GlobalKeyword.Create(SectionViewController.ClipKeyword);
            try
            {
                section.FrameBox(new Vector3(10f, 5f, -4f), new Vector3(20f, 10f, 8f));
                section.Mode = SectionMode.Box;
                section.Flipped = false;
                section.Apply();
                Assert.That(Shader.IsKeywordEnabled(keyword), Is.True);
                Matrix4x4 box = Shader.GetGlobalMatrix("_LPW_ClipBox");
                Vector3 corner = box.MultiplyPoint3x4(new Vector3(20f, 10f, 0f));
                Assert.That(corner.x, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(corner.y, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(corner.z, Is.EqualTo(1f).Within(1e-4f));

                section.Mode = SectionMode.Plane;
                section.PlaneRotation = Quaternion.identity;
                section.PlanePosition = new Vector3(0f, 7f, 0f);
                section.Apply();
                Assert.That(Shader.GetGlobalVector("_LPW_ClipPlane"), Is.EqualTo(new Vector4(0f, 1f, 0f, -7f)));
                Assert.That(Shader.GetGlobalVector("_LPW_ClipParams").x, Is.EqualTo(1f));

                section.Mode = SectionMode.Off;
                section.Apply();
                Assert.That(Shader.IsKeywordEnabled(keyword), Is.False);
            }
            finally
            {
                section.Mode = oldMode;
                section.Flipped = oldFlip;
                section.Apply();
            }
        }

        [Test]
        public void TerrainShaderDeclaresTheClipKeywordAndBuildsStripIt()
        {
            Shader terrain = Shader.Find("LowPolyWorldbuilder/Terrain");
            Assert.That(terrain, Is.Not.Null);
            Assert.That(Array.Exists(terrain.keywordSpace.keywordNames, k => k == SectionViewController.ClipKeyword), Is.True, "Keyword declared");
            Assert.That(ShaderUtil.ShaderHasError(terrain), Is.False);

            Shader xray = Shader.Find(SectionViewController.XRayShaderName);
            Assert.That(xray, Is.Not.Null, "X-ray shader");
            Assert.That(ShaderUtil.ShaderHasError(xray), Is.False);
            Assert.That(AssetDatabase.GetAssetPath(xray), Does.Contain("/Editor/"), "X-ray shader is editor only");

            Assert.That(ClipVariantStripper.ShouldStrip(new[] { "_MAIN_LIGHT_SHADOWS", SectionViewController.ClipKeyword }), Is.True);
            Assert.That(ClipVariantStripper.ShouldStrip(new[] { "_MAIN_LIGHT_SHADOWS", "_SHADOWS_SOFT" }), Is.False);
            Assert.That(ClipVariantStripper.ShouldStrip(Array.Empty<string>()), Is.False);
            Assert.That(ClipVariantStripper.Strip(new List<ShaderCompilerData>()), Is.EqualTo(0));
            Assert.That(TypeCache.GetTypesDerivedFrom<IPreprocessShaders>().Contains(typeof(ClipVariantStripper)), Is.True, "Build callback found");
        }

        [Test]
        public void XRaySwitchesThePaintFilterToAllSurfaces()
        {
            SectionViewController section = SectionViewController.instance;
            PaintSettings paint = BrushSession.instance.Paint;
            bool oldXRay = section.XRay;
            SurfaceFilter oldFilter = paint.Filter;
            try
            {
                section.XRay = false;
                paint.Filter = SurfaceFilter.CameraFacing;
                section.XRay = true;
                Assert.That(paint.Filter, Is.EqualTo(SurfaceFilter.AllSurfaces));
                Assert.That(section.XRayMaterial, Is.Not.Null);
                section.XRay = false;
                Assert.That(paint.Filter, Is.EqualTo(SurfaceFilter.CameraFacing), "Restored");

                paint.Filter = SurfaceFilter.ByNormal;
                section.XRay = true;
                Assert.That(paint.Filter, Is.EqualTo(SurfaceFilter.ByNormal), "An explicit filter is kept");
                section.XRay = false;
            }
            finally
            {
                section.XRay = oldXRay;
                paint.Filter = oldFilter;
            }
        }

        // ---- Layer toggles ------------------------------------------------------------------------------------------

        /// <summary>Has no parameterless constructor, so the registry does not find it on its own.</summary>
        private sealed class TestLayer : IEditorLayerToggle
        {
            public bool Visible;

            public TestLayer(bool visible)
            {
                Visible = visible;
            }

            public string Id => "test.layer";

            public string DisplayName => "Test";

            public int Order => 100;

            public bool HiddenByInteriorPreset => true;

            public void Apply(bool visible) => Visible = visible;
        }

        [Test]
        public void LayerRegistryHidesTintAndAppliesPresets()
        {
            EditorLayerRegistry registry = EditorLayerRegistry.instance;
            Assert.That(registry.Find(TerrainLayerToggle.LayerId), Is.Not.Null, "Terrain registers");
            Assert.That(registry.Find(TerrainTintLayerToggle.LayerId), Is.Not.Null, "Terrain tint registers");
            var custom = new TestLayer(true);
            registry.Register(custom);
            Assert.That(registry.Find("test.layer"), Is.SameAs(custom));
            try
            {
                registry.SetVisible(TerrainTintLayerToggle.LayerId, false);
                Assert.That(Shader.GetGlobalFloat("_LPW_HideTint"), Is.EqualTo(1f));
                registry.SetVisible(TerrainTintLayerToggle.LayerId, true);
                Assert.That(Shader.GetGlobalFloat("_LPW_HideTint"), Is.EqualTo(0f));

                registry.ApplyInteriorPreset();
                Assert.That(registry.IsVisible(TerrainLayerToggle.LayerId), Is.True, "Terrain stays");
                Assert.That(registry.IsVisible(TerrainTintLayerToggle.LayerId), Is.False);
                Assert.That(custom.Visible, Is.False, "Registered layers follow the preset");
                Assert.That(registry.AnyHidden, Is.True);

                registry.ShowAll();
                Assert.That(custom.Visible, Is.True);
                Assert.That(registry.AnyHidden, Is.False);
                Assert.That(Shader.GetGlobalFloat("_LPW_HideTint"), Is.EqualTo(0f));
            }
            finally
            {
                registry.ShowAll();
                Assert.That(registry.Unregister("test.layer"), Is.True);
            }
        }
    }
}
