using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Terrain.Materials;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>A hit of <see cref="WorldTerrain.TryRaycast"/>: precise (physics) where loaded, approximate elsewhere.</summary>
    public struct WorldRaycastHit
    {
        /// <summary>The hit point.</summary>
        public Vector3 Point;

        /// <summary>Surface normal (approximate hits: from the coarse heights).</summary>
        public Vector3 Normal;

        /// <summary>Distance from the ray origin.</summary>
        public float Distance;

        /// <summary>True for a physics hit on loaded collision, false for a hit on the coarse lookup.</summary>
        public bool IsPrecise;

        /// <summary>The collider hit (precise hits only).</summary>
        public Collider Collider;

        /// <summary>The terrain surface at the hit (material and surface tag); not terrain for other colliders.</summary>
        public SurfaceInfo Surface;
    }

    /// <summary>
    /// Terrain queries of a loaded world (T-33, RT-50, TC-40): approximate heights and surfaces anywhere from the
    /// always-resident coarse lookup (4 m cells, top surface only: overhangs and caves report the surface above them),
    /// precise physics where collision is loaded, and chunk coordinates. Use <c>world.Terrain</c>. Positions are Unity
    /// space: with a shifted floating origin (T-43, <see cref="WorldInstance.Origin"/>) they are converted for you.
    /// </summary>
    /// <remarks>In loaded areas prefer the precise methods (<see cref="TryGetGroundPosition"/>, <see cref="TryRaycast"/>).
    /// Nothing here allocates.</remarks>
    public sealed class WorldTerrain
    {
        private readonly WorldInstance _world;

        internal WorldTerrain(WorldInstance world, CoarseTerrainMap coarse)
        {
            _world = world;
            Coarse = coarse;
        }

        /// <summary>The coarse lookup (null if the bake has none: re-bake the world).</summary>
        public CoarseTerrainMap Coarse { get; }

        /// <summary>True if the world has coarse data (baked with T-33 or later).</summary>
        public bool HasCoarseData => Coarse != null;

        /// <summary>Chunk edge length in metres.</summary>
        public float ChunkSize => _world.Grid.ChunkWorldSize;

        /// <summary>
        /// The approximate top surface height at (x, z) from the coarse lookup, loaded or not; NaN where there is no
        /// terrain. Within about one voxel on smooth ground; cliffs between 4 m samples are smoothed.
        /// </summary>
        public float GetApproximateHeight(float x, float z)
        {
            float3 o = _world.Origin.Frame.OffsetF;
            float h = CoarseHeight(new float2(x + o.x, z + o.z));
            return float.IsNaN(h) ? h : h - o.y;
        }

        /// <summary>Coarse height at a world (absolute) position, in world coordinates.</summary>
        private float CoarseHeight(float2 worldXZ) => Coarse != null && Coarse.TryGetHeight(worldXZ, out float h) ? h : float.NaN;

        /// <summary>The approximate surface (dominant palette material and its tag) at (x, z), loaded or not.</summary>
        public SurfaceInfo GetApproximateSurface(float x, float z)
        {
            float3 o = _world.Origin.Frame.OffsetF;
            int material = Coarse != null ? Coarse.GetMaterial(new float2(x + o.x, z + o.z)) : -1;
            return material < 0 ? default : new SurfaceInfo(_world, material, PaletteEntry(material));
        }

        /// <summary>The terrain surface under a physics hit (TC-32); see <see cref="SurfaceLookup"/>.</summary>
        public SurfaceInfo GetSurfaceMaterial(RaycastHit hit) => SurfaceLookup.GetMaterial(hit);

        /// <summary>
        /// The ground below (x, fromY, z): a physics raycast down where terrain collision is loaded, otherwise the coarse
        /// height (if it lies below <paramref name="fromY"/>). False if there is no ground.
        /// </summary>
        public bool TryGetGroundPosition(float x, float z, float fromY, out Vector3 position, int layerMask = Physics.DefaultRaycastLayers)
        {
            var origin = new Vector3(x, fromY, z);
            if (IsPositionLoaded(origin, ReadyFlags.Collision))
            {
                if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, float.PositiveInfinity, layerMask, QueryTriggerInteraction.Ignore))
                {
                    position = hit.point;
                    return true;
                }

                position = default;
                return false;
            }

            float h = GetApproximateHeight(x, z);
            if (!float.IsNaN(h) && h <= fromY)
            {
                position = new Vector3(x, h, z);
                return true;
            }

            position = default;
            return false;
        }

        /// <summary>
        /// Casts a ray against the world: physics colliders where they are loaded, the coarse surface in unloaded chunks
        /// (approximate hits are reported only where terrain collision is not loaded).
        /// </summary>
        public bool TryRaycast(Ray ray, float maxDistance, out WorldRaycastHit hit, int layerMask = Physics.DefaultRaycastLayers)
        {
            hit = default;
            if (Physics.Raycast(ray, out RaycastHit physics, maxDistance, layerMask, QueryTriggerInteraction.Ignore))
            {
                hit = new WorldRaycastHit
                {
                    Point = physics.point, Normal = physics.normal, Distance = physics.distance, IsPrecise = true, Collider = physics.collider,
                    Surface = SurfaceLookup.GetMaterial(physics),
                };
                maxDistance = physics.distance;
            }

            if (Coarse == null)
            {
                return hit.IsPrecise;
            }

            // The coarse surface counts only where precise collision is missing. The coarse map is in world coordinates.
            float3 offset = _world.Origin.Frame.OffsetF;
            float3 origin = (float3)ray.origin + offset, direction = math.normalizesafe((float3)ray.direction);
            float start = 0f;
            while (start < maxDistance && Coarse.Raycast(origin + direction * start, direction, maxDistance - start, out float3 worldPoint, out float d))
            {
                float distance = start + d;
                if (distance >= maxDistance)
                {
                    break;
                }

                float3 point = worldPoint - offset;
                if (!IsPositionLoaded(point, ReadyFlags.Collision))
                {
                    hit = new WorldRaycastHit
                    {
                        Point = point, Normal = CoarseNormal(worldPoint.xz), Distance = distance, IsPrecise = false,
                        Surface = GetApproximateSurface(point.x, point.z),
                    };
                    return true;
                }

                start = distance + Coarse.CellSize; // inside loaded collision: physics already answered there
            }

            return hit.IsPrecise;
        }

        /// <summary>
        /// True if the chunk at a position is loaded for the given needs: <see cref="ReadyFlags.Visual"/> (terrain mesh)
        /// and/or <see cref="ReadyFlags.Collision"/> (terrain colliders).
        /// </summary>
        public bool IsPositionLoaded(Vector3 position, ReadyFlags flags = ReadyFlags.Collision)
        {
            ChunkStreamer streamer = _world.Streamer;
            if (streamer == null)
            {
                return false;
            }

            ChunkCoord chunk = GetChunkAt(position);
            if ((flags & ReadyFlags.Visual) != 0 && streamer.GetState(_world.TerrainLayerIndex, chunk) != ChunkState.Active)
            {
                return false;
            }

            if ((flags & ReadyFlags.Collision) != 0 && (_world.CollisionLayerIndex < 0 || streamer.GetState(_world.CollisionLayerIndex, chunk) != ChunkState.Active))
            {
                return false;
            }

            return flags != 0;
        }

        /// <summary>The chunk containing a world position.</summary>
        public ChunkCoord GetChunkAt(Vector3 position) => _world.Grid.WorldToChunk(_world.Origin.Frame.ToWorld(position));

        /// <summary>The world position of a chunk's minimum corner (y = 0).</summary>
        public Vector3 ChunkToWorld(ChunkCoord chunk) => _world.Origin.Frame.ToUnity(new float3(chunk.X * ChunkSize, 0f, chunk.Z * ChunkSize));

        /// <summary>The XZ rectangle of a chunk (x, z of the minimum corner and the size).</summary>
        public Rect GetChunkRect(ChunkCoord chunk)
        {
            float3 o = _world.Origin.Frame.OffsetF;
            return new Rect(chunk.X * ChunkSize - o.x, chunk.Z * ChunkSize - o.z, ChunkSize, ChunkSize);
        }

        private Vector3 CoarseNormal(float2 xz)
        {
            float e = Coarse.CellSize;
            float hx0 = CoarseHeight(new float2(xz.x - e, xz.y)), hx1 = CoarseHeight(new float2(xz.x + e, xz.y));
            float hz0 = CoarseHeight(new float2(xz.x, xz.y - e)), hz1 = CoarseHeight(new float2(xz.x, xz.y + e));
            if (float.IsNaN(hx0) || float.IsNaN(hx1) || float.IsNaN(hz0) || float.IsNaN(hz1))
            {
                return Vector3.up;
            }

            return math.normalize(new float3(hx0 - hx1, 2f * e, hz0 - hz1));
        }

        private PaletteEntry PaletteEntry(int material)
        {
            MaterialPalette palette = _world.Asset != null ? _world.Asset.Palette : null;
            return palette != null && material >= 0 && material < palette.Count ? palette[material] : null;
        }
    }
}
