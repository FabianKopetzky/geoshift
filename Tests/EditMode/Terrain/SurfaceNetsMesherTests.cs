using System.Collections.Generic;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Tests
{
    public class SurfaceNetsMesherTests
    {
        private NativeScope _scope;
        private TerrainField _field;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("SurfaceNetsMesherTests");
            _field = new TerrainField(_scope, 1f);
        }

        [TearDown]
        public void TearDown()
        {
            _field.Dispose();
            _scope.AssertNoLeaks();
            _scope.Dispose();
        }

        private static MeshSettings Jittered(float jitter, bool rocky = false) => new MeshSettings
        {
            Jitter = jitter,
            Seed = 1234u,
            Rock = rocky ? new RockFacets { CellVoxels = 8f, Relief = 0.5f, Detail = 0.3f, Bevel = 0.35f, Seed = 77u } : default,
        };

        private IntAabb GenerateSphere(float3 center, float radius)
        {
            var sphere = new SphereFieldSource { Center = center, Radius = radius, Material = 2 };
            IntAabb bounds = sphere.BrickBounds(_field.VoxelSize, _field.BrickSize);
            FieldGenerator.Generate(_field, sphere, bounds);
            return bounds;
        }

        private IntAabb GenerateTorus()
        {
            var torus = new TorusFieldSource { Center = new float3(0.37f, 0.21f, -0.13f), MajorRadius = 14f, MinorRadius = 5f, Material = 3 };
            IntAabb bounds = torus.BrickBounds(_field.VoxelSize, _field.BrickSize);
            FieldGenerator.Generate(_field, torus, bounds);
            return bounds;
        }

        /// <summary>Every undirected edge is used by exactly two triangles, in opposite directions.</summary>
        private static void AssertWatertight(in MeshBuildResult mesh)
        {
            Assert.That(mesh.TriangleCount, Is.GreaterThan(0));
            var directed = new HashSet<long>();
            NativeArray<uint> indices = mesh.Indices.AsArray();
            int[] weld = TestFields.Weld(mesh);
            for (int t = 0; t < indices.Length; t += 3)
            {
                for (int e = 0; e < 3; e++)
                {
                    long a = weld[indices[t + e]];
                    long b = weld[indices[t + (e + 1) % 3]];
                    Assert.That(directed.Add((a << 32) | b), Is.True, $"Directed edge {a}->{b} used twice (bad winding or non-manifold).");
                }
            }

            foreach (long edge in directed)
            {
                long reverse = ((edge & 0xFFFFFFFFL) << 32) | (edge >> 32);
                Assert.That(directed.Contains(reverse), Is.True, "Open edge " + (edge >> 32) + "-" + (edge & 0xFFFFFFFFL));
            }
        }

        private static void AssertNoDegenerateTriangles(in MeshBuildResult mesh)
        {
            NativeArray<uint> indices = mesh.Indices.AsArray();
            for (int t = 0; t < indices.Length; t += 3)
            {
                float3 a = mesh.Vertices[(int)indices[t]].Position;
                float3 b = mesh.Vertices[(int)indices[t + 1]].Position;
                float3 c = mesh.Vertices[(int)indices[t + 2]].Position;
                Assert.That(math.length(math.cross(b - a, c - a)) * 0.5f, Is.GreaterThan(1e-6f), "Zero-area triangle " + t / 3);
            }
        }

        [Test]
        public void SphereIsWatertightWithOutwardWinding([Values(0f, 1f)] float jitter)
        {
            var center = new float3(0.3f, -0.4f, 0.2f);
            IntAabb bounds = GenerateSphere(center, 12f);
            MeshBuildResult mesh = SurfaceNetsMesher.Build(_field.Snapshot, bounds.Min, bounds.Max, Jittered(jitter), Allocator.TempJob);
            try
            {
                AssertWatertight(mesh);
                AssertNoDegenerateTriangles(mesh);
                NativeArray<uint> indices = mesh.Indices.AsArray();
                float maxRadiusError = 0f;
                for (int t = 0; t < indices.Length; t += 3)
                {
                    float3 a = mesh.Vertices[(int)indices[t]].Position + mesh.Origin;
                    float3 b = mesh.Vertices[(int)indices[t + 1]].Position + mesh.Origin;
                    float3 c = mesh.Vertices[(int)indices[t + 2]].Position + mesh.Origin;
                    float3 faceNormal = math.cross(b - a, c - a); // Unity: clockwise front faces
                    Assert.That(math.dot(faceNormal, (a + b + c) / 3f - center), Is.GreaterThan(0f), "Triangle faces inward");
                }

                for (int i = 0; i < mesh.Vertices.Length; i++)
                {
                    TerrainVertex v = mesh.Vertices[i];
                    float3 p = v.Position + mesh.Origin;
                    maxRadiusError = math.max(maxRadiusError, math.abs(math.distance(p, center) - 12f));
                    float3 expected = math.normalize(p - center);
                    Assert.That(math.dot(TerrainVertex.UnpackNormal(v.Normal), expected), Is.GreaterThan(0.97f), "Normal direction");
                    Assert.That(v.Materials & 0xFF, Is.EqualTo(2u), "Material copied from the voxels");
                }

                Assert.That(maxRadiusError, Is.LessThan(0.2f), "Vertices lie on the sphere (metres)");
            }
            finally
            {
                mesh.Dispose();
            }
        }

        [Test]
        public void TorusIsWatertight([Values(0f, 0.6f)] float jitter, [Values(false, true)] bool rocky)
        {
            IntAabb bounds = GenerateTorus();
            MeshBuildResult mesh = SurfaceNetsMesher.Build(_field.Snapshot, bounds.Min, bounds.Max, Jittered(jitter, rocky), Allocator.TempJob);
            try
            {
                AssertWatertight(mesh);
                AssertNoDegenerateTriangles(mesh);

                // Euler characteristic of a torus: V - E + F = 0.
                int faces = mesh.TriangleCount;
                int edges = faces * 3 / 2;
                Assert.That(mesh.Vertices.Length - edges + faces, Is.EqualTo(0));
            }
            finally
            {
                mesh.Dispose();
            }
        }

        [Test]
        public void BrickByBrickMatchesWholeRegion([Values(0f, 1f)] float jitter)
        {
            IntAabb bounds = GenerateTorus();
            MeshSettings settings = Jittered(jitter);
            MeshBuildResult whole = SurfaceNetsMesher.Build(_field.Snapshot, bounds.Min, bounds.Max, settings, Allocator.TempJob);
            MeshBuildResult piece = MeshBuildResult.Create(Allocator.TempJob);
            _positions.Clear();
            try
            {
                Dictionary<string, int> expected = TriangleKeys(whole);
                int pieceTriangles = 0;
                for (int z = bounds.Min.z; z <= bounds.Max.z; z++)
                {
                    for (int y = bounds.Min.y; y <= bounds.Max.y; y++)
                    {
                        for (int x = bounds.Min.x; x <= bounds.Max.x; x++)
                        {
                            var brick = new int3(x, y, z);
                            SurfaceNetsMesher.Build(_field.Snapshot, brick, brick, settings, ref piece);
                            pieceTriangles += piece.TriangleCount;
                            foreach (KeyValuePair<string, int> pair in TriangleKeys(piece))
                            {
                                bool found = expected.TryGetValue(pair.Key, out int count);
                                Assert.That(found && count >= pair.Value, Is.True,
                                    "Triangle of brick " + brick + (found ? " meshed more often than in the whole mesh: " : " not in the whole mesh: ") + pair.Key +
                                    " nearest whole triangle: " + Nearest(expected.Keys, pair.Key));
                                expected[pair.Key] = count - pair.Value;
                            }
                        }
                    }
                }

                Assert.That(pieceTriangles, Is.EqualTo(whole.TriangleCount), "Bricks together produce exactly the whole mesh.");
            }
            finally
            {
                whole.Dispose();
                piece.Dispose();
            }
        }

        private static string Nearest(IEnumerable<string> keys, string key)
        {
            string first = key.Split('|')[0];
            foreach (string k in keys)
            {
                if (k.Contains(first))
                {
                    return k;
                }
            }

            return "(none sharing a vertex)";
        }

        /// <summary>
        /// Triangles keyed by the cells of their vertices (each vertex lies inside its cell; 1 m voxels), rotated so
        /// the smallest key comes first. Vertex positions per cell are checked against <see cref="_positions"/>.
        /// </summary>
        private Dictionary<string, int> TriangleKeys(in MeshBuildResult mesh)
        {
            var keys = new Dictionary<string, int>();
            var corner = new string[3];
            NativeArray<uint> indices = mesh.Indices.AsArray();
            for (int t = 0; t < indices.Length; t += 3)
            {
                for (int i = 0; i < 3; i++)
                {
                    float3 p = mesh.Vertices[(int)indices[t + i]].Position + mesh.Origin;
                    int3 cell = (int3)math.floor(p);
                    corner[i] = cell.x + "," + cell.y + "," + cell.z;
                    if (_positions.TryGetValue(cell, out float3 known))
                    {
                        Assert.That(math.distance(known, p), Is.LessThan(1e-4f), "Vertex of cell " + cell + " differs between regions.");
                    }
                    else
                    {
                        _positions[cell] = p;
                    }
                }

                int first = 0;
                for (int i = 1; i < 3; i++)
                {
                    if (string.CompareOrdinal(corner[i], corner[first]) < 0)
                    {
                        first = i;
                    }
                }

                string key = corner[first] + "|" + corner[(first + 1) % 3] + "|" + corner[(first + 2) % 3];
                keys.TryGetValue(key, out int n);
                keys[key] = n + 1;
            }

            return keys;
        }

        private readonly Dictionary<int3, float3> _positions = new Dictionary<int3, float3>();

        [Test]
        public void EmptyAndSolidRegionsProduceNothing()
        {
            MeshBuildResult mesh = SurfaceNetsMesher.Build(_field.Snapshot, new int3(-2), new int3(2), MeshSettings.Default, Allocator.TempJob);
            try
            {
                Assert.That(mesh.IsEmpty);
                Assert.That(mesh.Vertices.Length, Is.EqualTo(0));
                for (int x = -1; x <= 1; x++)
                {
                    for (int y = -1; y <= 1; y++)
                    {
                        for (int z = -1; z <= 1; z++)
                        {
                            _field.SetBrickUniform(new int3(x, y, z), FieldConstants.Solid(1));
                        }
                    }
                }

                SurfaceNetsMesher.Build(_field.Snapshot, int3.zero, int3.zero, MeshSettings.Default, ref mesh);
                Assert.That(mesh.IsEmpty, "The inside of a solid block has no surface.");
            }
            finally
            {
                mesh.Dispose();
            }
        }

        [Test]
        public void FlatGroundOnImplicitGroundFacesUp()
        {
            using (var scope = new NativeScope("Flat"))
            {
                // Ground below brick 0; a flat surface at y = 3.4 written into brick row 0.
                var field = new TerrainField(scope, 1f, FieldConstants.BrickShift, 64, groundBrickY: 0, groundMaterial: 1);
                MeshBuildResult mesh = MeshBuildResult.Create(Allocator.TempJob);
                try
                {
                    int s = field.BrickSize;
                    for (int x = -s; x < 2 * s; x++)
                    {
                        for (int z = -s; z < 2 * s; z++)
                        {
                            for (int y = 0; y < s; y++)
                            {
                                field.SetVoxel(new int3(x, y, z), Voxel.FromDistance(y - 3.4f, 1));
                            }
                        }
                    }

                    field.CommitEdits();
                    SurfaceNetsMesher.Build(field.Snapshot, new int3(0, -1, 0), new int3(0, 1, 0), MeshSettings.Default, ref mesh);
                    Assert.That(mesh.TriangleCount, Is.EqualTo(2 * s * s), "One quad per voxel column, no underside or walls.");
                    for (int i = 0; i < mesh.Vertices.Length; i++)
                    {
                        TerrainVertex v = mesh.Vertices[i];
                        Assert.That(v.Position.y + mesh.Origin.y, Is.EqualTo(3.4f).Within(1e-3f));
                        Assert.That(TerrainVertex.UnpackNormal(v.Normal).y, Is.GreaterThan(0.99f));
                    }
                }
                finally
                {
                    mesh.Dispose();
                    field.Dispose();
                }

                scope.AssertNoLeaks();
            }
        }

        [Test]
        public void JitterIsDeterministicAndChangesTheMesh()
        {
            IntAabb bounds = GenerateSphere(float3.zero, 10f);
            MeshBuildResult a = SurfaceNetsMesher.Build(_field.Snapshot, bounds.Min, bounds.Max, Jittered(1f), Allocator.TempJob);
            MeshBuildResult b = SurfaceNetsMesher.Build(_field.Snapshot, bounds.Min, bounds.Max, Jittered(1f), Allocator.TempJob);
            MeshBuildResult plain = SurfaceNetsMesher.Build(_field.Snapshot, bounds.Min, bounds.Max, MeshSettings.Default, Allocator.TempJob);
            try
            {
                Assert.That(a.Vertices.Length, Is.EqualTo(plain.Vertices.Length));
                float moved = 0f;
                for (int i = 0; i < a.Vertices.Length; i++)
                {
                    Assert.That(a.Vertices[i].Position, Is.EqualTo(b.Vertices[i].Position));
                    moved = math.max(moved, math.distance(a.Vertices[i].Position, plain.Vertices[i].Position));
                }

                Assert.That(moved, Is.GreaterThan(0.1f), "Jitter moves vertices.");
            }
            finally
            {
                a.Dispose();
                b.Dispose();
                plain.Dispose();
            }
        }

        [Test]
        public void UploaderFillsUnityMesh()
        {
            IntAabb bounds = GenerateSphere(float3.zero, 6f);
            MeshBuildResult result = SurfaceNetsMesher.Build(_field.Snapshot, bounds.Min, bounds.Max, MeshSettings.Default, Allocator.TempJob);
            var mesh = new Mesh();
            try
            {
                new MeshUploader().Upload(result, mesh);
                Assert.That(mesh.vertexCount, Is.EqualTo(result.Vertices.Length));
                Assert.That(mesh.indexFormat, Is.EqualTo(IndexFormat.UInt16));
                Assert.That(mesh.GetIndexCount(0), Is.EqualTo((uint)result.Indices.Length));
                Assert.That(mesh.GetVertexAttributeFormat(VertexAttribute.Normal), Is.EqualTo(VertexAttributeFormat.SNorm8));
                Assert.That(mesh.GetVertexAttributeFormat(VertexAttribute.Color), Is.EqualTo(VertexAttributeFormat.UNorm8));
                Assert.That(mesh.bounds.size.x, Is.EqualTo(12f).Within(0.5f));
                Assert.That(mesh.vertexBufferCount, Is.EqualTo(1));
                Assert.That(mesh.GetVertexBufferStride(0), Is.EqualTo(24)); // 20 + the second material word (T-42 follow-up)
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                result.Dispose();
            }
        }

        [Test]
        public void MeshingOneDenseBrickIsFast([Values(false, true)] bool rocky)
        {
            SyntheticTerrainSource source = SyntheticTerrainSource.Create(20261207u, 128f, 2, Allocator.Persistent);
            source.SolidGround = true;
            source.GroundY = -8f;
            var field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 4096,
                source.GroundBrickY(1f, FieldConstants.BrickSize), SyntheticTerrainSource.RockMaterial);
            MeshBuildResult result = MeshBuildResult.Create(Allocator.TempJob);
            var bricks = new NativeList<int3>(Allocator.Temp);
            try
            {
                FieldGenerator.Generate(field, source, source.BrickBounds(1f, field.BrickSize));
                field.GetBrickCoords(bricks);
                var dense = new List<int3>();
                foreach (int3 b in bricks)
                {
                    if (field.GetBrickState(b) == BrickState.Dense && math.abs(b.x) < 12 && math.abs(b.z) < 12)
                    {
                        dense.Add(b);
                    }
                }

                Assert.That(dense.Count, Is.GreaterThan(50));
                MeshSettings settings = Jittered(0.5f, rocky);
                SurfaceNetsMesher.Build(field.Snapshot, dense[0], dense[0], settings, ref result); // warm up
                long triangles = 0;
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < dense.Count; i++)
                {
                    SurfaceNetsMesher.Build(field.Snapshot, dense[i], dense[i], settings, ref result);
                    triangles += result.TriangleCount;
                }

                double ms = sw.Elapsed.TotalMilliseconds / dense.Count;
                UnityEngine.Debug.Log($"[Geoshift] Surface Nets{(rocky ? " (Rocky)" : "")}: {ms:F4} ms per dense {field.BrickSize}³ brick, " +
                                      $"{triangles / (double)dense.Count:F0} triangles on average ({dense.Count} bricks).");
                Assert.That(triangles, Is.GreaterThan(0));
                Assert.That(ms, Is.LessThan(rocky ? 1.5 : 0.5), "Milliseconds per dense brick");
            }
            finally
            {
                bricks.Dispose();
                result.Dispose();
                field.Dispose();
                source.Dispose();
            }
        }
    }
}
