using System.IO;
using LowPolyWorldbuilder.Core;
using NUnit.Framework;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-00 foundation checks: paths, resources, logging format and the world registry.</summary>
    public class FoundationTests
    {
        [Test]
        public void ToolRootResolvesToTheFolderContainingRuntime()
        {
            string root = PackagePaths.ToolRoot;
            Assert.That(root, Is.Not.Null.And.Not.Empty);
            Assert.That(Directory.Exists(Path.Combine(PackagePaths.ToolRootFullPath, "Runtime")));
            Assert.That(PackagePaths.GetToolPath("Shaders"), Is.EqualTo(root + "/Shaders"));
        }

        [Test]
        public void WorldResourcesAssetLoads()
        {
            Assert.That(WorldResources.Load(), Is.Not.Null);
        }

        [Test]
        public void LogFormatUsesPrefixAndCategory()
        {
            Assert.That(WorldLog.Format(WorldLogLevel.Info, null, "hi"), Is.EqualTo("[Geoshift] hi"));
            Assert.That(WorldLog.Format(WorldLogLevel.Warning, "Bake", "hi"), Is.EqualTo("[Geoshift:Bake] hi"));
            Assert.That(WorldLog.Format(WorldLogLevel.Verbose, "Bake", "hi"), Is.EqualTo("[Geoshift:Bake] (v) hi"));
        }

        [Test]
        public void WorldInstanceRegistersAndUnregisters()
        {
            int before = WorldManager.Instances.Count;
            var world = new WorldInstance("EditModeTest");
            try
            {
                Assert.That(WorldManager.Instances, Has.Member(world));
                Assert.That(WorldManager.Instances.Count, Is.EqualTo(before + 1));
            }
            finally
            {
                world.Dispose();
            }

            Assert.That(WorldManager.Instances, Has.No.Member(world));
            Assert.That(world.IsDisposed);
            world.Dispose(); // second call is a no-op
            Assert.That(WorldManager.Instances.Count, Is.EqualTo(before));
        }
    }
}
