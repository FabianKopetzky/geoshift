using System.Collections;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-00 PlayMode smoke tests for the world registry.</summary>
    public class WorldManagerPlayModeTests
    {
        [UnityTest]
        public IEnumerator WorldStaysRegisteredAcrossFramesUntilDisposed()
        {
            var world = new WorldInstance("PlayModeTest");
            yield return null;
            Assert.That(WorldManager.Instances, Has.Member(world));

            world.Dispose();
            yield return null;
            Assert.That(WorldManager.Instances, Has.No.Member(world));
        }

        [Test]
        public void DisposeAllEmptiesTheRegistry()
        {
            // DisposeAll logs a warning per leaked world by design; warnings do not fail tests.
            var a = new WorldInstance("A");
            var b = new WorldInstance("B");
            WorldManager.DisposeAll("test");

            Assert.That(WorldManager.Instances, Is.Empty);
            Assert.That(a.IsDisposed && b.IsDisposed);
        }
    }
}
