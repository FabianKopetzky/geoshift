using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Meshing
{
    /// <summary>
    /// Settings of the Rocky shading style's chiseled surface: the mesher moves every vertex onto the plane of its
    /// facet, so the surface breaks into larger flat faces, thin bevels between them and patches of small chips.
    /// Blittable; part of <see cref="MeshSettings"/>. The work is done by <see cref="RockFacetProjector"/>.
    /// </summary>
    public struct RockFacets : IEquatable<RockFacets>
    {
        /// <summary>Size of the detail cells relative to the facet cells.</summary>
        public const float DetailScale = 0.5f;

        /// <summary>Largest vertex move in voxels (the bake's section margin is 4 voxels at LOD 0).</summary>
        public const float MaxMoveVoxels = 2.5f;

        /// <summary>Mean facet size in voxels; 0 turns the effect off.</summary>
        public float CellVoxels;

        /// <summary>How strongly facets tilt and step against each other, 0 to 1. At 0 facets follow the surface.</summary>
        public float Relief;

        /// <summary>Share of facets chipped into smaller facets, 0 to 1.</summary>
        public float Detail;

        /// <summary>Width of the chamfer where neighbouring facets are cut off, 0 (crisp) to 1 (wide).</summary>
        public float Bevel;

        /// <summary>Seed of the facet layout.</summary>
        public uint Seed;

        /// <summary>True if the mesher applies the facets.</summary>
        public bool IsEnabled => CellVoxels > 0f;

        /// <inheritdoc/>
        public bool Equals(RockFacets other) =>
            CellVoxels == other.CellVoxels && Relief == other.Relief && Detail == other.Detail && Bevel == other.Bevel && Seed == other.Seed;

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is RockFacets other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() =>
            (int)Hash.Hash32(new int4(math.asint(CellVoxels), math.asint(Relief), math.asint(Detail), math.asint(Bevel)), Seed);
    }

    /// <summary>
    /// Moves mesh vertices onto rock facets (<see cref="RockFacets"/>). One per meshing job; caches the facet planes.
    /// </summary>
    /// <remarks>
    /// <para>Space is split into jittered Voronoi cells of about <see cref="RockFacets.CellVoxels"/> voxels. Each cell
    /// fits a plane to the field's surface around its site (weighted mean of the surface points and normals) and tilts
    /// it a little at random (<see cref="RockFacets.Relief"/>). Every vertex moves along its normal onto the envelope of
    /// the nearby planes: the lower envelope on convex surfaces (facets cut into the rock), the upper one on concave
    /// surfaces (facets fill the hollow), blended by the field's curvature. Each neighbour's plane is pushed back by
    /// <see cref="RockFacets.Bevel"/>'s slope times its extra site distance, so inside a cell its own plane wins (the
    /// cell's triangles become one flat face), faces meet at clean edges where their planes intersect, and a chamfer
    /// remains where a plane is cut off. Where the surface inside a cell is not roughly planar (a thin ridge, two
    /// sheets), the plane's weight drops and the vertices stay put. In cells picked by
    /// <see cref="RockFacets.Detail"/>, a second layer of smaller cells chips the face: their planes are the large
    /// facet's plane, tilted and shifted further.</para>
    /// <para>Only vertex positions change, never the topology, so the mesh stays watertight. Planes come from the
    /// field in world space (loops in world order) and vertex normals from the field gradient, so neighbouring
    /// regions, LOD levels and the bake compute the same positions. Moves are limited to
    /// <see cref="RockFacets.MaxMoveVoxels"/> per layer.</para>
    /// </remarks>
    public struct RockFacetProjector : IDisposable
    {
        private struct Plane
        {
            public float3 Point;
            public float3 Normal;
            public float Weight;
            public float3 Site;
            public uint CellHash;
        }

        private const uint SmallSeed = 0xBB67AE85u;

        private readonly bool _enabled;
        private readonly uint _seed;
        private readonly float _size;
        private readonly float _smallSize;
        private readonly float _slope;
        private readonly float _tilt;
        private readonly float _step;
        private readonly float _detail;
        private readonly float _maxMove;
        private NativeHashMap<int3, Plane> _large;
        private NativeHashMap<int3, Plane> _small;

        /// <summary>Creates a projector; nothing is allocated when <paramref name="rock"/> is off.</summary>
        public RockFacetProjector(in RockFacets rock, Allocator allocator)
        {
            _enabled = rock.IsEnabled;
            _seed = rock.Seed;
            _size = math.max(2f, rock.CellVoxels);
            _smallSize = math.max(4f, _size * RockFacets.DetailScale);
            _slope = math.lerp(4f, 0.6f, math.saturate(rock.Bevel));
            float relief = math.saturate(rock.Relief);
            _tilt = 0.3f * relief;
            _step = 0.2f * relief;
            _detail = math.saturate(rock.Detail);
            _maxMove = math.min(0.5f * _size, RockFacets.MaxMoveVoxels);
            _large = _enabled ? new NativeHashMap<int3, Plane>(64, allocator) : default;
            _small = _enabled && _detail > 0f ? new NativeHashMap<int3, Plane>(64, allocator) : default;
        }

        /// <summary>Releases the plane caches.</summary>
        public void Dispose()
        {
            if (_large.IsCreated)
            {
                _large.Dispose();
            }

            if (_small.IsCreated)
            {
                _small.Dispose();
            }
        }

        /// <summary>
        /// The vertex at <paramref name="p"/> (fine voxel coordinates) moved along its unit surface normal
        /// <paramref name="normal"/> onto its facet.
        /// </summary>
        public float3 Apply(float3 p, float3 normal, ref FieldSampler sampler)
        {
            if (!_enabled)
            {
                return p;
            }

            // Convex surfaces take the lower envelope of the planes (facets cut into the rock), concave ones the upper
            // (facets fill the hollow); in between the two blend. The curvature is the field's Laplacian at facet scale,
            // continuous along the surface, so the blend never jumps.
            float h = CurvatureStep;
            float centre = sampler.Sample(p);
            float laplacian = (sampler.Sample(p + new float3(h, 0f, 0f)) + sampler.Sample(p - new float3(h, 0f, 0f)) +
                               sampler.Sample(p + new float3(0f, h, 0f)) + sampler.Sample(p - new float3(0f, h, 0f)) +
                               sampler.Sample(p + new float3(0f, 0f, h)) + sampler.Sample(p - new float3(0f, 0f, h)) - 6f * centre) / (h * h);
            float convex = math.saturate(0.5f + laplacian * _size * 0.5f);

            p += normal * Envelope(p, normal, convex, false, ref sampler);
            if (_small.IsCreated)
            {
                p += normal * Envelope(p, normal, convex, true, ref sampler);
            }

            return p;
        }

        /// <summary>Spacing of the curvature samples in voxels (stored distances are exact up to 2 voxels).</summary>
        private const float CurvatureStep = 1.5f;

        /// <summary>
        /// How far to move along the normal: the planes of the nearby cells, each pushed away by the bevel slope times
        /// its extra site distance (so it only acts near its own cell and leaves a chamfer where it is cut off), combined
        /// as the lower envelope (min) on convex surfaces and the upper one (max) on concave ones. Inside a cell its own
        /// plane wins, so the cell's triangles form one flat face; neighbouring faces meet where their planes intersect.
        /// Both envelopes treat every cell alike, so the result is continuous everywhere.
        /// </summary>
        private unsafe float Envelope(float3 p, float3 normal, float convex, bool small, ref FieldSampler sampler)
        {
            float size = small ? _smallSize : _size;
            uint seed = small ? _seed ^ SmallSeed : _seed;
            float slope = small ? _slope * 1.5f : _slope;
            float* distances = stackalloc float[27];
            int3* cells = stackalloc int3[27];
            float f1 = Neighbours(p, size, seed, distances, cells);

            // Past this extra distance a neighbour's pushed plane lies beyond the largest move and cannot win.
            float reach = 2f * _maxMove / slope;
            float lower = float.MaxValue;
            float upper = float.MinValue;
            for (int i = 0; i < 27; i++)
            {
                float extra = distances[i] - f1;
                if (extra >= reach)
                {
                    continue;
                }

                Plane plane = small ? SmallPlane(cells[i], ref sampler) : LargePlane(cells[i], ref sampler);
                float t = Along(plane, p, normal);
                lower = math.min(lower, t + slope * extra);
                upper = math.max(upper, t - slope * extra);
            }

            return math.lerp(upper, lower, convex);
        }

        /// <summary>
        /// Distance along the normal from <paramref name="p"/> to a plane, limited to the largest move. Scaled by the
        /// plane's weight, and faded out for planes turned away from the normal, so those keep the surface.
        /// </summary>
        private float Along(in Plane plane, float3 p, float3 normal)
        {
            float facing = math.dot(normal, plane.Normal);
            float weight = plane.Weight * math.saturate((facing - 0.4f) / 0.3f);
            if (weight <= 0f)
            {
                return 0f;
            }

            float t = math.dot(plane.Point - p, plane.Normal) / facing;
            return math.clamp(t, -_maxMove, _maxMove) * weight;
        }

        /// <summary>Distances to the 27 sites around <paramref name="p"/>; returns the smallest.</summary>
        private static unsafe float Neighbours(float3 p, float size, uint seed, float* distances, int3* cells)
        {
            var baseCell = (int3)math.floor(p / size);
            float f1 = float.MaxValue;
            int n = 0;
            for (int z = -1; z <= 1; z++)
            {
                for (int y = -1; y <= 1; y++)
                {
                    for (int x = -1; x <= 1; x++, n++)
                    {
                        int3 cell = baseCell + new int3(x, y, z);
                        float d = math.distance(p, Site(cell, size, seed, out _));
                        distances[n] = d;
                        cells[n] = cell;
                        f1 = math.min(f1, d);
                    }
                }
            }

            return f1;
        }

        /// <summary>The jittered site of a cell.</summary>
        private static float3 Site(int3 cell, float size, uint seed, out uint hash)
        {
            hash = Hash.Hash32(cell, seed);
            var jitter = new float3(
                Hash.ToFloat01(hash),
                Hash.ToFloat01(Hash.Hash32(hash ^ 0x85EBCA6Bu)),
                Hash.ToFloat01(Hash.Hash32(hash ^ 0xC2B2AE35u)));
            return ((float3)cell + 0.1f + 0.8f * jitter) * size;
        }

        /// <summary>A random vector with components in [-1, 1].</summary>
        private static float3 RandomVector(uint hash) => new float3(
            Hash.ToFloatSigned(Hash.Hash32(hash ^ 0x27D4EB2Fu)),
            Hash.ToFloatSigned(Hash.Hash32(hash ^ 0x165667B1u)),
            Hash.ToFloatSigned(Hash.Hash32(hash ^ 0xD3A2646Cu)));

        private Plane LargePlane(int3 cell, ref FieldSampler sampler)
        {
            if (_large.TryGetValue(cell, out Plane plane))
            {
                return plane;
            }

            plane = FitPlane(cell, ref sampler);
            _large.Add(cell, plane);
            return plane;
        }

        /// <summary>
        /// The surface plane around a large cell's site: weighted mean of the surface points (voxels within one voxel of
        /// the surface, moved onto it along the gradient) and of their normals, within one cell size of the site. The
        /// weight falls from 1 for a planar surface to 0 where the normals disagree (ridges, thin walls, two sheets).
        /// </summary>
        private Plane FitPlane(int3 cell, ref FieldSampler sampler)
        {
            float3 site = Site(cell, _size, _seed, out uint hash);
            float radius = _size;
            var lo = (int3)math.floor(site - radius);
            var hi = (int3)math.ceil(site + radius);
            float total = 0f;
            float3 points = float3.zero;
            float3 normals = float3.zero;
            for (int z = lo.z; z <= hi.z; z++)
            {
                for (int y = lo.y; y <= hi.y; y++)
                {
                    for (int x = lo.x; x <= hi.x; x++)
                    {
                        var v = new int3(x, y, z);
                        float d = sampler.Distance(v);
                        if (math.abs(d) >= 1f)
                        {
                            continue;
                        }

                        float r = math.distance(v, site);
                        if (r >= radius)
                        {
                            continue;
                        }

                        var g = new float3(
                            sampler.Distance(v + new int3(1, 0, 0)) - sampler.Distance(v - new int3(1, 0, 0)),
                            sampler.Distance(v + new int3(0, 1, 0)) - sampler.Distance(v - new int3(0, 1, 0)),
                            sampler.Distance(v + new int3(0, 0, 1)) - sampler.Distance(v - new int3(0, 0, 1))) * 0.5f;
                        float gl = math.length(g);
                        if (gl < 1e-3f)
                        {
                            continue;
                        }

                        float3 n = g / gl;
                        float w = 1f - r / radius;
                        points += w * ((float3)v - n * (d / gl));
                        normals += w * n;
                        total += w;
                    }
                }
            }

            if (total < 0.5f)
            {
                return new Plane { Point = site, Normal = new float3(0f, 1f, 0f), Weight = 0f, Site = site, CellHash = hash };
            }

            float coherence = math.length(normals) / total;
            float3 normal = math.normalize(normals);
            float3 point = points / total;

            // Relief: tilt the facet a little, so neighbouring facets meet at visible angles even on smooth ground.
            normal = math.normalize(normal + RandomVector(hash) * _tilt);
            return new Plane
            {
                Point = point,
                Normal = normal,
                Weight = math.saturate((coherence - 0.6f) / 0.3f),
                Site = site,
                CellHash = hash,
            };
        }

        /// <summary>
        /// The plane of a detail cell: the plane of the large cell nearest its site, tilted further, through the site's
        /// projection onto it. Weight 0 unless that large cell is picked for detail.
        /// </summary>
        private unsafe Plane SmallPlane(int3 cell, ref FieldSampler sampler)
        {
            if (_small.TryGetValue(cell, out Plane plane))
            {
                return plane;
            }

            float3 site = Site(cell, _smallSize, _seed ^ SmallSeed, out uint hash);
            float* distances = stackalloc float[27];
            int3* cells = stackalloc int3[27];
            float f1 = Neighbours(site, _size, _seed, distances, cells);
            int nearest = 0;
            for (int i = 0; i < 27; i++)
            {
                if (distances[i] == f1)
                {
                    nearest = i;
                    break;
                }
            }

            Plane large = LargePlane(cells[nearest], ref sampler);
            bool picked = Hash.ToFloat01(Hash.Hash32(large.CellHash ^ 0x6A09E667u)) < _detail;
            float3 normal = math.normalize(large.Normal + RandomVector(hash) * (_tilt + 0.1f));
            float3 point = site + math.dot(large.Point - site, large.Normal) * large.Normal;
            point += normal * (Hash.ToFloatSigned(Hash.Hash32(hash ^ 0x9E3779B9u)) * _step);
            plane = new Plane { Point = point, Normal = normal, Weight = picked ? large.Weight : 0f, Site = site, CellHash = hash };
            _small.Add(cell, plane);
            return plane;
        }
    }
}
