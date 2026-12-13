using Unity.Mathematics;
using LowPolyWorldbuilder.Core;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>Which erosion approximation an <see cref="ErodeOp"/> runs.</summary>
    public enum ErodeMode : byte
    {
        /// <summary>Slopes steeper than the talus angle slump until they rest at it.</summary>
        Thermal = 0,

        /// <summary>Water-like: steep flanks relax faster than flat ground, ridges round off and hollows fill.</summary>
        Hydraulic = 1,

        /// <summary>Both at half weight each.</summary>
        Both = 2,
    }

    /// <summary>
    /// Erode (T-38, ST-10): one erosion iteration over a brush. The top surface height of a column and of its four
    /// neighbours gives a height change; the surface is shifted by it like <see cref="TerraceOp"/>. Thermal erosion moves
    /// material down every slope steeper than <see cref="TalusAngle"/>; the hydraulic approximation is a diffusion weighted by
    /// the slope (DECISIONS T38-2). Callers run many iterations (the tool does, with progress and cancel).
    /// </summary>
    public struct ErodeOp : IFieldOp
    {
        private const float ThermalRate = 0.2f;
        private const float HydraulicRate = 0.18f;

        /// <summary>The placed brush (footprint and falloff).</summary>
        public BrushShape Shape;

        /// <summary>Thermal, hydraulic or both.</summary>
        public ErodeMode Mode;

        /// <summary>Angle of repose in degrees (10 to 80).</summary>
        public float TalusAngle;

        /// <summary>Strength 0 to 1 (the share of the full per-iteration change).</summary>
        public float Strength;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>An erosion iteration.</summary>
        public static ErodeOp Create(in BrushShape shape, ErodeMode mode, float talusAngle, float strength, float voxelSize)
        {
            return new ErodeOp
            {
                Shape = shape,
                Mode = mode,
                TalusAngle = math.clamp(talusAngle, 10f, 80f),
                Strength = math.saturate(strength),
                VoxelSize = voxelSize,
            };
        }

        /// <summary>
        /// Height change in voxels of a column of height <paramref name="h"/> with these four neighbour heights (all in
        /// voxels, cell size 1): the explicit step of the chosen erosion.
        /// </summary>
        public static float Change(float h, float4 neighbours, ErodeMode mode, float tanTalus)
        {
            float4 diff = neighbours - h;
            float thermal = 0f;
            float hydraulic = 0f;
            for (int i = 0; i < 4; i++)
            {
                float d = diff[i];
                float a = math.abs(d);
                thermal += math.sign(d) * math.max(0f, a - tanTalus);
                hydraulic += d * a / (1f + a);
            }

            switch (mode)
            {
                case ErodeMode.Thermal:
                    return ThermalRate * thermal;
                case ErodeMode.Hydraulic:
                    return HydraulicRate * hydraulic;
                default:
                    return 0.5f * (ThermalRate * thermal + HydraulicRate * hydraulic);
            }
        }

        /// <inheritdoc/>
        public Aabb Bounds
        {
            get
            {
                Aabb b = Shape.WorldBounds;
                float up = (SurfaceColumn.SearchVoxels + 2) * VoxelSize;
                return new Aabb(b.Min - new float3(0f, up, 0f), b.Max + new float3(0f, up, 0f));
            }
        }

        /// <inheritdoc/>
        public int ReadMargin => SurfaceColumn.SearchVoxels + 3;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
        }

        /// <inheritdoc/>
        public FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)
        {
            var result = new FieldSample { Distance = current.DistanceVoxels, MaterialBits = current.MaterialBits };
            float3 position = (float3)voxel * VoxelSize;
            float w = math.saturate(BrushMath.BrushWeightWorld(position, Shape) * Strength);
            if (w <= 0f)
            {
                return result;
            }

            int top = voxel.y + SurfaceColumn.SearchVoxels;
            int bottom = voxel.y - SurfaceColumn.SearchVoxels;
            if (!SurfaceColumn.TryHeight(source, voxel.x, voxel.z, top, bottom, out float h) || !SurfaceColumn.FacesUp(source, voxel.x, h, voxel.z))
            {
                return result;
            }

            float4 n;
            n.x = Neighbour(source, voxel.x + 1, voxel.z, top, bottom, h);
            n.y = Neighbour(source, voxel.x - 1, voxel.z, top, bottom, h);
            n.z = Neighbour(source, voxel.x, voxel.z + 1, top, bottom, h);
            n.w = Neighbour(source, voxel.x, voxel.z - 1, top, bottom, h);
            float shift = Change(h, n, Mode, math.tan(math.radians(TalusAngle))) * w;
            result.Distance = source.Sample((float3)voxel - new float3(0f, shift, 0f));
            return result;
        }

        private static float Neighbour(in FieldRegion source, int x, int z, int top, int bottom, float fallback)
        {
            return SurfaceColumn.TryHeight(source, x, z, top, bottom, out float n) ? n : fallback;
        }
    }
}
