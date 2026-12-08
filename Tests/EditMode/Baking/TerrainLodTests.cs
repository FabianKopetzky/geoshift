using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Lod;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-19: terrain LOD meshes, skirts at LOD seams, the LOD policy and the triangle budget.</summary>
    public class TerrainLodTests
    {
        private readonly Dictionary<(int2, int, float), (List<Tri> tris, List<float3> boundary)> _bakes =
            new Dictionary<(int2, int, float), (List<Tri>, List<float3>)>();

        /// <summary>
        /// A border between two chunks, seen in mapped coordinates where it is the plane x = <see cref="Border"/> and runs
        /// from z = <see cref="AlongMin"/> for one chunk length (borders along X are mirrored onto it, Swap).
        /// </summary>
        private struct Seam
        {
            public int2 A, B;
            public float Border, AlongMin;
            public bool Swap;

            public static Seam Between(int2 a, bool alongZ)
            {
                return alongZ
                    ? new Seam { A = a, B = a + new int2(1, 0), Border = (a.x + 1) * 64f, AlongMin = a.y * 64f, Swap = false }
                    : new Seam { A = a, B = a + new int2(0, 1), Border = (a.y + 1) * 64f, AlongMin = a.x * 64f, Swap = true };
            }

            public int2 Step => Swap ? new int2(1, 0) : new int2(0, 1);

            public float3 Map(float3 p) => Swap ? new float3(p.z, p.y, p.x) : p;
        }
        private NativeScope _scope;
        private TerrainField _field;
        private TileExtent _extent;
        private ChunkGrid _grid;

        private struct Tri
        {
            public float3 A, B, C;
            public bool Skirt;
        }

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _scope = new NativeScope("T19Test");
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(16u, 260f, 0, Allocator.Persistent);
            source.SolidGround = true;
            source.GroundY = -8f;
            source.HillAmplitude = 30f;
            source.HillWavelength = 50f; // steep relief across the chunk borders (the default 600 m is nearly flat there)
            _field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1 << 15, source.GroundBrickY(1f, FieldConstants.BrickSize),
                SyntheticTerrainSource.RockMaterial);
            try
            {
                FieldGenerator.Generate(_field, source, source.BrickBounds(1f, _field.BrickSize));
            }
            finally
            {
                source.Dispose();
            }

            _extent = TileExtent.Create(16, Allocator.Persistent);
            for (int z = -2; z <= 1; z++)
            {
                for (int x = -2; x <= 1; x++)
                {
                    _extent.Tiles.Add(new int2(x, z));
                }
            }

            _grid = new ChunkGrid(1f, FieldConstants.BrickShift, 64f);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            _extent.Dispose();
            _field.Dispose();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        /// <summary>Bakes one chunk at a LOD and returns its world-space triangles (surface and skirts).</summary>
        private unsafe List<Tri> BakeChunk(int2 chunk, int lod, out ChunkBakeStats stats, List<float3> boundary = null, float flareCells = 1f)
        {
            var result = new List<Tri>();
            TerrainBakeSettings settings = TerrainBakeSettings.Create(_grid, 0.5f, 5u, lod);
            settings.SkirtFlareCells = flareCells;
            using (var baker = new TerrainChunkBaker(settings, 1))
            using (NativeParallelHashMap<int2, ChunkSummary> summaries = TerrainChunkBaker.SummarizeChunks(_field, _grid, Allocator.TempJob,
                       TerrainBakeSettings.PadBricksFor(lod, _grid.BrickSize)))
            {
                baker.Schedule(0, _field.Snapshot, _extent, chunk, summaries[chunk]);
                NativeArray<byte> packed = baker.Complete(0, out stats);
                Assert.That(packed.Length, Is.GreaterThan(0), $"chunk {chunk} LOD{lod} has a surface");
                var raw = new NativeArray<byte>(stats.RawBytes + 8, Allocator.Temp);
                TerrainChunkMesh mesh = TerrainChunkMesh.Create(Allocator.Temp);
                try
                {
                    int n = Lz4.Decompress((byte*)packed.GetUnsafeReadOnlyPtr(), packed.Length, (byte*)raw.GetUnsafePtr(), raw.Length);
                    Assert.That(n, Is.EqualTo(stats.RawBytes));
                    Assert.That(TerrainBlob.Decode((byte*)raw.GetUnsafePtr(), n, ref mesh), Is.True);
                    for (int s = 0; s < mesh.Sections.Length; s++)
                    {
                        TerrainSectionInfo info = mesh.Sections[s];
                        float3 origin = _grid.SectionOrigin(new ChunkCoord(chunk), info.SectionY);
                        int total = info.IndexCount + info.SkirtIndexCount;
                        for (int i = 0; i < total; i += 3)
                        {
                            float3 a = origin + mesh.Vertices[info.VertexStart + Index(mesh, info, i)].Position;
                            float3 b = origin + mesh.Vertices[info.VertexStart + Index(mesh, info, i + 1)].Position;
                            float3 c = origin + mesh.Vertices[info.VertexStart + Index(mesh, info, i + 2)].Position;
                            bool skirt = i >= info.IndexCount;
                            result.Add(new Tri { A = a, B = b, C = c, Skirt = skirt });
                            if (skirt && boundary != null && (i - info.IndexCount) % 6 == 0)
                            {
                                boundary.Add(a); // (b, a, a') : the first two corners of a skirt quad are on the open edge
                                boundary.Add(b);
                            }
                        }
                    }
                }
                finally
                {
                    raw.Dispose();
                    mesh.Dispose();
                }
            }

            return result;
        }

        /// <summary>A baked chunk (cached), with the border vertices of its skirts.</summary>
        private (List<Tri> tris, List<float3> boundary) Baked(int2 chunk, int lod, float flare)
        {
            if (!_bakes.TryGetValue((chunk, lod, flare), out var baked))
            {
                var boundary = new List<float3>();
                baked = (BakeChunk(chunk, lod, out _, boundary, flare), boundary);
                _bakes[(chunk, lod, flare)] = baked;
            }

            return baked;
        }

        private static int Index(TerrainChunkMesh mesh, TerrainSectionInfo info, int i) =>
            info.Wide ? (int)mesh.Indices32[info.IndexStart + i] : mesh.Indices16[info.IndexStart + i];

        [Test]
        public void LodMeshesFollowTheSurfaceWithFewerTriangles()
        {
            int previous = int.MaxValue;
            for (int lod = 0; lod <= 3; lod++)
            {
                List<Tri> tris = BakeChunk(new int2(0, 0), lod, out ChunkBakeStats stats);
                float cell = 1 << lod;
                float worst = 0f;
                foreach (Tri t in tris)
                {
                    if (t.Skirt)
                    {
                        continue;
                    }

                    float3 c = (t.A + t.B + t.C) / 3f;
                    if (c.x < 1f || c.x > 63f || c.z < 1f || c.z > 63f)
                    {
                        continue;
                    }

                    float h = TestFields.Height(_field, (int)math.round(c.x), (int)math.round(c.z), 80f);
                    worst = math.max(worst, math.abs(c.y - h));
                }

                Debug.Log($"T-19 LOD{lod}: {stats.Triangles} triangles, {stats.SkirtTriangles} skirt triangles, {stats.Vertices} vertices, " +
                          $"{stats.CompressedBytes} bytes, worst height error {worst:0.00} m");
                Assert.That(worst, Is.LessThan(1f + cell), $"LOD{lod} follows the surface");
                Assert.That(stats.Triangles, Is.LessThan(previous * 0.4f), $"LOD{lod} has about a quarter of the triangles of the level before");
                Assert.That(stats.SkirtTriangles, Is.LessThan(stats.Triangles * 0.5f + 64), $"LOD{lod} skirts are a small overhead");
                previous = stats.Triangles;
            }
        }

        [Test]
        public void SkirtsCloseEveryLodSeam()
        {
            // Rays aimed along the border strip (where the two surfaces end) from both sides, low to nearly vertical,
            // across and almost along the border. Each pair is checked three ways: without skirts and with straight
            // skirts (controls: both must leak somewhere), and with the flared skirts that ship (must never leak).
            int[,] pairs = { { 0, 0 }, { 0, 1 }, { 1, 0 }, { 1, 1 }, { 1, 2 }, { 2, 1 }, { 2, 3 }, { 3, 2 }, { 0, 2 } };
            int leakNone = 0, leakStraight = 0;
            var problems = new List<string>();
            var report = new System.Text.StringBuilder("T-19 LOD seams (chunk (0,0) LOD a | chunk (1,0) LOD b):\n");
            for (int p = 0; p < pairs.GetLength(0); p++)
            {
                int la = pairs[p, 0], lb = pairs[p, 1];
                Seam seam = Seam.Between(new int2(0, 0), true);
                List<Tri> flared = Strip(seam, la, lb, 1f, out float gapA, out float gapB);
                List<Tri> straight = Strip(seam, la, lb, 0f, out _, out _);
                float cell = 1 << math.max(la, lb);
                NativeArray<float3> origins = default, directions = default;
                try
                {
                    BuildSeamRays(seam, cell, 0.5f, out origins, out directions);
                    int withFlare = CountLeaks(flared, true, origins, directions);
                    int withStraight = CountLeaks(straight, true, origins, directions);
                    int without = CountLeaks(flared, false, origins, directions);
                    report.AppendLine($"  LOD{la}|LOD{lb}: gap {gapA:0.00} m / {gapB:0.00} m, {origins.Length} rays; see-through without skirts {without}, " +
                                      $"straight skirts {withStraight}, flared skirts {withFlare}");
                    if (la != lb)
                    {
                        leakNone += without;
                        leakStraight += withStraight;
                    }

                    if (withFlare > 0)
                    {
                        problems.Add($"LOD{la}|LOD{lb}: {withFlare} rays saw through the flared skirts");
                    }
                }
                finally
                {
                    origins.Dispose();
                    directions.Dispose();
                }

                float depth = TerrainBakeSettings.SkirtDepthCells;
                if (math.abs(la - lb) <= 1 && (gapA >= depth * (1 << la) || gapB >= depth * (1 << lb)))
                {
                    problems.Add($"LOD{la}|LOD{lb}: gap beyond the skirt depth");
                }
            }

            Debug.Log(report.ToString());
            Assert.That(problems, Is.Empty);
            Assert.That(leakNone, Is.GreaterThan(0), "control: without skirts the rays find cracks between different LODs");
            Assert.That(leakStraight, Is.GreaterThan(0), "control: straight skirts leave slots the rays find");
        }

        [Test]
        public void EveryAdjacentChunkPairIsClosedAtEveryNeighbouringLodPair()
        {
            // All 24 borders inside a 4 × 4 chunk block, along X and Z, for every pair of levels a ring change can put
            // side by side (at most one level apart): no ray sees through and the gap stays within the skirt depth.
            int runs = 0, rays = 0;
            float worstGap = 0f;
            var problems = new List<string>();
            for (int cz = -2; cz <= 1; cz++)
            {
                for (int cx = -2; cx <= 1; cx++)
                {
                    for (int axis = 0; axis < 2; axis++)
                    {
                        if ((axis == 0 && cx == 1) || (axis == 1 && cz == 1))
                        {
                            continue;
                        }

                        Seam seam = Seam.Between(new int2(cx, cz), axis == 0);
                        for (int la = 0; la < 4; la++)
                        {
                            for (int lb = math.max(0, la - 1); lb <= math.min(3, la + 1); lb++)
                            {
                                List<Tri> strip = Strip(seam, la, lb, 1f, out float gapA, out float gapB);
                                NativeArray<float3> origins = default, directions = default;
                                try
                                {
                                    BuildSeamRays(seam, 1 << math.max(la, lb), 2f, out origins, out directions);
                                    int leaks = CountLeaks(strip, true, origins, directions);
                                    rays += origins.Length;
                                    runs++;
                                    string name = $"{seam.A}-{seam.B} LOD{la}|LOD{lb}";
                                    if (leaks > 0)
                                    {
                                        problems.Add($"{name}: {leaks} rays saw through");
                                    }

                                    float depth = TerrainBakeSettings.SkirtDepthCells;
                                    if (gapA >= depth * (1 << la) || gapB >= depth * (1 << lb))
                                    {
                                        problems.Add($"{name}: gap {gapA:0.00} / {gapB:0.00} m beyond the skirt depth");
                                    }

                                    worstGap = math.max(worstGap, math.max(gapA, gapB));
                                }
                                finally
                                {
                                    origins.Dispose();
                                    directions.Dispose();
                                }
                            }
                        }
                    }
                }
            }

            Debug.Log($"T-19 every adjacent pair: {runs} border/LOD combinations, {rays:N0} rays, worst gap {worstGap:0.00} m, {problems.Count} problems");
            Assert.That(problems, Is.Empty);
            Assert.That(runs, Is.EqualTo(24 * 10));
        }

        /// <summary>
        /// The triangles of both chunks near the border plus the chunks before and after along it (so rays near the ends
        /// of the border still find terrain), in mapped coordinates; and the gap metric: the largest distance from an open
        /// border vertex of one chunk to the other chunk's surface.
        /// </summary>
        private List<Tri> Strip(Seam seam, int la, int lb, float flare, out float gapA, out float gapB)
        {
            var a = Baked(seam.A, la, flare);
            var b = Baked(seam.B, lb, flare);
            var strip = new List<Tri>();
            void Add(List<Tri> tris)
            {
                foreach (Tri t in tris)
                {
                    var m = new Tri { A = seam.Map(t.A), B = seam.Map(seam.Swap ? t.C : t.B), C = seam.Map(seam.Swap ? t.B : t.C), Skirt = t.Skirt };
                    float min = math.min(m.A.x, math.min(m.B.x, m.C.x));
                    float max = math.max(m.A.x, math.max(m.B.x, m.C.x));
                    if (max > seam.Border - 44f && min < seam.Border + 44f) // the rays reach 40 m from the border
                    {
                        strip.Add(m);
                    }
                }
            }

            Add(a.tris);
            int countA = strip.Count;
            Add(b.tris);
            var stripA = strip.GetRange(0, countA);
            var stripB = strip.GetRange(countA, strip.Count - countA);
            Add(Baked(seam.A - seam.Step, la, flare).tris);
            Add(Baked(seam.B - seam.Step, lb, flare).tris);
            Add(Baked(seam.A + seam.Step, la, flare).tris);
            Add(Baked(seam.B + seam.Step, lb, flare).tris);
            gapA = Gap(seam, a.boundary, stripB, 1 << la);
            gapB = Gap(seam, b.boundary, stripA, 1 << lb);
            return strip;
        }

        /// <summary>
        /// Rays at points along the border strip (the last cell of the coarser level before the border and a little
        /// beyond), at the surface height, from both sides; off the integer lattice, where diagonal mesh edges pass exactly
        /// through points and a ray could slip between two triangles numerically.
        /// </summary>
        private void BuildSeamRays(Seam seam, float cell, float step, out NativeArray<float3> origins, out NativeArray<float3> directions)
        {
            float[] elevations = { 12f, 30f, 55f, 75f, 88f };
            float[] azimuths = { -88f, -80f, -35f, 0f, 35f, 80f, 88f };
            float[] across = { 0.137f, -0.21f * cell, -0.5f * cell, -0.79f * cell, -0.97f * cell };
            var o = new List<float3>();
            var d = new List<float3>();
            for (float z = seam.AlongMin + 0.371f; z < seam.AlongMin + 64f; z += step)
            {
                foreach (float dx in across)
                {
                    float x = seam.Border + dx;
                    float3 world = seam.Map(new float3(x, 0f, z));
                    float h = TestFields.Height(_field, (int)math.floor(world.x), (int)math.floor(world.z), 80f);
                    var target = new float3(x, h, z);
                    for (int side = -1; side <= 1; side += 2)
                    {
                        foreach (float el in elevations)
                        {
                            foreach (float az in azimuths)
                            {
                                float e = math.radians(el), r = math.radians(az);
                                var dir = math.normalize(new float3(side * math.cos(r) * math.cos(e), -math.sin(e), math.sin(r) * math.cos(e)));
                                float3 origin = target - dir * 40f;
                                float3 column = seam.Map(origin);
                                if (origin.y < TestFields.Height(_field, (int)math.floor(column.x), (int)math.floor(column.z), 80f) + 1f)
                                {
                                    continue; // starts inside a hill: its first hit would be a back face
                                }

                                o.Add(origin);
                                d.Add(dir);
                            }
                        }
                    }
                }
            }

            origins = new NativeArray<float3>(o.ToArray(), Allocator.TempJob);
            directions = new NativeArray<float3>(d.ToArray(), Allocator.TempJob);
        }

        /// <summary>Rays whose first hit is not a front face (through a crack they enter the solid and hit a back face or nothing).</summary>
        private static int CountLeaks(List<Tri> tris, bool skirts, NativeArray<float3> origins, NativeArray<float3> directions)
        {
            var triangles = new NativeList<float3x3>(tris.Count, Allocator.TempJob);
            foreach (Tri t in tris)
            {
                if (skirts || !t.Skirt)
                {
                    triangles.Add(new float3x3(t.A, t.B, t.C));
                }
            }

            var leaks = new NativeArray<int>(origins.Length, Allocator.TempJob);
            try
            {
                new SeamRayJob { Triangles = triangles.AsArray(), Origins = origins, Directions = directions, Leak = leaks }.Schedule(origins.Length, 64).Complete();
                int count = 0;
                for (int i = 0; i < leaks.Length; i++)
                {
                    count += leaks[i];
                }

                return count;
            }
            finally
            {
                triangles.Dispose();
                leaks.Dispose();
            }
        }

        [BurstCompile]
        private struct SeamRayJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float3x3> Triangles;
            [ReadOnly] public NativeArray<float3> Origins;
            [ReadOnly] public NativeArray<float3> Directions;
            public NativeArray<int> Leak;

            public void Execute(int index)
            {
                // A real crack lets a patch of rays through; a ray that slips numerically between two triangles sharing
                // an edge does not survive a 1 mm shift. Only leaks that persist under two shifts count.
                float3 origin = Origins[index], dir = Directions[index];
                Leak[index] = Leaks(origin, dir) && Leaks(origin + new float3(0.0011f, 0f, 0.0007f), dir) &&
                              Leaks(origin + new float3(-0.0006f, 0f, -0.0013f), dir)
                    ? 1
                    : 0;
            }

            private bool Leaks(float3 origin, float3 dir)
            {
                float best = float.MaxValue, facing = 0f;
                for (int i = 0; i < Triangles.Length; i++)
                {
                    float3x3 t = Triangles[i];
                    float3 e1 = t.c1 - t.c0, e2 = t.c2 - t.c0;
                    float3 pv = math.cross(dir, e2);
                    float det = math.dot(e1, pv);
                    if (math.abs(det) < 1e-9f)
                    {
                        continue;
                    }

                    float inv = 1f / det;
                    float3 tv = origin - t.c0;
                    float u = math.dot(tv, pv) * inv;
                    if (u < 0f || u > 1f)
                    {
                        continue;
                    }

                    float3 qv = math.cross(tv, e1);
                    float v = math.dot(dir, qv) * inv;
                    if (v < 0f || u + v > 1f)
                    {
                        continue;
                    }

                    float d = math.dot(e2, qv) * inv;
                    if (d > 1e-4f && d < best)
                    {
                        best = d;
                        facing = math.dot(math.cross(e1, e2), dir);
                    }
                }

                // Surface triangles are wound so that cross(B - A, C - A) points into the air.
                return !(best < float.MaxValue && facing < 0f);
            }
        }

        private static float Gap(Seam seam, List<float3> boundary, List<Tri> other, float cell)
        {
            float worst = 0f;
            foreach (float3 world in boundary)
            {
                float3 p = seam.Map(world);
                if (p.x < seam.Border - cell - 0.01f || p.x > seam.Border + 0.01f || p.z < seam.AlongMin + cell + 0.5f || p.z > seam.AlongMin + 64f - cell - 0.5f)
                {
                    continue; // only the last cell column at the shared border, away from the chunk corners
                }

                float best = float.MaxValue;
                foreach (Tri t in other)
                {
                    if (!t.Skirt)
                    {
                        best = math.min(best, math.distancesq(p, ClosestPoint(p, t.A, t.B, t.C)));
                    }
                }

                worst = math.max(worst, math.sqrt(best));
            }

            return worst;
        }

        private static float3 ClosestPoint(float3 p, float3 a, float3 b, float3 c)
        {
            // Ericson, Real-Time Collision Detection 5.1.5.
            float3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = math.dot(ab, ap), d2 = math.dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;
            float3 bp = p - b;
            float d3 = math.dot(ab, bp), d4 = math.dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
            float3 cp = p - c;
            float d5 = math.dot(ab, cp), d6 = math.dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
            float denom = 1f / (va + vb + vc);
            return a + ab * (vb * denom) + ac * (vc * denom);
        }

        [Test]
        public void SurfaceTrianglesFaceTheAir()
        {
            // Precondition of the ray test: on rolling hills nearly all surface triangles face up.
            List<Tri> tris = BakeChunk(new int2(0, 0), 1, out _);
            int up = 0, surface = 0;
            foreach (Tri t in tris)
            {
                if (!t.Skirt)
                {
                    surface++;
                    up += math.cross(t.B - t.A, t.C - t.A).y > 0f ? 1 : 0;
                }
            }

            Assert.That(up, Is.GreaterThan(surface * 0.95f));
        }

        [Test]
        public void PolicySelectsRingsWithHysteresisAndNeighboursDifferByOneLevel()
        {
            LodPolicy policy = LodPolicy.Default;
            Assert.That(policy.Select(0f, -1, 4), Is.EqualTo(0));
            Assert.That(policy.Select(149f, -1, 4), Is.EqualTo(0));
            Assert.That(policy.Select(151f, -1, 4), Is.EqualTo(1));
            Assert.That(policy.Select(800f, -1, 4), Is.EqualTo(3));
            Assert.That(policy.Select(5000f, -1, 4), Is.EqualTo(3), "the last baked level covers everything beyond");
            Assert.That(policy.Select(5000f, -1, 1), Is.EqualTo(0), "one level: always LOD0");

            // Hysteresis: a chunk at LOD0 stays until 150 + 16 m; at LOD1 it stays down to 150 - 16 m.
            Assert.That(policy.Select(160f, 0, 4), Is.EqualTo(0));
            Assert.That(policy.Select(167f, 0, 4), Is.EqualTo(1));
            Assert.That(policy.Select(140f, 1, 4), Is.EqualTo(1));
            Assert.That(policy.Select(133f, 1, 4), Is.EqualTo(0));
            Assert.That(policy.Select(800f, 0, 4), Is.EqualTo(3), "large jumps go straight to the target");

            policy.Bias = 2f;
            Assert.That(policy.Select(200f, -1, 4), Is.EqualTo(0), "bias 2 keeps detail twice as far");

            // Neighbouring 64 m chunks around any viewer position differ by at most one level (seams need only one skirt step).
            policy = LodPolicy.Default;
            var grid = new ChunkGrid(1f, FieldConstants.BrickShift, 64f);
            var viewers = new[] { new float2(0f, 0f), new float2(31f, 17f), new float2(-63.5f, 200f) };
            foreach (float2 viewer in viewers)
            {
                for (int z = -30; z < 30; z++)
                {
                    for (int x = -30; x < 30; x++)
                    {
                        int l = policy.Select(grid.DistanceToChunk(viewer, new ChunkCoord(x, z)), -1, 6);
                        int r = policy.Select(grid.DistanceToChunk(viewer, new ChunkCoord(x + 1, z)), -1, 6);
                        int u = policy.Select(grid.DistanceToChunk(viewer, new ChunkCoord(x, z + 1)), -1, 6);
                        Assert.That(math.abs(l - r), Is.LessThanOrEqualTo(1));
                        Assert.That(math.abs(l - u), Is.LessThanOrEqualTo(1));
                    }
                }
            }
        }

        [Test]
        public void VisibleTerrainStaysWithinTheTriangleBudget()
        {
            // NF-P02: at most 1.5 M visible terrain triangles. Estimate: triangles per chunk at each LOD (this hilly field,
            // with skirts) times the chunks of each ring within the default 1,500 m visual radius around the viewer.
            var perChunk = new float[4];
            for (int lod = 0; lod < 4; lod++)
            {
                float sum = 0f;
                var samples = new[] { new int2(0, 0), new int2(-1, 0), new int2(0, -1), new int2(-2, 1) };
                foreach (int2 c in samples)
                {
                    BakeChunk(c, lod, out ChunkBakeStats stats);
                    sum += stats.Triangles + stats.SkirtTriangles;
                }

                perChunk[lod] = sum / samples.Length;
            }

            LodPolicy policy = LodPolicy.Default;
            var rings = new int[4];
            double total = 0;
            for (int z = -24; z < 24; z++)
            {
                for (int x = -24; x < 24; x++)
                {
                    float d = _grid.DistanceToChunk(new float2(32f, 32f), new ChunkCoord(x, z));
                    if (d > 1500f)
                    {
                        continue;
                    }

                    int lod = policy.Select(d, -1, 4);
                    rings[lod]++;
                    total += perChunk[lod];
                }
            }

            var report = new System.Text.StringBuilder("T-19 triangle budget within 1,500 m (4 levels):\n");
            for (int lod = 0; lod < 4; lod++)
            {
                report.AppendLine($"  LOD{lod}: {rings[lod]} chunks x {perChunk[lod]:0} = {rings[lod] * perChunk[lod]:0} triangles");
            }

            report.Append($"  total {total:0} (budget 1,500,000)");
            Debug.Log(report.ToString());
            Assert.That(total, Is.LessThan(1500000));
        }
    }
}
