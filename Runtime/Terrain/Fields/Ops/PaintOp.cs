using LowPolyWorldbuilder.Core;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>What a <see cref="PaintOp"/> does to the material bytes (MP-10, MP-04).</summary>
    public enum PaintMode : byte
    {
        /// <summary>Blends the material in by opacity × falloff.</summary>
        Paint = 0,

        /// <summary>Paints the world's base material back and fades the tint to neutral.</summary>
        Erase = 1,

        /// <summary>Changes <see cref="PaintOp.ReplaceFrom"/> into the material, only where it exists.</summary>
        Replace = 2,

        /// <summary>Relaxes material blends towards the neighbourhood.</summary>
        Smooth = 3,

        /// <summary>Moves the tint towards <see cref="PaintOp.Tint"/>.</summary>
        Tint = 4,
    }

    /// <summary>Which surfaces inside the brush volume a paint stroke reaches (MP-11).</summary>
    public enum SurfaceFilter : byte
    {
        /// <summary>Surfaces facing the camera and not hidden behind terrain inside the brush reach (default).</summary>
        CameraFacing = 0,

        /// <summary>Every surface inside the brush volume, including hidden ones.</summary>
        AllSurfaces = 1,

        /// <summary>Surfaces whose normal lies within an angle of a direction (for example only ceilings).</summary>
        ByNormal = 2,
    }

    /// <summary>Read access to voxels for <see cref="PaintOp"/>, implemented over an op region or a field sampler.</summary>
    public interface IVoxelReader
    {
        /// <summary>Voxel at a coordinate.</summary>
        Voxel Get(int3 voxel);
    }

    /// <summary><see cref="IVoxelReader"/> over a <see cref="FieldRegion"/> (reads clamp to the region).</summary>
    public struct RegionReader : IVoxelReader
    {
        /// <summary>The region.</summary>
        public FieldRegion Region;

        /// <inheritdoc/>
        public Voxel Get(int3 voxel) => Region.Get(voxel);
    }

    /// <summary><see cref="IVoxelReader"/> over a <see cref="FieldSampler"/> (the whole field).</summary>
    public struct SamplerReader : IVoxelReader
    {
        /// <summary>The sampler (caches the last brick).</summary>
        public FieldSampler Sampler;

        /// <inheritdoc/>
        public Voxel Get(int3 voxel) => Sampler.GetVoxel(voxel);
    }

    /// <summary>
    /// A material paint dab (T-14): writes only <c>MatA</c>, <c>MatB</c>, <c>Blend</c> and <c>Tint</c> of voxels in the
    /// surface band inside the brush volume, filtered by <see cref="SurfaceFilter"/>. Distances never change.
    /// Usually applied by <see cref="PaintRunner"/>, which visits only surface bricks; as an <see cref="IFieldOp"/> it
    /// also runs through <see cref="FieldOpRunner"/> (pass <see cref="FieldOpSettings.SkipRenormalize"/>).
    /// </summary>
    public struct PaintOp : IFieldOp
    {
        /// <summary>Surface band half-width in voxels: voxels with |distance| at most this are painted.</summary>
        public const float DefaultBand = 1.5f;

        /// <summary>Default reach of the camera-facing occlusion test in voxels (DECISIONS.md T14-2).</summary>
        public const int DefaultOcclusionVoxels = 24;

        /// <summary>The placed brush.</summary>
        public BrushShape Shape;

        /// <summary>What the dab does.</summary>
        public PaintMode Mode;

        /// <summary>Material painted (Paint, Replace target, Erase: the base material).</summary>
        public byte Material;

        /// <summary>Material replaced by <see cref="PaintMode.Replace"/>.</summary>
        public byte ReplaceFrom;

        /// <summary>Target tint code of <see cref="PaintMode.Tint"/> (Terrain.Materials.TintCode).</summary>
        public byte Tint;

        /// <summary>Opacity 0 to 1, multiplied by the brush weight.</summary>
        public float Opacity;

        /// <summary>Surface filter.</summary>
        public SurfaceFilter Filter;

        /// <summary>Camera position in metres (camera-facing filter).</summary>
        public float3 ViewPosition;

        /// <summary>Camera forward direction (orthographic cameras, and as fallback).</summary>
        public float3 ViewDirection;

        /// <summary>The camera is orthographic: facing is tested against <see cref="ViewDirection"/>.</summary>
        public bool Orthographic;

        /// <summary>Direction of the by-normal filter (unit vector).</summary>
        public float3 FilterDirection;

        /// <summary>Cosine of the by-normal filter's half angle (side-facing filter: the largest |normal.y|).</summary>
        public float FilterCos;

        /// <summary>Reach of the camera-facing occlusion test in voxels.</summary>
        public int OcclusionVoxels;

        /// <summary>Surface band half-width in voxels.</summary>
        public float Band;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        /// <summary>A paint op with defaults: camera-facing filter, full opacity.</summary>
        public static PaintOp Create(in BrushShape shape, PaintMode mode, byte material, float opacity, float voxelSize)
        {
            return new PaintOp
            {
                Shape = shape,
                Mode = mode,
                Material = material,
                Opacity = math.saturate(opacity),
                Filter = SurfaceFilter.CameraFacing,
                ViewDirection = new float3(0f, -1f, 0f),
                ViewPosition = shape.Center + new float3(0f, 100f, 0f),
                FilterDirection = new float3(0f, 1f, 0f),
                FilterCos = math.cos(math.radians(45f)),
                OcclusionVoxels = DefaultOcclusionVoxels,
                Band = DefaultBand,
                VoxelSize = voxelSize,
            };
        }

        /// <summary>
        /// Sets the by-normal filter: surfaces within <paramref name="halfAngleDegrees"/> of <paramref name="direction"/>.
        /// A zero direction selects side-facing surfaces: normals within the angle of the horizontal plane (walls).
        /// </summary>
        public void SetNormalFilter(float3 direction, float halfAngleDegrees)
        {
            Filter = SurfaceFilter.ByNormal;
            float half = math.clamp(halfAngleDegrees, 0f, 180f);
            if (math.lengthsq(direction) < 1e-8f)
            {
                FilterDirection = float3.zero;
                FilterCos = math.sin(math.radians(math.min(90f, half)));
                return;
            }

            FilterDirection = math.normalize(direction);
            FilterCos = math.cos(math.radians(half));
        }

        /// <summary>Sets the camera for the camera-facing filter.</summary>
        public void SetView(float3 position, float3 forward, bool orthographic)
        {
            ViewPosition = position;
            ViewDirection = math.normalizesafe(forward, new float3(0f, -1f, 0f));
            Orthographic = orthographic;
        }

        /// <inheritdoc/>
        public Aabb Bounds => Shape.WorldBounds;

        /// <inheritdoc/>
        public int ReadMargin => Filter == SurfaceFilter.CameraFacing ? OcclusionVoxels + 2 : 2;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
        }

        /// <inheritdoc/>
        public FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)
        {
            var reader = new RegionReader { Region = source };
            return new FieldSample { Distance = current.DistanceVoxels, MaterialBits = Evaluate(voxel, current, ref reader) };
        }

        /// <summary>New material bits of a voxel (the current bits when the dab leaves it alone).</summary>
        public uint Evaluate<TReader>(int3 voxel, in Voxel current, ref TReader reader) where TReader : struct, IVoxelReader
        {
            uint bits = current.MaterialBits;
            float d = current.DistanceVoxels;
            if (math.abs(d) > Band)
            {
                return bits;
            }

            float w = BrushMath.BrushWeightWorld((float3)voxel * VoxelSize, Shape);
            if (w <= 0f)
            {
                return bits;
            }

            if (Filter != SurfaceFilter.AllSurfaces && !PassesFilter(voxel, d, ref reader))
            {
                return bits;
            }

            return ApplyMaterial(voxel, bits, Opacity * w, ref reader);
        }

        /// <summary>Applies the mode with a given amount (no brush weight, no filter): used by Fill.</summary>
        public uint ApplyMaterial<TReader>(int3 voxel, uint bits, float amount, ref TReader reader) where TReader : struct, IVoxelReader
        {
            switch (Mode)
            {
                case PaintMode.Paint:
                    return MaterialMix.BlendIn(bits, Material, amount);
                case PaintMode.Erase:
                    return MaterialMix.BlendTint(MaterialMix.BlendIn(bits, Material, amount), 0, amount);
                case PaintMode.Replace:
                    return MaterialMix.Transfer(bits, ReplaceFrom, Material, amount);
                case PaintMode.Tint:
                    return MaterialMix.BlendTint(bits, Tint, amount);
                default:
                    return Relax(voxel, bits, amount, ref reader);
            }
        }

        private unsafe uint Relax<TReader>(int3 voxel, uint bits, float amount, ref TReader reader) where TReader : struct, IVoxelReader
        {
            uint* neighbours = stackalloc uint[6];
            int count = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                for (int s = -1; s <= 1; s += 2)
                {
                    int3 offset = int3.zero;
                    offset[axis] = s;
                    Voxel n = reader.Get(voxel + offset);
                    if (math.abs(n.DistanceVoxels) <= Band)
                    {
                        neighbours[count++] = n.MaterialBits;
                    }
                }
            }

            return count == 0 ? bits : MaterialMix.Relax(bits, neighbours, count, amount);
        }

        private bool PassesFilter<TReader>(int3 voxel, float d, ref TReader reader) where TReader : struct, IVoxelReader
        {
            float3 n = Gradient(voxel, ref reader);
            if (Filter == SurfaceFilter.ByNormal)
            {
                return math.lengthsq(FilterDirection) < 0.5f ? math.abs(n.y) <= FilterCos : math.dot(n, FilterDirection) >= FilterCos;
            }

            float3 p = (float3)voxel * VoxelSize;
            float3 toCamera = Orthographic ? -ViewDirection : math.normalizesafe(ViewPosition - p, -ViewDirection);
            if (math.dot(n, toCamera) <= 0.05f)
            {
                return false;
            }

            return !Occluded((float3)voxel + n * (1f + math.max(0f, -d)), toCamera, ref reader);
        }

        /// <summary>Unit gradient (outward normal) at a voxel; world up when flat.</summary>
        public static float3 Gradient<TReader>(int3 v, ref TReader reader) where TReader : struct, IVoxelReader
        {
            float3 g = new float3(
                reader.Get(v + new int3(1, 0, 0)).DistanceVoxels - reader.Get(v - new int3(1, 0, 0)).DistanceVoxels,
                reader.Get(v + new int3(0, 1, 0)).DistanceVoxels - reader.Get(v - new int3(0, 1, 0)).DistanceVoxels,
                reader.Get(v + new int3(0, 0, 1)).DistanceVoxels - reader.Get(v - new int3(0, 0, 1)).DistanceVoxels);
            return math.normalizesafe(g, new float3(0f, 1f, 0f));
        }

        private bool Occluded<TReader>(float3 start, float3 direction, ref TReader reader) where TReader : struct, IVoxelReader
        {
            // March towards the camera through the narrow band; any solid sample means the surface is hidden.
            float t = 0f;
            while (t < OcclusionVoxels)
            {
                float d = reader.Get((int3)math.round(start + direction * t)).DistanceVoxels;
                if (d < -0.25f)
                {
                    return true;
                }

                t += math.max(0.5f, d * 0.8f);
            }

            return false;
        }
    }
}
