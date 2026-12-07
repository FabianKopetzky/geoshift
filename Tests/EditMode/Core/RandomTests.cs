using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using NUnit.Framework;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Tests
{
    public class RandomTests
    {
        [Test]
        public void RngMatchesPcg32ReferenceSequence()
        {
            // pcg32_srandom(42, 54) from the PCG reference implementation (pcg-random.org).
            var rng = new Rng(42, 54);
            uint[] expected = { 0xa15c02b7u, 0x7b47f409u, 0xba1d3330u, 0x83d2f293u, 0xbfa4784bu, 0xcbed606eu };
            foreach (uint e in expected)
            {
                Assert.That(rng.NextUInt(), Is.EqualTo(e));
            }
        }

        [Test]
        public void RngIsDeterministicAndStreamsDiffer()
        {
            var a = new Rng(123, 1);
            var b = new Rng(123, 1);
            var c = new Rng(123, 2);
            int same = 0;
            for (int i = 0; i < 1000; i++)
            {
                uint va = a.NextUInt();
                Assert.That(b.NextUInt(), Is.EqualTo(va));
                if (c.NextUInt() == va)
                {
                    same++;
                }
            }

            Assert.That(same, Is.LessThan(3));
        }

        [Test]
        public void RngRanges()
        {
            var rng = new Rng(99);
            int[] buckets = new int[10];
            for (int i = 0; i < 100000; i++)
            {
                float f = rng.NextFloat();
                Assert.That(f, Is.GreaterThanOrEqualTo(0f).And.LessThan(1f));
                buckets[(int)(f * 10f)]++;

                int n = rng.NextInt(-5, 5);
                Assert.That(n, Is.InRange(-5, 4));

                float3 d = rng.NextDirection();
                Assert.That(math.length(d), Is.EqualTo(1f).Within(1e-5f));
                Assert.That(math.lengthsq(rng.NextInsideUnitSphere()), Is.LessThanOrEqualTo(1f));
            }

            foreach (int count in buckets)
            {
                Assert.That(count, Is.InRange(9500, 10500), "NextFloat is not uniform.");
            }
        }

        [Test]
        public void HashGoldenValues()
        {
            // Computed independently with a Python port of the same functions.
            Assert.That(Hash.Hash32(0u), Is.EqualTo(0x00000000u));
            Assert.That(Hash.Hash32(1u), Is.EqualTo(0x688990c0u));
            Assert.That(Hash.Hash32(0xdeadbeefu), Is.EqualTo(0xe628c683u));
            Assert.That(Hash.Hash32(-7, 3u), Is.EqualTo(0x55904c32u));
            Assert.That(Hash.Hash32(new int2(-1, 2), 0u), Is.EqualTo(0xb5526b79u));
            Assert.That(Hash.Hash32(new int3(0, 0, 0), 0u), Is.EqualTo(0x31b8da82u));
            Assert.That(Hash.Hash32(new int3(1, 2, 3), 42u), Is.EqualTo(0x488dacdfu));
            Assert.That(Hash.Hash32(new int3(-5, -6, -7), 1234u), Is.EqualTo(0xceb2556du));
            Assert.That(Hash.Combine(1u, 2u), Is.EqualTo(0x98c1ea4cu));
        }

        [Test]
        public void HashHasNoCollisionsOnANeighbourhoodAndIsUniform()
        {
            var seen = new HashSet<uint>();
            int[] buckets = new int[16];
            for (int z = -16; z < 16; z++)
            {
                for (int y = -16; y < 16; y++)
                {
                    for (int x = -16; x < 16; x++)
                    {
                        uint h = Hash.Hash32(new int3(x, y, z), 7u);
                        Assert.That(seen.Add(h), "Collision at " + new int3(x, y, z));
                        buckets[h >> 28]++;
                    }
                }
            }

            foreach (int count in buckets)
            {
                Assert.That(count, Is.InRange(1800, 2300));
            }
        }
    }
}
