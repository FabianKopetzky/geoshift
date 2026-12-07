using LowPolyWorldbuilder.Core;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Tests
{
    public class NoiseTests
    {
        private static readonly float3[] s_GoldenPoints =
        {
            new float3(0.5f, 0.25f, 0.125f),
            new float3(-3.7f, 12.1f, 0.9f),
            new float3(101.3f, -45.25f, 7.75f),
        };

        // Golden values captured from the managed implementation (Mono) once and frozen; Perlin values were
        // cross-checked against an independent Python port. They guard against
        // accidental changes of any noise function: terrain authored with a seed must never change shape.
        private static readonly float[] s_GoldenPerlin = { 0.0619135574f, -0.0906984359f, 0.0570907071f };
        private static readonly float[] s_GoldenFbm = { -0.01699875f, -0.06402524f, -0.0102033541f };
        private static readonly float[] s_GoldenRidged = { 0.84930414f, 0.863746345f, 0.869498551f };
        private static readonly float[] s_GoldenVoronoiF1 = { 0.6118176f, 0.204238951f, 0.469129026f };
        private static readonly float[] s_GoldenWarpX = { 0.590263844f, -3.51012325f, 101.178932f };

        private const uint Seed = 1337u;

        private static float[] Evaluate(System.Func<float3, float> f)
        {
            var values = new float[s_GoldenPoints.Length];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = f(s_GoldenPoints[i]);
            }

            return values;
        }

        [Test]
        public void GoldenValues()
        {
            float[] perlin = Evaluate(p => Noise.Perlin(p, Seed));
            float[] fbm = Evaluate(p => Noise.Fbm(p, Seed, 5));
            float[] ridged = Evaluate(p => Noise.Ridged(p, Seed, 5));
            float[] voronoi = Evaluate(p => Noise.Voronoi(p, Seed).F1);
            float[] warp = Evaluate(p => Noise.Warp(p, Seed, 4f, 0.1f).x);

            string actual = "Perlin " + Format(perlin) + "\nFbm " + Format(fbm) + "\nRidged " + Format(ridged) +
                            "\nVoronoi " + Format(voronoi) + "\nWarp " + Format(warp);
            AssertGolden(s_GoldenPerlin, perlin, actual);
            AssertGolden(s_GoldenFbm, fbm, actual);
            AssertGolden(s_GoldenRidged, ridged, actual);
            AssertGolden(s_GoldenVoronoiF1, voronoi, actual);
            AssertGolden(s_GoldenWarpX, warp, actual);
        }

        private static string Format(float[] values)
        {
            var parts = new string[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                parts[i] = values[i].ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f";
            }

            return string.Join(", ", parts);
        }

        private static void AssertGolden(float[] expected, float[] actual, string all)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.That(actual[i], Is.EqualTo(expected[i]).Within(1e-6f), "Actual values:\n" + all);
            }
        }

        [Test]
        public void SameSeedSameValueDifferentSeedDifferentValue()
        {
            var p = new float3(12.3f, 4.56f, -7.89f);
            Assert.That(Noise.Perlin(p, 5u), Is.EqualTo(Noise.Perlin(p, 5u)));
            Assert.That(Noise.Perlin(p, 5u), Is.Not.EqualTo(Noise.Perlin(p, 6u)));
            Assert.That(Noise.Voronoi(p, 5u).CellHash, Is.EqualTo(Noise.Voronoi(p, 5u).CellHash));
        }

        [Test]
        public void PerlinIsZeroOnLatticePoints()
        {
            for (int i = -5; i <= 5; i++)
            {
                Assert.That(Noise.Perlin(new float3(i, i * 2, -i), 3u), Is.EqualTo(0f));
            }
        }

        [Test]
        public void ValueRanges()
        {
            var rng = new Rng(11);
            float minPerlin = float.MaxValue, maxPerlin = float.MinValue;
            for (int i = 0; i < 50000; i++)
            {
                float3 p = rng.NextFloat3(new float3(-500f), new float3(500f));
                float perlin = Noise.Perlin(p, Seed);
                minPerlin = math.min(minPerlin, perlin);
                maxPerlin = math.max(maxPerlin, perlin);
                Assert.That(perlin, Is.InRange(-1.05f, 1.05f));
                Assert.That(Noise.Fbm(p, Seed), Is.InRange(-1.05f, 1.05f));
                Assert.That(Noise.Ridged(p, Seed), Is.InRange(0f, 1f));

                VoronoiResult v = Noise.Voronoi(p, Seed);
                Assert.That(v.F1, Is.InRange(0f, math.sqrt(3f)));
                Assert.That(v.F2, Is.GreaterThanOrEqualTo(v.F1));
            }

            // The noise must actually use its range, not hover around zero.
            Assert.That(minPerlin, Is.LessThan(-0.6f));
            Assert.That(maxPerlin, Is.GreaterThan(0.6f));
        }

        [Test]
        public void NoiseIsContinuous()
        {
            var rng = new Rng(3);
            for (int i = 0; i < 2000; i++)
            {
                float3 p = rng.NextFloat3(new float3(-50f), new float3(50f));
                float3 q = p + rng.NextDirection() * 1e-3f;
                Assert.That(math.abs(Noise.Perlin(p, Seed) - Noise.Perlin(q, Seed)), Is.LessThan(0.01f));
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct NoiseJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float3> Points;
            [WriteOnly] public NativeArray<float4> Results;
            public uint Seed;

            public void Execute(int index)
            {
                float3 p = Points[index];
                Results[index] = new float4(
                    Noise.Perlin(p, Seed),
                    Noise.Fbm(p, Seed, 5),
                    Noise.Voronoi(p, Seed).F1,
                    Noise.Warp(p, Seed, 4f, 0.1f).x);
            }
        }

        [Test]
        public void BurstResultsMatchManaged()
        {
            const int count = 4096;
            var points = new NativeArray<float3>(count, Allocator.TempJob);
            var results = new NativeArray<float4>(count, Allocator.TempJob);
            try
            {
                var rng = new Rng(21);
                for (int i = 0; i < count; i++)
                {
                    points[i] = rng.NextFloat3(new float3(-300f), new float3(300f));
                }

                new NoiseJob { Points = points, Results = results, Seed = Seed }.Schedule(count, 64).Complete();

                for (int i = 0; i < count; i++)
                {
                    float3 p = points[i];
                    float4 r = results[i];
                    Assert.That(r.x, Is.EqualTo(Noise.Perlin(p, Seed)).Within(1e-5f));
                    Assert.That(r.y, Is.EqualTo(Noise.Fbm(p, Seed, 5)).Within(1e-5f));
                    Assert.That(r.z, Is.EqualTo(Noise.Voronoi(p, Seed).F1).Within(1e-5f));
                    Assert.That(r.w, Is.EqualTo(Noise.Warp(p, Seed, 4f, 0.1f).x).Within(1e-4f));
                }
            }
            finally
            {
                points.Dispose();
                results.Dispose();
            }
        }
    }
}
