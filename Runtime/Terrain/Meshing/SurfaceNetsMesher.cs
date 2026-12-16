using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Meshing
{
    /// <summary>
    /// Surface Nets mesher (TC-06): turns a brick-aligned region of a <see cref="FieldSnapshot"/> into a triangle mesh.
    /// Stateless and pure; the work runs in the Burst job <see cref="SurfaceNetsJob"/>.
    /// </summary>
    /// <remarks>
    /// <para>One vertex per cell that straddles the surface, at the average of its edge crossings (optionally jittered,
    /// TC-05). Every voxel edge with a sign change becomes a quad between the four cells around it, split along the
    /// shorter diagonal. Normals are the field gradient (smooth); faceting happens in the shader (T-05).</para>
    /// <para>Triangles whose corners carry different materials get their own vertices (<see cref="VertexMaterials"/>),
    /// so a material index is constant across every triangle.</para>
    /// <para>A region owns the edges that start at its voxels and reads one voxel beyond its upper faces and two below
    /// its lower faces. Because vertices depend only on the field and the cell, adjacent regions produce identical
    /// vertices on shared borders and no edge is meshed twice.</para>
    /// </remarks>
    public static class SurfaceNetsMesher
    {
        /// <summary>World origin of a region: the position of its first voxel.</summary>
        public static float3 RegionOrigin(in FieldSnapshot snapshot, int3 brickMin) => (float3)(brickMin << snapshot.BrickShift) * snapshot.VoxelSize;

        /// <summary>
        /// Schedules meshing of the inclusive brick range <paramref name="brickMin"/>..<paramref name="brickMax"/> into
        /// <paramref name="result"/> (cleared first; its <see cref="MeshBuildResult.Origin"/> is set here).
        /// </summary>
        public static JobHandle Schedule(in FieldSnapshot snapshot, int3 brickMin, int3 brickMax, in MeshSettings settings,
            ref MeshBuildResult result, JobHandle dependency = default, TileExtent extent = default)
        {
            result.Origin = RegionOrigin(snapshot, brickMin);
            return CreateJob(snapshot, brickMin, brickMax, settings, result, extent).Schedule(dependency);
        }

        /// <summary>Meshes a region on the calling thread (Burst compiled) into an existing result.</summary>
        public static void Build(in FieldSnapshot snapshot, int3 brickMin, int3 brickMax, in MeshSettings settings, ref MeshBuildResult result,
            TileExtent extent = default)
        {
            result.Origin = RegionOrigin(snapshot, brickMin);
            CreateJob(snapshot, brickMin, brickMax, settings, result, extent).Run();
        }

        /// <summary>Meshes a region on the calling thread into a new result, which the caller disposes.</summary>
        public static MeshBuildResult Build(in FieldSnapshot snapshot, int3 brickMin, int3 brickMax, in MeshSettings settings, Allocator allocator,
            TileExtent extent = default)
        {
            MeshBuildResult result = MeshBuildResult.Create(allocator);
            Build(snapshot, brickMin, brickMax, settings, ref result, extent);
            return result;
        }

        /// <summary>
        /// Creates the meshing job for the inclusive brick range without scheduling it, for callers that run it inside
        /// their own job (the bake, T-16). Set <see cref="MeshBuildResult.Origin"/> with <see cref="RegionOrigin"/>.
        /// </summary>
        public static SurfaceNetsJob CreateJob(in FieldSnapshot snapshot, int3 brickMin, int3 brickMax, in MeshSettings settings, in MeshBuildResult result,
            in TileExtent extent)
        {
            return new SurfaceNetsJob
            {
                Snapshot = snapshot,
                VoxelMin = brickMin << snapshot.BrickShift,
                VoxelMax = (brickMax + 1) << snapshot.BrickShift,
                Settings = settings,
                Vertices = result.Vertices,
                Indices = result.Indices,
                Bounds = result.Bounds,
                ExtentTiles = extent.Tiles,
                ExtentTileBricks = extent.TileBricks,
                ClipToExtent = extent.IsCreated,
            };
        }
    }

    /// <summary>The Surface Nets job. Usually created through <see cref="SurfaceNetsMesher"/>.</summary>
    [BurstCompile(CompileSynchronously = true)]
    public unsafe struct SurfaceNetsJob : IJob
    {
        /// <summary>The field.</summary>
        public FieldSnapshot Snapshot;

        /// <summary>First voxel of the region.</summary>
        public int3 VoxelMin;

        /// <summary>One past the last voxel of the region.</summary>
        public int3 VoxelMax;

        /// <summary>Mesher settings.</summary>
        public MeshSettings Settings;

        /// <summary>Output vertices.</summary>
        public NativeList<TerrainVertex> Vertices;

        /// <summary>Output indices.</summary>
        public NativeList<uint> Indices;

        /// <summary>Output bounds (minimum, maximum).</summary>
        public NativeArray<float3> Bounds;

        /// <summary>Tiles of the extent (read only when <see cref="ClipToExtent"/> is set).</summary>
        [ReadOnly, NativeDisableContainerSafetyRestriction]
        public NativeParallelHashSet<int2> ExtentTiles;

        /// <summary>Tile edge length in bricks.</summary>
        public int ExtentTileBricks;

        /// <summary>Emit only quads whose edge starts in a voxel column inside the extent (DECISIONS.md P-6, T07-2).</summary>
        public bool ClipToExtent;

        // Cell edge length in voxels (1 << Settings.Lod) and in metres, set by Execute.
        private int _stride;
        private float _cellSize;

        /// <inheritdoc/>
        public void Execute()
        {
            Vertices.Clear();
            Indices.Clear();
            Bounds[0] = float3.zero;
            Bounds[1] = float3.zero;
            if (IsTriviallyEmpty())
            {
                return;
            }

            // LOD (TC-10): cells span `stride` voxels; the grid samples every stride-th voxel (coarse coordinates below).
            int stride = 1 << math.clamp(Settings.Lod, 0, 6);
            _stride = stride;
            _cellSize = Snapshot.VoxelSize * stride;
            int3 voxelMin = VoxelMin / stride;
            int3 voxelMax = VoxelMax / stride;
            int3 size = voxelMax - voxelMin;

            // Local copy of voxels [min - 2, max + 1]: cells need [min - 1, max], their gradients one more on each side.
            int3 localMin = voxelMin - 2;
            int3 localDims = size + 4;
            int localCount = localDims.x * localDims.y * localDims.z;
            var distances = new NativeArray<float>(localCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var materials = new NativeArray<uint>(localCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var sampler = new FieldSampler(Snapshot);
            float inverseStride = 1f / stride;
            int li = 0;
            for (int z = 0; z < localDims.z; z++)
            {
                for (int y = 0; y < localDims.y; y++)
                {
                    for (int x = 0; x < localDims.x; x++)
                    {
                        Voxel v = sampler.GetVoxel((localMin + new int3(x, y, z)) * stride);
                        distances[li] = v.DistanceVoxels * inverseStride;
                        materials[li] = v.MaterialBits;
                        li++;
                    }
                }
            }

            // Extent clipping: mark the columns inside the extent, and let columns just outside continue the nearest
            // inside column, so border cells see an open edge instead of whatever lies beyond the extent.
            var columnInside = new NativeArray<byte>(ClipToExtent ? localDims.x * localDims.z : 0, Allocator.Temp);
            if (ClipToExtent)
            {
                ExtendExtentColumns(localMin, localDims, distances, materials, columnInside);
            }

            var local = new LocalField { Distances = distances, Min = localMin, Dims = localDims };

            // Cells [min - 1, max - 1]; -1 means no vertex.
            int3 cellMin = voxelMin - 1;
            int3 cellDims = size + 1;
            var cellVertex = new NativeArray<int>(cellDims.x * cellDims.y * cellDims.z, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var cellOffsets = new NativeList<float3>(256, Allocator.Temp);
            float3 boundsMin = new float3(float.MaxValue);
            float3 boundsMax = new float3(float.MinValue);
            float voxelSize = _cellSize;
            float* corners = stackalloc float[8];
            bool rocky = Settings.Rock.IsEnabled;
            var rock = new RockFacetProjector(Settings.Rock, Allocator.Temp);

            int ci = 0;
            for (int z = 0; z < cellDims.z; z++)
            {
                for (int y = 0; y < cellDims.y; y++)
                {
                    for (int x = 0; x < cellDims.x; x++, ci++)
                    {
                        int3 cell = cellMin + new int3(x, y, z);
                        int mask = 0;
                        for (int c = 0; c < 8; c++)
                        {
                            float d = local.At(cell + Corner(c));
                            corners[c] = d;
                            mask |= d < 0f ? 1 << c : 0;
                        }

                        if (mask == 0 || mask == 0xFF)
                        {
                            cellVertex[ci] = -1;
                            continue;
                        }

                        float3 offset = stride == 1 ? MassPoint(corners) : RefinedMassPoint(cell, corners, ref sampler);
                        if (Settings.Jitter > 0f && stride == 1)
                        {
                            offset = Jitter(cell, offset, corners, local);
                        }
                        else if (Settings.Jitter > 0f)
                        {
                            // The jitter keeps LOD0 vertices 0.01 voxel inside their cell; the same margin in voxels here,
                            // so ground lying exactly on a voxel plane has the same height at every level.
                            offset = math.clamp(offset, JitterEdge / stride, 1f - JitterEdge / stride);
                        }

                        // The same grid of 1/QuantizeSteps voxel at every LOD (QuantizeSteps × stride steps per coarse
                        // cell): a coarser grid put flat ground at a different height per level (12.5 cm at LOD3).
                        int quantize = Settings.QuantizeSteps * stride;
                        if (Settings.QuantizeSteps > 1)
                        {
                            // Snap inside the cell (never onto its faces, so cells never share a vertex position).
                            float steps = quantize;
                            offset = math.clamp(math.round(offset * steps), 1f, steps - 1f) / steps;
                        }

                        float3 gradient = stride == 1 ? local.CellGradient(cell, offset) : FineGradient(((float3)cell + offset) * stride, ref sampler);
                        uint material = materials[local.Index(cell + Corner(SurfaceCorner(corners)))];
                        uint material2 = 0;
                        if (stride > 1)
                        {
                            material = SurfaceMaterial(((float3)cell + offset) * stride, gradient, ref sampler, material);
                        }
                        else
                        {
                            // Weighted by every solid corner, not the nearest one only: painted borders and blends become
                            // smooth gradients instead of a staircase of cells (T-42 follow-up).
                            material = CornerBlend(cell, offset, corners, materials, local, material, out material2);
                        }

                        float3 position;
                        if (rocky)
                        {
                            // Rocky (RockFacets): the vertex moves along its normal onto its facet, in fine voxel coordinates,
                            // then snaps back onto the bake's grid. Both depend only on the field and the position, so
                            // neighbouring regions still agree.
                            float3 fine = rock.Apply(((float3)cell + offset) * stride, math.normalizesafe(gradient, new float3(0f, 1f, 0f)), ref sampler);
                            if (Settings.QuantizeSteps > 1)
                            {
                                fine = math.round(fine * Settings.QuantizeSteps) / Settings.QuantizeSteps;
                            }

                            position = (fine - (float3)(voxelMin * stride)) * Snapshot.VoxelSize;
                        }
                        else
                        {
                            position = ((float3)(cell - voxelMin) + offset) * voxelSize;
                        }

                        boundsMin = math.min(boundsMin, position);
                        boundsMax = math.max(boundsMax, position);
                        cellVertex[ci] = Vertices.Length;
                        cellOffsets.Add(offset);
                        Vertices.Add(new TerrainVertex
                        {
                            Position = position,
                            Normal = TerrainVertex.PackNormal(math.normalizesafe(gradient, new float3(0f, 1f, 0f))),
                            Materials = material2 != 0 ? material : VertexMaterials.Canonical(material),
                            Materials2 = material2,
                        });
                    }
                }
            }

            // Quads for edges starting at voxels [min, max).
            for (int z = voxelMin.z; z < voxelMax.z; z++)
            {
                for (int y = voxelMin.y; y < voxelMax.y; y++)
                {
                    for (int x = voxelMin.x; x < voxelMax.x; x++)
                    {
                        if (ClipToExtent && columnInside[(z - localMin.z) * localDims.x + (x - localMin.x)] == 0)
                        {
                            continue;
                        }

                        var p = new int3(x, y, z);
                        bool solid = local.At(p) < 0f;
                        for (int axis = 0; axis < 3; axis++)
                        {
                            int3 ea = Unit(axis);
                            if (local.At(p + ea) < 0f == solid)
                            {
                                continue;
                            }

                            int3 eu = Unit((axis + 1) % 3);
                            int3 ev = Unit((axis + 2) % 3);
                            int v00 = cellVertex[CellIndex(p - eu - ev, cellMin, cellDims)];
                            int v10 = cellVertex[CellIndex(p - ev, cellMin, cellDims)];
                            int v11 = cellVertex[CellIndex(p, cellMin, cellDims)];
                            int v01 = cellVertex[CellIndex(p - eu, cellMin, cellDims)];

                            // (v00, v10, v11, v01) winds around +axis; the front face must point from solid to air.
                            if (!solid)
                            {
                                int t = v10;
                                v10 = v01;
                                v01 = t;
                            }

                            EmitQuad(v00, v10, v11, v01, eu, ev, cellOffsets, solid);
                        }
                    }
                }
            }

            if (Vertices.Length > 0)
            {
                Bounds[0] = boundsMin;
                Bounds[1] = boundsMax;
            }

            distances.Dispose();
            materials.Dispose();
            cellVertex.Dispose();
            cellOffsets.Dispose();
            columnInside.Dispose();
            rock.Dispose();
        }

        private bool IsTriviallyEmpty()
        {
            // Empty if every brick touched (voxels [min - 1, max]) has a uniform distance of the same sign.
            int stride = 1 << math.clamp(Settings.Lod, 0, 6);
            int3 brickMin = (VoxelMin - stride) >> Snapshot.BrickShift;
            int3 brickMax = VoxelMax >> Snapshot.BrickShift;
            int sign = 0;
            for (int z = brickMin.z; z <= brickMax.z; z++)
            {
                for (int y = brickMin.y; y <= brickMax.y; y++)
                {
                    for (int x = brickMin.x; x <= brickMax.x; x++)
                    {
                        var brick = new int3(x, y, z);
                        short distance;
                        if (Snapshot.TryGetRecord(brick, out BrickRecord record))
                        {
                            if (record.Distances != System.IntPtr.Zero)
                            {
                                return false;
                            }

                            distance = record.Uniform.Distance;
                        }
                        else
                        {
                            distance = Snapshot.DefaultValue(brick).Distance;
                        }

                        int s = distance < 0 ? -1 : 1;
                        if (sign != 0 && s != sign)
                        {
                            return false;
                        }

                        sign = s;
                    }
                }
            }

            return true;
        }

        private void ExtendExtentColumns(int3 localMin, int3 localDims, NativeArray<float> distances, NativeArray<uint> materials,
            NativeArray<byte> columnInside)
        {
            for (int z = 0; z < localDims.z; z++)
            {
                for (int x = 0; x < localDims.x; x++)
                {
                    int2 tile = CoordMath.FloorDiv((new int2(localMin.x + x, localMin.z + z) * _stride) >> Snapshot.BrickShift, ExtentTileBricks);
                    columnInside[z * localDims.x + x] = (byte)(ExtentTiles.Contains(tile) ? 1 : 0);
                }
            }

            // Cells and gradients reach at most two columns beyond an inside column.
            for (int z = 0; z < localDims.z; z++)
            {
                for (int x = 0; x < localDims.x; x++)
                {
                    if (columnInside[z * localDims.x + x] != 0)
                    {
                        continue;
                    }

                    int best = -1;
                    int bestDistance = int.MaxValue;
                    for (int dz = -2; dz <= 2; dz++)
                    {
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int sx = x + dx;
                            int sz = z + dz;
                            int d = dx * dx + dz * dz;
                            if (d == 0 || d >= bestDistance || sx < 0 || sz < 0 || sx >= localDims.x || sz >= localDims.z ||
                                columnInside[sz * localDims.x + sx] == 0)
                            {
                                continue;
                            }

                            best = sz * localDims.x + sx;
                            bestDistance = d;
                        }
                    }

                    if (best < 0)
                    {
                        continue;
                    }

                    int bx = best % localDims.x;
                    int bz = best / localDims.x;
                    for (int y = 0; y < localDims.y; y++)
                    {
                        int target = (z * localDims.y + y) * localDims.x + x;
                        int source = (bz * localDims.y + y) * localDims.x + bx;
                        distances[target] = distances[source];
                        materials[target] = materials[source];
                    }
                }
            }
        }

        private void EmitQuad(int a, int b, int c, int d, int3 eu, int3 ev, NativeList<float3> offsets, bool solid)
        {
            float3 pa = Vertices[a].Position;
            float3 pb = Vertices[b].Position;
            float3 pc = Vertices[c].Position;
            float3 pd = Vertices[d].Position;

            // Choose the diagonal from positions relative to the quad's own voxel, which do not depend on the region,
            // so neighbouring regions make the same choice even when both diagonals are (nearly) equally long.
            int3 cb = solid ? -ev : -eu;
            int3 cd = solid ? -eu : -ev;
            float3 qa = offsets[a] - eu - ev;
            float3 qb = offsets[b] + cb;
            float3 qc = offsets[c];
            float3 qd = offsets[d] + cd;

            // Shorter diagonal, unless it makes a (nearly) collinear triangle: quantised positions are often exactly
            // collinear on even slopes, and the dropped triangle would leave a T-junction that shows pinholes (T-19).
            bool degenerateAc = Collinear(qa, qb, qc) || Collinear(qa, qc, qd);
            bool degenerateBd = Collinear(qb, qc, qd) || Collinear(qb, qd, qa);
            bool useAc = degenerateAc != degenerateBd ? degenerateBd : math.distancesq(qa, qc) <= math.distancesq(qb, qd);
            if (useAc)
            {
                EmitTriangle(a, b, c, pa, pb, pc);
                EmitTriangle(a, c, d, pa, pc, pd);
            }
            else
            {
                EmitTriangle(b, c, d, pb, pc, pd);
                EmitTriangle(b, d, a, pb, pd, pa);
            }
        }

        /// <summary>True if a triangle (cell units) has almost no area; such a triangle is dropped by <see cref="EmitTriangle"/>.</summary>
        private static bool Collinear(float3 a, float3 b, float3 c) => math.lengthsq(math.cross(b - a, c - a)) <= 1e-8f;

        private void EmitTriangle(int a, int b, int c, float3 pa, float3 pb, float3 pc)
        {
            float minArea = 1e-6f * _cellSize * _cellSize;
            if (math.lengthsq(math.cross(pb - pa, pc - pa)) <= minArea * minArea)
            {
                return; // degenerate
            }

            uint ma = Vertices[a].Materials;
            uint mb = Vertices[b].Materials;
            uint mc = Vertices[c].Materials;
            uint a2 = Vertices[a].Materials2;
            uint b2 = Vertices[b].Materials2;
            uint c2 = Vertices[c].Materials2;
            if (!VertexMaterials.SameSurface(ma, mb) || !VertexMaterials.SameSurface(mb, mc) || a2 != b2 || b2 != c2)
            {
                // Material seam: the triangle gets its own vertices in its three strongest materials (DECISIONS.md
                // T13-1, three since the T-42 follow-up).
                VertexMaterials.MergeTriangle(ref ma, ref mb, ref mc, ref a2, ref b2, ref c2);
                a = CopyVertex(a, ma, a2);
                b = CopyVertex(b, mb, b2);
                c = CopyVertex(c, mc, c2);
            }

            Indices.Add((uint)a);
            Indices.Add((uint)b);
            Indices.Add((uint)c);
        }

        private int CopyVertex(int index, uint materials, uint materials2)
        {
            TerrainVertex v = Vertices[index];
            v.Materials = materials;
            v.Materials2 = materials2;
            Vertices.Add(v);
            return Vertices.Length - 1;
        }

        private const float CrossingMargin = 1f / 256f;

        /// <summary>How far jittered vertices stay inside their cell, in voxels (coarse levels use the same distance).</summary>
        private const float JitterEdge = 0.01f;

        /// <summary>Average of the edge crossings of a cell, relative to its first corner.</summary>
        private static float3 MassPoint(float* corners)
        {
            float3 sum = float3.zero;
            int count = 0;
            for (int c = 0; c < 8; c++)
            {
                for (int bit = 1; bit < 8; bit <<= 1)
                {
                    if ((c & bit) != 0)
                    {
                        continue;
                    }

                    float d0 = corners[c];
                    float d1 = corners[c | bit];
                    if (d0 < 0f == d1 < 0f)
                    {
                        continue;
                    }

                    // Kept strictly inside the edge: a voxel at exactly zero distance would otherwise put the vertices
                    // of several cells on the same corner, giving zero-area triangles (and holes once removed).
                    float t = math.clamp(d0 / (d0 - d1), CrossingMargin, 1f - CrossingMargin);
                    float3 p = Corner(c);
                    p[math.tzcnt(bit)] += t;
                    sum += p;
                    count++;
                }
            }

            return sum / count;
        }

        /// <summary>
        /// Mass point of a coarse (LOD) cell, with each edge crossing found on the fine voxels along the edge: stored
        /// distances are truncated (2 voxels), so interpolating the coarse samples alone would put every crossing near
        /// the edge middle and terrace the surface.
        /// </summary>
        private float3 RefinedMassPoint(int3 cell, float* corners, ref FieldSampler sampler)
        {
            float3 sum = float3.zero;
            int count = 0;
            for (int c = 0; c < 8; c++)
            {
                for (int bit = 1; bit < 8; bit <<= 1)
                {
                    if ((c & bit) != 0)
                    {
                        continue;
                    }

                    float d0 = corners[c];
                    float d1 = corners[c | bit];
                    if (d0 < 0f == d1 < 0f)
                    {
                        continue;
                    }

                    int axis = math.tzcnt(bit);
                    int3 step = Unit(axis);
                    int3 fine = (cell + Corner(c)) * _stride;
                    float t = math.clamp(d0 / (d0 - d1), CrossingMargin, 1f - CrossingMargin);
                    float a = sampler.GetVoxel(fine).DistanceVoxels;
                    for (int i = 0; i < _stride; i++)
                    {
                        float b = sampler.GetVoxel(fine + step * (i + 1)).DistanceVoxels;
                        if (a < 0f != b < 0f)
                        {
                            // The margin in fine voxels, as at LOD0, so ground on a voxel plane lands at the same height.
                            float margin = CrossingMargin / _stride;
                            t = math.clamp((i + math.clamp(a / (a - b), 0f, 1f)) / _stride, margin, 1f - margin);
                            break;
                        }

                        a = b;
                    }

                    float3 p = Corner(c);
                    p[axis] += t;
                    sum += p;
                    count++;
                }
            }

            return sum / count;
        }

        /// <summary>Central-difference gradient of the fine field at the voxel nearest a fine position (LOD normals).</summary>
        private static float3 FineGradient(float3 finePosition, ref FieldSampler sampler)
        {
            var v = (int3)math.round(finePosition);
            return new float3(
                sampler.GetVoxel(v + new int3(1, 0, 0)).DistanceVoxels - sampler.GetVoxel(v - new int3(1, 0, 0)).DistanceVoxels,
                sampler.GetVoxel(v + new int3(0, 1, 0)).DistanceVoxels - sampler.GetVoxel(v - new int3(0, 1, 0)).DistanceVoxels,
                sampler.GetVoxel(v + new int3(0, 0, 1)).DistanceVoxels - sampler.GetVoxel(v - new int3(0, 0, 1)).DistanceVoxels);
        }

        /// <summary>
        /// Material of the first solid fine voxel below a LOD vertex, stepping against the surface normal (T-20). A coarse
        /// cell's solid corner can lie many voxels deep, under a thin top layer, so coarse levels would lose it.
        /// </summary>
        private uint SurfaceMaterial(float3 finePosition, float3 gradient, ref FieldSampler sampler, uint fallback)
        {
            float3 normal = math.normalizesafe(gradient, new float3(0f, 1f, 0f));
            for (int i = 0; i <= 2 * _stride; i++)
            {
                Voxel v = sampler.GetVoxel((int3)math.round(finePosition - normal * (0.5f + 0.5f * i)));
                if (v.DistanceVoxels < 0f)
                {
                    return v.MaterialBits;
                }
            }

            return fallback;
        }

        /// <summary>
        /// The vertex material from all solid corners of its cell, each weighted trilinearly by the vertex position,
        /// reduced to the two strongest materials. The tint comes from <paramref name="nearest"/> (the nearest solid corner).
        /// </summary>
        private static uint CornerBlend(int3 cell, float3 offset, float* corners, NativeArray<uint> materials, in LocalField local, uint nearest,
            out uint second)
        {
            second = 0;
            uint* ids = stackalloc uint[16];
            float* weights = stackalloc float[16];
            int n = 0;
            for (int c = 0; c < 8; c++)
            {
                if (corners[c] >= 0f)
                {
                    continue;
                }

                int3 k = Corner(c);
                float3 t = math.select(1f - offset, offset, k == 1);
                float w = math.max(t.x * t.y * t.z, 1e-4f);
                uint bits = materials[local.Index(cell + k)];
                uint blend = (bits >> 16) & 0xFF;
                n = AddWeight(ids, weights, n, bits & 0x7F, w * (255 - blend));
                n = AddWeight(ids, weights, n, (bits >> 8) & 0x7F, w * blend);
            }

            // The three strongest (a junction core keeps all three; T-42 follow-up).
            int i1 = -1, i2 = -1, i3 = -1;
            for (int i = 0; i < n; i++)
            {
                if (weights[i] <= 0f)
                {
                    continue;
                }

                if (Better(i, i1, ids, weights))
                {
                    i3 = i2;
                    i2 = i1;
                    i1 = i;
                }
                else if (Better(i, i2, ids, weights))
                {
                    i3 = i2;
                    i2 = i;
                }
                else if (Better(i, i3, ids, weights))
                {
                    i3 = i;
                }
            }

            if (i1 < 0)
            {
                return nearest;
            }

            uint tint = nearest & 0xFF000000u;
            uint m1 = ids[i1];
            float total = weights[i1] + (i2 >= 0 ? weights[i2] : 0f) + (i3 >= 0 ? weights[i3] : 0f);
            uint w2 = i2 >= 0 ? (uint)math.round(255f * weights[i2] / total) : 0u;
            uint w3 = i3 >= 0 ? (uint)math.round(255f * weights[i3] / total) : 0u;
            w3 = math.min(w3, 255u - w2);
            if (w3 > 0)
            {
                second = ids[i3] | (w3 << 8);
            }

            return w2 == 0 && w3 == 0 ? m1 | (m1 << 8) | tint : m1 | ((w2 > 0 ? ids[i2] : m1) << 8) | (w2 << 16) | tint;
        }

        private static bool Better(int i, int current, uint* ids, float* weights) =>
            current < 0 || weights[i] > weights[current] || (weights[i] == weights[current] && ids[i] < ids[current]);

        private static int AddWeight(uint* ids, float* weights, int n, uint id, float weight)
        {
            if (weight <= 0f)
            {
                return n;
            }

            for (int i = 0; i < n; i++)
            {
                if (ids[i] == id)
                {
                    weights[i] += weight;
                    return n;
                }
            }

            if (n < 16)
            {
                ids[n] = id;
                weights[n] = weight;
                n++;
            }

            return n;
        }

        /// <summary>The solid corner closest to the surface (its material is the vertex material).</summary>
        private static int SurfaceCorner(float* corners)
        {
            int best = -1;
            float bestDistance = float.MinValue;
            for (int c = 0; c < 8; c++)
            {
                float d = corners[c];
                if (d < 0f && d > bestDistance)
                {
                    best = c;
                    bestDistance = d;
                }
            }

            return best;
        }

        private float3 Jitter(int3 cell, float3 offset, float* corners, in LocalField local)
        {
            // A smooth displacement field instead of independent random offsets: while its slope stays below 1 the
            // displacement cannot fold triangles over, however close neighbouring vertices are.
            float3 p = (float3)cell + offset;
            float3 q = p * MeshSettings.JitterFrequency;
            uint seed = Settings.Seed;
            var displacement = new float3(
                Noise.Perlin(q, seed),
                Noise.Perlin(q, seed + 0x9E3779B9u),
                Noise.Perlin(q, seed + 0x3C6EF372u));
            float3 f = offset + displacement * (math.saturate(Settings.Jitter) * MeshSettings.MaxJitterVoxels);

            // Project back onto the cell's trilinear surface so only the tangential part of the offset remains.
            f = math.clamp(f, 0f, 1f);
            float3 g = local.CellGradient(cell, f);
            float d = Trilinear(corners, f);
            float gg = math.lengthsq(g);
            if (gg > 1e-8f)
            {
                f -= g * (d / gg);
            }

            return math.clamp(f, JitterEdge, 1f - JitterEdge);
        }

        private static float Trilinear(float* c, float3 f)
        {
            float x00 = math.lerp(c[0], c[1], f.x);
            float x10 = math.lerp(c[2], c[3], f.x);
            float x01 = math.lerp(c[4], c[5], f.x);
            float x11 = math.lerp(c[6], c[7], f.x);
            return math.lerp(math.lerp(x00, x10, f.y), math.lerp(x01, x11, f.y), f.z);
        }

        private static int3 Corner(int c) => new int3(c & 1, (c >> 1) & 1, (c >> 2) & 1);

        private static int3 Unit(int axis) => new int3(axis == 0 ? 1 : 0, axis == 1 ? 1 : 0, axis == 2 ? 1 : 0);

        private static int CellIndex(int3 cell, int3 cellMin, int3 cellDims)
        {
            int3 l = cell - cellMin;
            return l.x + cellDims.x * (l.y + cellDims.y * l.z);
        }

        /// <summary>The job's local copy of distances with grid helpers.</summary>
        private struct LocalField
        {
            public NativeArray<float> Distances;
            public int3 Min;
            public int3 Dims;

            public int Index(int3 voxel)
            {
                int3 l = voxel - Min;
                return l.x + Dims.x * (l.y + Dims.y * l.z);
            }

            public float At(int3 voxel) => Distances[Index(voxel)];

            /// <summary>Central-difference gradient at a voxel.</summary>
            public float3 VoxelGradient(int3 v)
            {
                return new float3(
                    At(v + new int3(1, 0, 0)) - At(v - new int3(1, 0, 0)),
                    At(v + new int3(0, 1, 0)) - At(v - new int3(0, 1, 0)),
                    At(v + new int3(0, 0, 1)) - At(v - new int3(0, 0, 1))) * 0.5f;
            }

            /// <summary>Gradient inside a cell: trilinear blend of the corner gradients.</summary>
            public float3 CellGradient(int3 cell, float3 f)
            {
                float3 g000 = VoxelGradient(cell);
                float3 g100 = VoxelGradient(cell + new int3(1, 0, 0));
                float3 g010 = VoxelGradient(cell + new int3(0, 1, 0));
                float3 g110 = VoxelGradient(cell + new int3(1, 1, 0));
                float3 g001 = VoxelGradient(cell + new int3(0, 0, 1));
                float3 g101 = VoxelGradient(cell + new int3(1, 0, 1));
                float3 g011 = VoxelGradient(cell + new int3(0, 1, 1));
                float3 g111 = VoxelGradient(cell + new int3(1, 1, 1));
                float3 x00 = math.lerp(g000, g100, f.x);
                float3 x10 = math.lerp(g010, g110, f.x);
                float3 x01 = math.lerp(g001, g101, f.x);
                float3 x11 = math.lerp(g011, g111, f.x);
                return math.lerp(math.lerp(x00, x10, f.y), math.lerp(x01, x11, f.y), f.z);
            }
        }
    }
}
