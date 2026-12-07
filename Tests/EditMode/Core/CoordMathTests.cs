using LowPolyWorldbuilder.Core;
using NUnit.Framework;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Tests
{
    public class CoordMathTests
    {
        [TestCase(0, 32, 0)]
        [TestCase(31, 32, 0)]
        [TestCase(32, 32, 1)]
        [TestCase(-1, 32, -1)]
        [TestCase(-32, 32, -1)]
        [TestCase(-33, 32, -2)]
        [TestCase(-64, 32, -2)]
        [TestCase(7, -2, -4)]
        [TestCase(-7, -2, 3)]
        public void FloorDivRoundsTowardNegativeInfinity(int a, int b, int expected)
        {
            Assert.That(CoordMath.FloorDiv(a, b), Is.EqualTo(expected));
        }

        [Test]
        public void FloorDivAndFloorModAreConsistent([Values(1, 2, 3, 16, 32, 7)] int b)
        {
            for (int a = -1000; a <= 1000; a++)
            {
                int q = CoordMath.FloorDiv(a, b);
                int m = CoordMath.FloorMod(a, b);
                Assert.That(q * b + m, Is.EqualTo(a));
                Assert.That(m, Is.InRange(0, b - 1));
                Assert.That(q, Is.EqualTo((int)math.floor(a / (double)b)));
            }
        }

        [Test]
        public void PowerOfTwoVariantsMatchGeneralForm()
        {
            for (int a = -300; a <= 300; a++)
            {
                var v = new int3(a, -a, a * 3);
                Assert.That(CoordMath.FloorDivPow2(v, 5), Is.EqualTo(CoordMath.FloorDiv(v, 32)));
                Assert.That(CoordMath.FloorModPow2(v, 31), Is.EqualTo(CoordMath.FloorMod(v, 32)));
            }
        }

        [Test]
        public void VoxelBrickLocalRoundTripInAllOctants()
        {
            const int size = 32;
            int3[] voxels = { new int3(0, 0, 0), new int3(-1, -1, -1), new int3(31, -32, 33), new int3(-33, 64, -65), new int3(1000, -1000, 5) };
            foreach (int3 v in voxels)
            {
                int3 brick = CoordMath.VoxelToBrick(v, size);
                int3 local = CoordMath.VoxelToLocal(v, size);
                Assert.That(CoordMath.BrickToVoxel(brick, size) + local, Is.EqualTo(v));
                Assert.That(math.all(local >= 0 & local < size));
                int index = CoordMath.LocalToIndex(local, size);
                Assert.That(CoordMath.IndexToLocal(index, size), Is.EqualTo(local));
            }
        }

        [Test]
        public void WorldVoxelConversions()
        {
            Assert.That(CoordMath.WorldToVoxelFloor(new float3(-0.1f, 3.9f, 4f), 2f), Is.EqualTo(new int3(-1, 1, 2)));
            Assert.That(CoordMath.WorldToVoxelRound(new float3(-0.9f, 2.9f, 3.1f), 2f), Is.EqualTo(new int3(0, 1, 2)));
            Assert.That(CoordMath.VoxelToWorld(new int3(-1, 2, 3), 0.5f), Is.EqualTo(new float3(-0.5f, 1f, 1.5f)));
        }

        [Test]
        public void MortonRoundTrip()
        {
            var rng = new Rng(7);
            for (int i = 0; i < 10000; i++)
            {
                var u = new uint3(rng.NextUInt(), rng.NextUInt(), rng.NextUInt()) & 0x1fffffu;
                Assert.That(Morton.Decode3(Morton.Encode3(u)), Is.EqualTo(u));

                var s = new int3(rng.NextInt(-Morton.Bias3, Morton.Bias3), rng.NextInt(-Morton.Bias3, Morton.Bias3), rng.NextInt(-Morton.Bias3, Morton.Bias3));
                Assert.That(Morton.DecodeSigned3(Morton.EncodeSigned3(s)), Is.EqualTo(s));

                var s2 = new int2((int)rng.NextUInt(), (int)rng.NextUInt());
                Assert.That(Morton.DecodeSigned2(Morton.EncodeSigned2(s2)), Is.EqualTo(s2));
            }
        }

        [Test]
        public void MortonInterleavesBits()
        {
            Assert.That(Morton.Encode3(new uint3(1, 0, 0)), Is.EqualTo(1UL));
            Assert.That(Morton.Encode3(new uint3(0, 1, 0)), Is.EqualTo(2UL));
            Assert.That(Morton.Encode3(new uint3(0, 0, 1)), Is.EqualTo(4UL));
            Assert.That(Morton.Encode3(new uint3(3, 3, 3)), Is.EqualTo(63UL));
            Assert.That(Morton.Encode2(new uint2(1, 1)), Is.EqualTo(3UL));
            Assert.That(Morton.Encode2(new uint2(2, 0)), Is.EqualTo(4UL));
        }

        [Test]
        public void AabbOperations()
        {
            var a = new Aabb(new float3(0f), new float3(2f));
            var b = new Aabb(new float3(1f), new float3(3f));
            Assert.That(a.Intersects(b));
            Assert.That(a.Intersection(b), Is.EqualTo(new Aabb(new float3(1f), new float3(2f))));
            Assert.That(Aabb.Empty.Encapsulate(new float3(5f)).Encapsulate(new float3(-1f)), Is.EqualTo(new Aabb(new float3(-1f), new float3(5f))));
            Assert.That(Aabb.Empty.IsValid, Is.False);
            Assert.That(a.DistanceSq(new float3(4f, 1f, 1f)), Is.EqualTo(4f));
            Assert.That(a.Contains(new float3(1f)));

            var i = new IntAabb(new int3(-2), new int3(1));
            Assert.That(i.Volume, Is.EqualTo(64));
            Assert.That(IntAabb.Empty.Size, Is.EqualTo(int3.zero));
            Assert.That(i.Contains(new int3(-2, 1, 0)));
        }

        [Test]
        public void ChunkCoordFromWorldHandlesNegatives()
        {
            Assert.That(ChunkCoord.FromWorld(new float3(-0.01f, 100f, 63.99f), 64f), Is.EqualTo(new ChunkCoord(-1, 0)));
            Assert.That(ChunkCoord.FromWorld(new float3(-64f, 0f, 64f), 64f), Is.EqualTo(new ChunkCoord(-1, 1)));
            Assert.That(new ChunkCoord(2, -3).WorldMin(64f), Is.EqualTo(new float2(128f, -192f)));
        }
    }
}
