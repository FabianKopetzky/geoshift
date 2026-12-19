using System;
using LowPolyWorldbuilder.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields
{
    /// <summary>Result of a field raycast.</summary>
    public struct FieldHit
    {
        /// <summary>World position of the surface crossing.</summary>
        public float3 Position;

        /// <summary>Unit surface normal at the hit (out of the solid).</summary>
        public float3 Normal;

        /// <summary>Distance from the ray origin to the hit, in metres.</summary>
        public float Distance;

        /// <summary>March iterations used (diagnostics and benchmarks).</summary>
        public int Iterations;
    }

    /// <summary>
    /// Ray versus terrain field without colliders (ST-21, T-08). Bricks that are entirely air (absent or uniform at the
    /// band limit) are crossed in one step, dense bricks are sphere-traced, and the crossing is refined by bisection.
    /// Works from any angle, on overhangs and inside caves. Only entries into solid count as hits: a ray that starts
    /// inside solid first marches out of it.
    /// </summary>
    public static class FieldRaycast
    {
        /// <summary>Sphere-tracing step as a fraction of the sampled distance (sculpted fields are not exact distances).</summary>
        public const float StepScale = 0.75f;

        /// <summary>Smallest step in voxels.</summary>
        public const float MinStep = 0.1f;

        /// <summary>Safety cap on march iterations per ray.</summary>
        public const int MaxIterations = 16384;

        private const int RefineSteps = 12;

        /// <summary>
        /// Casts a ray against a field. Pure and Burst compatible.
        /// </summary>
        /// <param name="snapshot">Field to cast against.</param>
        /// <param name="denseBricks">The field's <see cref="TerrainField.DenseBrickBounds"/>: no surface lies outside it
        /// (plus one brick), so the ray is clipped to that box first.</param>
        /// <param name="extentTiles">Tiles of the world extent; read only if <paramref name="useExtent"/>.</param>
        /// <param name="extentTileBricks">Tile edge length in bricks.</param>
        /// <param name="useExtent">Treat voxel columns outside the extent as air (the mesh is clipped there, DECISIONS.md T07-2).</param>
        /// <param name="origin">Ray origin in world space.</param>
        /// <param name="direction">Ray direction (need not be normalised).</param>
        /// <param name="maxDistance">Largest hit distance in metres.</param>
        /// <param name="hit">The hit, valid when the method returns true.</param>
        /// <returns>True if the ray enters solid within <paramref name="maxDistance"/>.</returns>
        public static bool Cast(in FieldSnapshot snapshot, IntAabb denseBricks, in NativeParallelHashSet<int2> extentTiles, int extentTileBricks,
            bool useExtent, float3 origin, float3 direction, float maxDistance, out FieldHit hit)
        {
            hit = default;
            float lengthSq = math.lengthsq(direction);
            if (!denseBricks.IsValid || !(lengthSq > 0f) || !(maxDistance > 0f))
            {
                return false;
            }

            float voxelSize = snapshot.VoxelSize;
            float3 o = origin / voxelSize;
            float3 d = direction * math.rsqrt(lengthSq);
            int brickSize = snapshot.BrickSize;

            // Clip to the dense brick bounds plus one brick of margin, in voxel space.
            float3 boxMin = (float3)((denseBricks.Min - 1) * brickSize);
            float3 boxMax = (float3)((denseBricks.Max + 2) * brickSize);
            float3 invD = 1f / d;
            float3 ta = (boxMin - o) * invD;
            float3 tb = (boxMax - o) * invD;
            float3 tNear = math.min(ta, tb);
            float3 tFar = math.max(ta, tb);
            float t0 = math.max(0f, math.cmax(math.select(tNear, float.NegativeInfinity, d == 0f)));
            float t1 = math.min(maxDistance / voxelSize, math.cmin(math.select(tFar, float.PositiveInfinity, d == 0f)));
            if (math.any(d == 0f & (o < boxMin | o > boxMax)) || !(t0 <= t1))
            {
                return false;
            }

            var walker = new Walker
            {
                Sampler = new FieldSampler(snapshot),
                Snapshot = snapshot,
                ExtentTiles = extentTiles,
                ExtentTileBricks = extentTileBricks,
                UseExtent = useExtent,
                CachedTile = new int2(int.MinValue),
                CachedBrick = new int3(int.MinValue),
            };

            float t = t0;
            float prevT = t;
            float prev = walker.Sample(o + d * t);
            bool seekingExit = prev <= 0f;
            int iterations = 0;
            int brickMask = brickSize - 1;

            while (iterations < MaxIterations)
            {
                iterations++;
                float3 p = o + d * t;
                int3 voxel = (int3)math.floor(p);
                int3 brick = voxel >> snapshot.BrickShift;

                // Constant brick at the band limit with the sign we are in: jump to where its own voxels stop
                // deciding the trilinear value (the last voxel layer reads the neighbours).
                if (walker.IsSkippable(brick, seekingExit))
                {
                    float3 lo = (float3)(voxel - (voxel & brickMask));
                    float3 exitPlane = math.select(lo, lo + (brickSize - 1), d > 0f);
                    float3 tAxis = math.select((exitPlane - o) * invD, float.PositiveInfinity, d == 0f);
                    float tExit = math.cmin(tAxis);
                    if (tExit > t + 1e-4f)
                    {
                        if (tExit >= t1)
                        {
                            break;
                        }

                        t = tExit;
                        prevT = t;
                        prev = seekingExit ? -FieldConstants.MaxDistance : FieldConstants.MaxDistance;
                        continue;
                    }
                }

                float s = walker.Sample(p);
                if (seekingExit)
                {
                    if (s > 0f)
                    {
                        seekingExit = false;
                    }
                }
                else if (s <= 0f)
                {
                    float tHit = Refine(ref walker, o, d, prevT, prev, t, s);
                    float3 vp = o + d * tHit;
                    float3 normal = math.normalizesafe(walker.Sampler.SampleGradient(vp));
                    hit = new FieldHit
                    {
                        Position = vp * voxelSize,
                        Normal = math.all(normal == 0f) ? -d : normal,
                        Distance = tHit * voxelSize,
                        Iterations = iterations,
                    };
                    return true;
                }

                if (t >= t1)
                {
                    break;
                }

                prevT = t;
                prev = s;
                t = math.min(t + math.max(math.abs(s) * StepScale, MinStep), t1);
            }

            hit.Iterations = iterations;
            return false;
        }

        private static float Refine(ref Walker walker, float3 o, float3 d, float ta, float sa, float tb, float sb)
        {
            for (int i = 0; i < RefineSteps; i++)
            {
                float tm = 0.5f * (ta + tb);
                float sm = walker.Sample(o + d * tm);
                if (sm > 0f)
                {
                    ta = tm;
                    sa = sm;
                }
                else
                {
                    tb = tm;
                    sb = sm;
                }
            }

            float denom = sa - sb;
            return denom > 1e-9f ? ta + (tb - ta) * (sa / denom) : tb;
        }

        private struct Walker
        {
            public FieldSampler Sampler;
            public FieldSnapshot Snapshot;
            public NativeParallelHashSet<int2> ExtentTiles;
            public int ExtentTileBricks;
            public bool UseExtent;
            public int2 CachedTile;
            public bool CachedTileInside;
            public int3 CachedBrick;
            public short CachedBrickDistance;
            public bool CachedBrickConstant;

            public float Sample(float3 p)
            {
                if (UseExtent && !ColumnInside((int2)math.floor(p.xz) >> Snapshot.BrickShift))
                {
                    return FieldConstants.MaxDistance;
                }

                return Sampler.Sample(p);
            }

            public bool IsSkippable(int3 brick, bool solid)
            {
                if (UseExtent && !ColumnInside(brick.xz))
                {
                    return !solid;
                }

                if (!brick.Equals(CachedBrick))
                {
                    CachedBrick = brick;
                    if (Snapshot.TryGetRecord(brick, out BrickRecord record))
                    {
                        CachedBrickConstant = record.Distances == IntPtr.Zero;
                        CachedBrickDistance = record.Uniform.Distance;
                    }
                    else
                    {
                        CachedBrickConstant = true;
                        CachedBrickDistance = Snapshot.DefaultValue(brick).Distance;
                    }
                }

                return CachedBrickConstant && CachedBrickDistance == (solid ? -FieldConstants.MaxQuantizedDistance : FieldConstants.MaxQuantizedDistance);
            }

            private bool ColumnInside(int2 brickXZ)
            {
                int2 tile = CoordMath.FloorDiv(brickXZ, ExtentTileBricks);
                if (!tile.Equals(CachedTile))
                {
                    CachedTile = tile;
                    CachedTileInside = ExtentTiles.Contains(tile);
                }

                return CachedTileInside;
            }
        }
    }

    /// <summary>
    /// Main-thread entry point for field raycasts: runs <see cref="FieldRaycast.Cast"/> as a Burst job on the calling
    /// thread. Owns a one-element result buffer, so a cast allocates nothing.
    /// </summary>
    public sealed class FieldRaycaster : IDisposable
    {
        private readonly NativeScope _scope;
        private readonly IntPtr _extentToken;
        private NativeArray<FieldHit> _result;
        private NativeArray<byte> _found;
        private NativeParallelHashSet<int2> _noExtent;

        /// <summary>Creates a raycaster.</summary>
        /// <param name="scope">Owner of the result buffers.</param>
        public FieldRaycaster(NativeScope scope)
        {
            _scope = scope ?? throw new ArgumentNullException(nameof(scope));
            _result = scope.AllocateArray<FieldHit>(1, Allocator.Persistent, "FieldRaycaster.Result");
            _found = scope.AllocateArray<byte>(1, Allocator.Persistent, "FieldRaycaster.Found");
            _noExtent = new NativeParallelHashSet<int2>(1, Allocator.Persistent);
            _extentToken = scope.TrackContainer("FieldRaycaster.NoExtent", 0);
        }

        /// <summary>Casts a ray against the whole field.</summary>
        public bool Raycast(TerrainField field, float3 origin, float3 direction, float maxDistance, out FieldHit hit)
        {
            return Raycast(field, origin, direction, maxDistance, default, out hit);
        }

        /// <summary>
        /// Casts a ray against the field, ignoring voxel columns outside <paramref name="extent"/> (pass a default
        /// extent to use the whole field).
        /// </summary>
        public bool Raycast(TerrainField field, float3 origin, float3 direction, float maxDistance, in TileExtent extent, out FieldHit hit)
        {
            if (field == null)
            {
                throw new ArgumentNullException(nameof(field));
            }

            field.EnsureResidentAlong(origin, direction, maxDistance);
            bool useExtent = extent.IsCreated;
            new RaycastJob
            {
                Snapshot = field.Snapshot,
                DenseBricks = field.DenseBrickBounds,
                ExtentTiles = useExtent ? extent.Tiles : _noExtent,
                ExtentTileBricks = useExtent ? extent.TileBricks : 1,
                UseExtent = useExtent,
                Origin = origin,
                Direction = direction,
                MaxDistance = maxDistance,
                Result = _result,
                Found = _found,
            }.Run();
            hit = _result[0];
            return _found[0] != 0;
        }

        /// <summary>Frees the result buffers.</summary>
        public void Dispose()
        {
            if (_result.IsCreated)
            {
                _scope.Free(ref _result);
                _scope.Free(ref _found);
                _noExtent.Dispose();
                _scope.UntrackContainer(_extentToken);
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private struct RaycastJob : IJob
        {
            public FieldSnapshot Snapshot;
            public IntAabb DenseBricks;
            [ReadOnly] public NativeParallelHashSet<int2> ExtentTiles;
            public int ExtentTileBricks;
            public bool UseExtent;
            public float3 Origin;
            public float3 Direction;
            public float MaxDistance;
            public NativeArray<FieldHit> Result;
            public NativeArray<byte> Found;

            public void Execute()
            {
                bool found = FieldRaycast.Cast(Snapshot, DenseBricks, ExtentTiles, ExtentTileBricks, UseExtent, Origin, Direction, MaxDistance, out FieldHit hit);
                Result[0] = hit;
                Found[0] = (byte)(found ? 1 : 0);
            }
        }
    }
}
