using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Editor.Zones;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using UnityEditor.EditorTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-42 follow-up: tools without a Scene view toolbar entry still activate; per-zone visibility.</summary>
    public class EditorPolishFollowUpTests
    {
        [Test]
        public void WorldToolsActivateWithoutToolbarEntry()
        {
            try
            {
                ToolManager.SetActiveTool<RaiseLowerTool>();
                Assert.That(ToolManager.activeToolType, Is.EqualTo(typeof(RaiseLowerTool)));
                Assert.That(WorldTool.Active, Is.TypeOf<RaiseLowerTool>());
                Assert.That(System.Attribute.IsDefined(typeof(RaiseLowerTool), typeof(EditorToolAttribute)), Is.False, "not listed in the Tools overlay");
            }
            finally
            {
                ToolManager.RestorePreviousPersistentTool();
            }
        }

        [Test]
        public void SeamTrianglesKeepThreeMaterials()
        {
            // Rock (2), snow (5) and dirt (6) at the three corners: each corner keeps its own material at full weight.
            uint a = 2u | (2u << 8), b = 5u | (5u << 8), c = 6u | (6u << 8);
            uint a2 = 0, b2 = 0, c2 = 0;
            VertexMaterials.MergeTriangle(ref a, ref b, ref c, ref a2, ref b2, ref c2);
            uint m1 = a & 0x7F, m2 = (a >> 8) & 0x7F, m3 = a2 & 0xFF;
            Assert.That(new[] { m1, m2, m3 }, Is.EquivalentTo(new uint[] { 2, 5, 6 }), "all three materials survive");
            Assert.That((b & 0xFFFF) == (a & 0xFFFF) && (c & 0xFFFF) == (a & 0xFFFF) && (b2 & 0xFF) == m3 && (c2 & 0xFF) == m3, Is.True, "same ids at every corner");

            float Weight(uint bits, uint bits2, uint m) =>
                m == m1 ? 255 - ((bits >> 16) & 0xFF) - ((bits2 >> 8) & 0xFF) : m == m2 ? (bits >> 16) & 0xFF : (bits2 >> 8) & 0xFF;
            Assert.That(Weight(a, a2, 2), Is.EqualTo(255));
            Assert.That(Weight(b, b2, 5), Is.EqualTo(255));
            Assert.That(Weight(c, c2, 6), Is.EqualTo(255));
        }

        [Test]
        public void ZonesCanBeHiddenOneByOne()
        {
            ZoneSession session = ZoneSession.instance;
            session.SetHidden("probe-zone", true);
            Assert.That(session.IsHidden("probe-zone"), Is.True);
            session.SetHidden("probe-zone", false);
            Assert.That(session.IsHidden("probe-zone"), Is.False);
        }
    }
}
