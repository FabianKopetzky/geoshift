using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>Field, brush and mesh helpers shared by the terrain tests.</summary>
    internal static class TestFields
    {
        /// <summary>Writes a signed distance function (metres, 1 m voxels) into a box of voxels.</summary>
        public static TerrainField FromSdf(NativeScope scope, Func<float3, float> sdf, int3 minVoxel, int3 maxVoxel,
            int groundBrickY = FieldConstants.NoGround, byte material = 1)
        {
            var field = new TerrainField(scope, 1f, FieldConstants.BrickShift, 1024, groundBrickY, material);
            for (int z = minVoxel.z; z < maxVoxel.z; z++)
            {
                for (int y = minVoxel.y; y < maxVoxel.y; y++)
                {
                    for (int x = minVoxel.x; x < maxVoxel.x; x++)
                    {
                        var v = new int3(x, y, z);
                        Voxel value = Voxel.FromDistance(sdf(v), material);
                        if (!value.Equals(field.DefaultValue(v >> field.BrickShift)))
                        {
                            field.SetVoxel(v, value);
                        }
                    }
                }
            }

            field.CommitEdits();
            return field;
        }

        /// <summary>A placed brush with a smooth falloff (1 at the centre, 0 at the edge).</summary>
        public static BrushShape Brush(float3 center, float radius, BrushShapeKind kind = BrushShapeKind.Sphere, bool crater = false)
        {
            var shape = new BrushShape { Kind = kind, Center = center, Rotation = quaternion.identity, Extents = radius };
            var table = new float[BrushShape.FalloffResolution];
            for (int i = 0; i < table.Length; i++)
            {
                float t = i / (float)(table.Length - 1);
                table[i] = crater ? (t < 0.6f ? -1f + t : 1f - t) : 1f - math.smoothstep(0f, 1f, t);
            }

            shape.SetFalloff(table);
            return shape;
        }

        /// <summary>Height of the topmost surface crossing in a voxel column (1 m voxels).</summary>
        public static float Height(TerrainField field, int x, int z, float top = 60f)
        {
            Assert.That(TileOperations.TrySurfaceHeight(field, new int2(x, z), top, 120, out float h), Is.True, $"Surface at ({x}, {z})");
            return h;
        }

        /// <summary>
        /// Maps every vertex to the first vertex at exactly the same position: material seams give triangles their own
        /// copies of shared vertices (DECISIONS.md T13-1), which topology checks must treat as one.
        /// </summary>
        public static int[] Weld(in MeshBuildResult mesh)
        {
            var first = new Dictionary<float3, int>(mesh.Vertices.Length);
            var map = new int[mesh.Vertices.Length];
            for (int i = 0; i < map.Length; i++)
            {
                float3 p = mesh.Vertices[i].Position;
                if (!first.TryGetValue(p, out int id))
                {
                    id = i;
                    first.Add(p, i);
                }

                map[i] = id;
            }

            return map;
        }

        /// <summary>Meshes the whole field in one region and checks that every edge is shared by exactly two triangles.</summary>
        public static void AssertWatertight(TerrainField field)
        {
            IntAabb bounds = field.DenseBrickBounds;
            Assert.That(bounds.IsValid, Is.True);
            MeshBuildResult mesh = SurfaceNetsMesher.Build(field.Snapshot, bounds.Min - 1, bounds.Max + 1, MeshSettings.Default, Allocator.TempJob);
            try
            {
                Assert.That(mesh.TriangleCount, Is.GreaterThan(0));
                var directed = new HashSet<long>();
                NativeArray<uint> indices = mesh.Indices.AsArray();
                int[] weld = Weld(mesh);
                for (int t = 0; t < indices.Length; t += 3)
                {
                    for (int e = 0; e < 3; e++)
                    {
                        long a = weld[indices[t + e]];
                        long b = weld[indices[t + (e + 1) % 3]];
                        if (!directed.Add((a << 32) | b))
                        {
                            Assert.Fail($"Directed edge {a}->{b} used twice");
                        }
                    }
                }

                foreach (long edge in directed)
                {
                    long reverse = ((edge & 0xFFFFFFFFL) << 32) | (edge >> 32);
                    if (!directed.Contains(reverse))
                    {
                        Assert.Fail("Open edge");
                    }
                }

                for (int i = 0; i < mesh.Vertices.Length; i++)
                {
                    if (!math.all(math.isfinite(mesh.Vertices[i].Position)))
                    {
                        Assert.Fail("Finite vertex");
                    }
                }
            }
            finally
            {
                mesh.Dispose();
            }
        }
    }
}
