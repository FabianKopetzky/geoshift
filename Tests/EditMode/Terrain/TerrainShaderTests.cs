using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Materials;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Tests
{
    public class TerrainShaderTests
    {
        private static Shader LoadShader()
        {
            WorldResources resources = WorldResources.Load();
            Assert.That(resources, Is.Not.Null);
            Assert.That(resources.TerrainShader, Is.Not.Null, "WorldResources references the terrain shader.");
            return resources.TerrainShader;
        }

        [Test]
        public void ShaderCompilesWithoutErrors()
        {
            Shader shader = LoadShader();
            Assert.That(shader.name, Is.EqualTo("LowPolyWorldbuilder/Terrain"));
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False);
            foreach (ShaderMessage message in ShaderUtil.GetShaderMessages(shader))
            {
                Assert.That(message.severity, Is.Not.EqualTo(UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error), message.message);
            }

            Assert.That(shader.isSupported, Is.True);
        }

        [Test]
        public void ShaderHasAllUrpPasses()
        {
            Shader shader = LoadShader();
            // Read the passes from the shader data: in edit mode tests the URP subshader may not be the active one.
            ShaderData.Subshader subshader = ShaderUtil.GetShaderData(shader).GetSubshader(0);
            var names = new System.Collections.Generic.List<string>();
            var lightModes = new System.Collections.Generic.List<string>();
            for (int i = 0; i < subshader.PassCount; i++)
            {
                names.Add(subshader.GetPass(i).Name);
                lightModes.Add(shader.FindPassTagValue(0, i, new ShaderTagId("LightMode")).name.ToUpperInvariant());
            }

            Assert.That(names, Is.EquivalentTo(new[] { "ForwardLit", "ShadowCaster", "DepthOnly", "DepthNormals" }));
            Assert.That(lightModes, Is.EquivalentTo(new[] { "UNIVERSALFORWARD", "SHADOWCASTER", "DEPTHONLY", "DEPTHNORMALS" }));
        }

        [Test]
        public void ShadingStyleIsAPropertyNotAKeyword()
        {
            var material = new Material(LoadShader());
            try
            {
                Assert.That(material.HasFloat("_ShadingStyle"), Is.True);
                Assert.That(material.HasFloat("_HybridAngle"), Is.True);
                for (int style = 0; style < 3; style++)
                {
                    material.SetFloat("_ShadingStyle", style);
                    Assert.That(material.shaderKeywords, Is.Empty, "Switching style must not change keywords (no new variants).");
                }
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void PaletteBinderSetsGlobalTexture()
        {
            using (var binder = new PaletteBinder())
            {
                Assert.That(Shader.GetGlobalTexture(PaletteBinder.PaletteTextureName), Is.SameAs(binder.Texture));
                Assert.That(binder.Texture.width, Is.EqualTo(PaletteBinder.Size));
                Assert.That(binder.Texture.filterMode, Is.EqualTo(FilterMode.Point));
                binder.SetColor(3, new Color32(1, 2, 3, 255));
                binder.Apply();
                Assert.That(binder.Texture.GetPixel(3, 0), Is.EqualTo((Color)new Color32(1, 2, 3, 255)));
            }
        }
    }
}
