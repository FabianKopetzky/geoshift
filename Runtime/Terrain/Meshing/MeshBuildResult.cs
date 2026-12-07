using System;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Meshing
{
    /// <summary>
    /// Output of <see cref="SurfaceNetsMesher"/>: native vertex and index lists, local bounds and the world origin the
    /// positions are relative to. Reusable: build into the same result again to avoid allocations. Dispose when done.
    /// </summary>
    public struct MeshBuildResult : IDisposable
    {
        /// <summary>Vertices (positions relative to <see cref="Origin"/>).</summary>
        public NativeList<TerrainVertex> Vertices;

        /// <summary>Triangle list, three indices per triangle, front faces clockwise (Unity convention).</summary>
        public NativeList<uint> Indices;

        /// <summary>Two entries: minimum and maximum vertex position relative to <see cref="Origin"/>.</summary>
        public NativeArray<float3> Bounds;

        /// <summary>World position (metres) of the region's first voxel; add it to vertex positions for world space.</summary>
        public float3 Origin;

        /// <summary>Allocates an empty result.</summary>
        /// <param name="allocator">Allocator of the lists.</param>
        /// <param name="vertexCapacity">Initial vertex capacity (indices get six times as much).</param>
        public static MeshBuildResult Create(Allocator allocator, int vertexCapacity = 1024)
        {
            return new MeshBuildResult
            {
                Vertices = new NativeList<TerrainVertex>(vertexCapacity, allocator),
                Indices = new NativeList<uint>(vertexCapacity * 6, allocator),
                Bounds = new NativeArray<float3>(2, allocator),
            };
        }

        /// <summary>True if the lists were allocated.</summary>
        public bool IsCreated => Vertices.IsCreated;

        /// <summary>Number of triangles.</summary>
        public int TriangleCount => Indices.Length / 3;

        /// <summary>True if there are no triangles.</summary>
        public bool IsEmpty => Indices.Length == 0;

        /// <summary>Local bounds as a Unity <see cref="UnityEngine.Bounds"/> (empty bounds at zero if there are no vertices).</summary>
        public UnityEngine.Bounds LocalBounds
        {
            get
            {
                if (Vertices.Length == 0)
                {
                    return default;
                }

                float3 min = Bounds[0];
                float3 max = Bounds[1];
                return new UnityEngine.Bounds((min + max) * 0.5f, max - min);
            }
        }

        /// <summary>Frees the lists.</summary>
        public void Dispose()
        {
            if (Vertices.IsCreated)
            {
                Vertices.Dispose();
            }

            if (Indices.IsCreated)
            {
                Indices.Dispose();
            }

            if (Bounds.IsCreated)
            {
                Bounds.Dispose();
            }
        }
    }
}
