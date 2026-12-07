using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Tests
{
    public class TileExtentTests
    {
        private const int TileBricks = 4; // 32 m tiles at 1 m voxels
        private NativeScope _scope;

        [SetUp]
        public void SetUp() => _scope = new NativeScope("TileExtentTests");

        [TearDown]
        public void TearDown()
        {
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        [Test]
        public void MeshIsClippedToTheExtent()
        {
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 256, -1);
            TileOperations.FillFlat(field, new int2(0, 0), TileBricks, 4.3f, 1);
            TileOperations.FillFlat(field, new int2(1, 0), TileBricks, 4.3f, 1);
            TileExtent extent = TileExtent.Create(TileBricks, Allocator.Persistent);
            extent.Tiles.Add(new int2(0, 0));
            try
            {
                // One region covering both tiles and a margin.
                var min = new int3(-1, -1, -1);
                var max = new int3(2 * TileBricks, 1, TileBricks);
                MeshBuildResult clipped = SurfaceNetsMesher.Build(field.Snapshot, min, max, MeshSettings.Default, Allocator.TempJob, extent);
                MeshBuildResult full = SurfaceNetsMesher.Build(field.Snapshot, min, max, MeshSettings.Default, Allocator.TempJob);
                Assert.That(clipped.Indices.Length, Is.GreaterThan(0));
                Assert.That(clipped.Indices.Length, Is.LessThan(full.Indices.Length / 2 + 200));
                for (int i = 0; i < clipped.Indices.Length; i++)
                {
                    float3 p = clipped.Vertices[(int)clipped.Indices[i]].Position + clipped.Origin;
                    Assert.That(p.x, Is.InRange(-1f, 33f));
                    Assert.That(p.z, Is.InRange(-1f, 33f));
                    Assert.That(p.y, Is.EqualTo(4.3f).Within(0.01f), "Flat ground only, no side walls");
                }

                clipped.Dispose();
                full.Dispose();
            }
            finally
            {
                extent.Dispose();
                field.Dispose();
            }
        }

        [Test]
        public void AddedTileStartsFlatAndBlendsIntoItsNeighbour()
        {
            // Existing tile at 20 m; the implicit ground starts just below it. The new tile's base height (0 m) lies
            // below the ground level, so its air must be written explicitly.
            float band = (FieldConstants.MaxDistance + 1f);
            int groundBrickY = (int)math.floor((20f - band) / 8f);
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 512, groundBrickY);
            TileExtent extent = TileExtent.Create(TileBricks, Allocator.Persistent);
            try
            {
                extent.Tiles.Add(int2.zero);
                TileOperations.FillFlat(field, int2.zero, TileBricks, 20f, 1);
                Assert.That(TileOperations.AddTile(field, ref extent, new int2(1, 0), 0f, 1, 16f), Is.True);
                Assert.That(TileOperations.AddTile(field, ref extent, new int2(1, 0), 0f, 1, 16f), Is.False);
                Assert.That(extent.Tiles.Contains(new int2(1, 0)));

                float previous = float.MaxValue;
                for (int x = 32; x < 64; x++)
                {
                    Assert.That(TileOperations.TrySurfaceHeight(field, new int2(x, 10), 100f, 200, out float h), Is.True, "column " + x);
                    Assert.That(h, Is.LessThanOrEqualTo(previous + 0.05f), "monotone blend at column " + x);
                    previous = h;
                    if (x == 32)
                    {
                        Assert.That(h, Is.EqualTo(20f).Within(0.6f), "joins the neighbour's edge");
                    }

                    if (x >= 32 + 16)
                    {
                        Assert.That(h, Is.EqualTo(0f).Within(0.05f), "flat at the base height beyond the blend");
                    }
                }

                // Without neighbours the tile is flat at the base height.
                Assert.That(TileOperations.AddTile(field, ref extent, new int2(5, 5), 3f, 1), Is.True);
                Assert.That(TileOperations.TrySurfaceHeight(field, new int2(5 * 32, 5 * 32), 100f, 200, out float alone), Is.True);
                Assert.That(alone, Is.EqualTo(3f).Within(0.05f));
            }
            finally
            {
                extent.Dispose();
                field.Dispose();
            }
        }
    }
}
