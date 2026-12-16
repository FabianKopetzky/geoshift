using System.Collections.Generic;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>The Rocky shading style: the chiseled mesh it produces.</summary>
    public class RockFacetsTests
    {
        private static RockFacets Rock(float detail = 0.5f) =>
            new RockFacets { CellVoxels = 8f, Relief = 0.5f, Detail = detail, Bevel = 0.35f, Seed = 99u };

        [Test]
        public void AssetEnablesRockOnlyInTheRockyStyle()
        {
            Assert.That(default(RockFacets).IsEnabled, Is.False);
            var asset = ScriptableObject.CreateInstance<WorldAsset>();
            try
            {
                asset.ShadingStyle = ShadingStyle.Faceted;
                Assert.That(asset.RockFacets.IsEnabled, Is.False, "Only the Rocky style chisels");
                Assert.That(asset.CreateMeshSettings().Rock.IsEnabled, Is.False);
                asset.ShadingStyle = ShadingStyle.Rocky;
                asset.RockFacetSize = 8f;
                Assert.That(asset.RockFacets.IsEnabled, Is.True);
                Assert.That(asset.RockFacets.CellVoxels, Is.EqualTo(8f / asset.VoxelSize));
                Assert.That(asset.CreateMeshSettings().Rock, Is.EqualTo(asset.RockFacets));
                Assert.That(asset.CreateMeshSettings().Jitter, Is.EqualTo(0f), "Rocky meshes without jitter");
            }
            finally
            {
                Object.DestroyImmediate(asset);
            }
        }

        /// <summary>Rocky off keeps existing bake hashes; changing a rock setting rebakes.</summary>
        [Test]
        public void BakeHashCoversRockSettings()
        {
            using (var scope = new NativeScope("RockyHash"))
            {
                var field = new TerrainField(scope, 1f);
                var grid = new ChunkGrid(1f, FieldConstants.BrickShift, 64);
                try
                {
                    ulong Hash(RockFacets rock)
                    {
                        using (var baker = new TerrainChunkBaker(TerrainBakeSettings.Create(grid, 0.5f, 7u, 0, rock), 1))
                        {
                            return baker.SettingsHash(field);
                        }
                    }

                    ulong off = Hash(default);
                    using (var legacy = new TerrainChunkBaker(TerrainBakeSettings.Create(grid, 0.5f, 7u), 1))
                    {
                        Assert.That(legacy.SettingsHash(field), Is.EqualTo(off), "Rocky off leaves the hash as before");
                    }

                    RockFacets rock = Rock();
                    ulong on = Hash(rock);
                    Assert.That(on, Is.Not.EqualTo(off));
                    rock.Bevel = 0.5f;
                    Assert.That(Hash(rock), Is.Not.EqualTo(on));
                    rock = Rock();
                    rock.Seed++;
                    Assert.That(Hash(rock), Is.Not.EqualTo(on));
                }
                finally
                {
                    field.Dispose();
                }

                scope.AssertNoLeaks();
            }
        }

        /// <summary>
        /// Rocky moves vertices only: same topology as the plain mesh, no triangle flips over, moves stay within the
        /// limit, and a smooth sphere turns into far fewer, larger facets.
        /// </summary>
        [Test]
        public void SphereKeepsTopologyAndBecomesFaceted()
        {
            using (var scope = new NativeScope("RockySphere"))
            {
                var field = new TerrainField(scope, 1f);
                var sphere = new SphereFieldSource { Center = new float3(0.3f, -0.4f, 0.2f), Radius = 12f, Material = 2 };
                IntAabb bounds = sphere.BrickBounds(field.VoxelSize, field.BrickSize);
                FieldGenerator.Generate(field, sphere, bounds);
                MeshBuildResult plain = SurfaceNetsMesher.Build(field.Snapshot, bounds.Min, bounds.Max, MeshSettings.Default, Allocator.TempJob);
                MeshBuildResult rocky = SurfaceNetsMesher.Build(field.Snapshot, bounds.Min, bounds.Max, new MeshSettings { Rock = Rock() }, Allocator.TempJob);
                try
                {
                    Assert.That(rocky.Vertices.Length, Is.EqualTo(plain.Vertices.Length));
                    Assert.That(rocky.Indices.Length, Is.EqualTo(plain.Indices.Length));
                    float moved = 0f;
                    for (int i = 0; i < plain.Vertices.Length; i++)
                    {
                        moved = math.max(moved, math.distance(plain.Vertices[i].Position, rocky.Vertices[i].Position));
                    }

                    Assert.That(moved, Is.GreaterThan(0.3f), "Vertices move onto facets");
                    Assert.That(moved, Is.LessThanOrEqualTo(2f * RockFacets.MaxMoveVoxels + 0.01f), "Moves stay limited");
                    Assert.That(Flipped(plain, rocky), Is.EqualTo(0), "No triangle flips over");

                    FacetStats a = Facets(plain);
                    FacetStats b = Facets(rocky);
                    UnityEngine.Debug.Log($"[Geoshift] Rocky sphere: {a.Facets} facets plain, {b.Facets} rocky ({b.Triangles} triangles), " +
                                          $"largest {b.Largest}, {100f * b.InLargeFacets / b.Triangles:F0}% in facets of 8+ triangles.");
                    Assert.That(b.Facets, Is.LessThan(a.Facets * 3 / 4), "Fewer facets than the plain mesh");
                    Assert.That(b.Largest, Is.GreaterThanOrEqualTo(48), "Triangles merge into larger flat facets");
                    Assert.That(b.InLargeFacets, Is.GreaterThan(b.Triangles / 3), "Much of the surface lies in larger facets");
                }
                finally
                {
                    plain.Dispose();
                    rocky.Dispose();
                    field.Dispose();
                }

                scope.AssertNoLeaks();
            }
        }

        /// <summary>
        /// Meshing brick by brick gives exactly the triangles of the whole region (same positions): facet planes depend
        /// only on the field, so section borders never crack.
        /// </summary>
        [Test]
        public void BrickByBrickMatchesWholeRegion([Values(0f, 0.6f)] float jitter)
        {
            using (var scope = new NativeScope("RockyBricks"))
            {
                var field = new TerrainField(scope, 1f);
                var torus = new TorusFieldSource { Center = new float3(0.37f, 0.21f, -0.13f), MajorRadius = 14f, MinorRadius = 5f, Material = 3 };
                IntAabb bounds = torus.BrickBounds(field.VoxelSize, field.BrickSize);
                FieldGenerator.Generate(field, torus, bounds);
                var settings = new MeshSettings { Jitter = jitter, Seed = 3u, Rock = Rock() };
                MeshBuildResult whole = SurfaceNetsMesher.Build(field.Snapshot, bounds.Min, bounds.Max, settings, Allocator.TempJob);
                MeshBuildResult piece = MeshBuildResult.Create(Allocator.TempJob);
                try
                {
                    // Whole-region triangles bucketed by centroid; each brick triangle must match one within 0.1 mm
                    // (positions are region-relative, so exact float equality across regions is not expected).
                    var buckets = new Dictionary<int3, List<float3x3>>();
                    int wholeCount = 0;
                    foreach (float3x3 t in Triangles(whole))
                    {
                        int3 key = Bucket(t);
                        if (!buckets.TryGetValue(key, out List<float3x3> list))
                        {
                            buckets[key] = list = new List<float3x3>();
                        }

                        list.Add(t);
                        wholeCount++;
                    }

                    int matched = 0;
                    int unmatched = 0;
                    for (int z = bounds.Min.z; z <= bounds.Max.z; z++)
                    {
                        for (int y = bounds.Min.y; y <= bounds.Max.y; y++)
                        {
                            for (int x = bounds.Min.x; x <= bounds.Max.x; x++)
                            {
                                SurfaceNetsMesher.Build(field.Snapshot, new int3(x, y, z), new int3(x, y, z), settings, ref piece);
                                foreach (float3x3 t in Triangles(piece))
                                {
                                    if (TryTake(buckets, t))
                                    {
                                        matched++;
                                    }
                                    else
                                    {
                                        unmatched++;
                                    }
                                }
                            }
                        }
                    }

                    Assert.That(unmatched, Is.EqualTo(0), "Brick triangles not in the whole region");
                    Assert.That(matched, Is.EqualTo(wholeCount), "Bricks together produce exactly the whole mesh");
                }
                finally
                {
                    whole.Dispose();
                    piece.Dispose();
                    field.Dispose();
                }

                scope.AssertNoLeaks();
            }
        }

        private static List<float3x3> Triangles(in MeshBuildResult mesh)
        {
            var list = new List<float3x3>();
            NativeArray<uint> indices = mesh.Indices.AsArray();
            for (int t = 0; t < indices.Length; t += 3)
            {
                list.Add(new float3x3(
                    mesh.Vertices[(int)indices[t]].Position + mesh.Origin,
                    mesh.Vertices[(int)indices[t + 1]].Position + mesh.Origin,
                    mesh.Vertices[(int)indices[t + 2]].Position + mesh.Origin));
            }

            return list;
        }

        private static int3 Bucket(float3x3 t) => (int3)math.floor((t.c0 + t.c1 + t.c2) / 3f * 20f);

        /// <summary>Removes a triangle with the same corners (any rotation, 0.1 mm tolerance) from the buckets.</summary>
        private static bool TryTake(Dictionary<int3, List<float3x3>> buckets, float3x3 t)
        {
            int3 key = Bucket(t);
            for (int i = 0; i < 27; i++)
            {
                if (!buckets.TryGetValue(key + new int3(i % 3 - 1, i / 3 % 3 - 1, i / 9 - 1), out List<float3x3> list))
                {
                    continue;
                }

                for (int k = 0; k < list.Count; k++)
                {
                    float3x3 o = list[k];
                    if (Same(t.c0, o.c0) && Same(t.c1, o.c1) && Same(t.c2, o.c2) ||
                        Same(t.c0, o.c1) && Same(t.c1, o.c2) && Same(t.c2, o.c0) ||
                        Same(t.c0, o.c2) && Same(t.c1, o.c0) && Same(t.c2, o.c1))
                    {
                        list.RemoveAt(k);
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool Same(float3 a, float3 b) => math.distancesq(a, b) < 1e-8f;

        /// <summary>Triangles whose normal turned by more than 90 degrees between two meshes of the same topology.</summary>
        internal static int Flipped(in MeshBuildResult before, in MeshBuildResult after)
        {
            NativeArray<uint> indices = before.Indices.AsArray();
            int flipped = 0;
            for (int t = 0; t < indices.Length; t += 3)
            {
                flipped += math.dot(Normal(before, indices, t), Normal(after, indices, t)) <= 0f ? 1 : 0;
            }

            return flipped;
        }

        private static float3 Normal(in MeshBuildResult mesh, NativeArray<uint> indices, int t)
        {
            float3 a = mesh.Vertices[(int)indices[t]].Position;
            float3 b = mesh.Vertices[(int)indices[t + 1]].Position;
            float3 c = mesh.Vertices[(int)indices[t + 2]].Position;
            return math.cross(b - a, c - a);
        }

        /// <summary>
        /// Flat ground breaks into tilted facets, and each facet is many triangles in one plane (so flat shading shows
        /// a few larger faces instead of one face per triangle).
        /// </summary>
        [Test]
        public void FlatGroundBreaksIntoLargerFlatFacets()
        {
            using (var scope = new NativeScope("Rocky"))
            {
                var field = new TerrainField(scope, 1f, FieldConstants.BrickShift, 64, groundBrickY: 0, groundMaterial: 1);
                MeshBuildResult mesh = MeshBuildResult.Create(Allocator.TempJob);
                try
                {
                    int s = field.BrickSize;
                    for (int x = -2 * s; x < 4 * s; x++)
                    {
                        for (int z = -2 * s; z < 4 * s; z++)
                        {
                            for (int y = 0; y < s; y++)
                            {
                                field.SetVoxel(new int3(x, y, z), Voxel.FromDistance(y - 4.4f, 1));
                            }
                        }
                    }

                    field.CommitEdits();
                    var settings = new MeshSettings { Rock = Rock(detail: 0f) };
                    SurfaceNetsMesher.Build(field.Snapshot, new int3(-1, -1, -1), new int3(2, 1, 2), settings, ref mesh);

                    FacetStats stats = Facets(mesh);
                    UnityEngine.Debug.Log($"[Geoshift] Rocky flat ground: {stats.Triangles} triangles in {stats.Facets} facets, largest " +
                                          $"{stats.Largest}, {100f * stats.InLargeFacets / stats.Triangles:F0}% in facets of 8+ triangles, " +
                                          $"{100f * stats.Tilted / stats.Triangles:F0}% tilted more than 4 degrees, height {stats.MinY:F2} to {stats.MaxY:F2} m.");
                    Assert.That(stats.MinY, Is.GreaterThanOrEqualTo(4.4f - 2f * RockFacets.MaxMoveVoxels), "Moves stay limited");
                    Assert.That(stats.MaxY, Is.LessThanOrEqualTo(4.4f + 2f * RockFacets.MaxMoveVoxels), "Moves stay limited");
                    Assert.That(stats.Tilted, Is.GreaterThan(stats.Triangles / 3), "Facets tilt against each other");
                    Assert.That(stats.Largest, Is.GreaterThanOrEqualTo(48), "Triangles merge into larger flat facets");
                    Assert.That(stats.InLargeFacets, Is.GreaterThan(stats.Triangles / 2), "Most of the surface lies in larger facets");
                    Assert.That(stats.Facets, Is.LessThan(stats.Triangles / 3), "Far fewer facets than triangles");
                }
                finally
                {
                    mesh.Dispose();
                    field.Dispose();
                }

                scope.AssertNoLeaks();
            }
        }

        private struct FacetStats
        {
            public int Triangles;
            public int Facets;
            public int Largest;
            public int InLargeFacets;
            public int Tilted;
            public float MinY;
            public float MaxY;
        }

        /// <summary>
        /// Facets as flat shading shows them: triangles joined across shared edges where their normals differ by less
        /// than 1.5 degrees (stored distances are quantised, so coplanar triangles differ by a fraction of a degree).
        /// </summary>
        private static FacetStats Facets(in MeshBuildResult mesh)
        {
            NativeArray<uint> indices = mesh.Indices.AsArray();
            int[] weld = TestFields.Weld(mesh);
            int count = indices.Length / 3;
            var normals = new float3[count];
            var parent = new int[count];
            var stats = new FacetStats { Triangles = count, MinY = float.MaxValue, MaxY = float.MinValue };
            for (int t = 0; t < count; t++)
            {
                float3 a = mesh.Vertices[(int)indices[3 * t]].Position + mesh.Origin;
                float3 b = mesh.Vertices[(int)indices[3 * t + 1]].Position + mesh.Origin;
                float3 c = mesh.Vertices[(int)indices[3 * t + 2]].Position + mesh.Origin;
                float3 n = math.normalize(math.cross(b - a, c - a));
                normals[t] = n.y < 0f ? -n : n;
                parent[t] = t;
                stats.Tilted += normals[t].y < math.cos(math.radians(4f)) ? 1 : 0;
                stats.MinY = math.min(stats.MinY, math.cmin(new float3(a.y, b.y, c.y)));
                stats.MaxY = math.max(stats.MaxY, math.cmax(new float3(a.y, b.y, c.y)));
            }

            var edges = new Dictionary<long, int>();
            float same = math.cos(math.radians(1.5f));
            for (int t = 0; t < count; t++)
            {
                for (int e = 0; e < 3; e++)
                {
                    long u = weld[indices[3 * t + e]];
                    long v = weld[indices[3 * t + (e + 1) % 3]];
                    long key = u < v ? (u << 32) | v : (v << 32) | u;
                    if (edges.TryGetValue(key, out int other))
                    {
                        if (math.dot(normals[t], normals[other]) > same)
                        {
                            parent[Find(parent, t)] = Find(parent, other);
                        }
                    }
                    else
                    {
                        edges.Add(key, t);
                    }
                }
            }

            var sizes = new Dictionary<int, int>();
            for (int t = 0; t < count; t++)
            {
                int root = Find(parent, t);
                sizes.TryGetValue(root, out int n);
                sizes[root] = n + 1;
            }

            stats.Facets = sizes.Count;
            foreach (int size in sizes.Values)
            {
                stats.Largest = math.max(stats.Largest, size);
                stats.InLargeFacets += size >= 8 ? size : 0;
            }

            return stats;
        }

        private static int Find(int[] parent, int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }

            return i;
        }
    }
}
