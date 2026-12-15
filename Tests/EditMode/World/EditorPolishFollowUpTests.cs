using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Editor.Zones;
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
