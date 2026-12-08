using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Terrain.Fields.Ops
{
    /// <summary>What a <see cref="CliffOp"/> writes.</summary>
    public enum CliffOpMode : byte
    {
        /// <summary>Lifts the high side: the cliff (commit).</summary>
        Lift = 0,

        /// <summary>Keeps only the terrain the lift adds, as solid, and everything else as air (preview).</summary>
        AddedVolume = 1,
    }

    /// <summary>Shape settings of the cliff tool (T-12, ST-07). Heights come per node; everything else is here.</summary>
    public struct CliffShapeSettings : IEquatable<CliffShapeSettings>
    {
        /// <summary>Steepest face angle in degrees from horizontal (30 to 85).</summary>
        public float FaceAngle;

        /// <summary>Plateau depth in metres: how far behind the top edge the full height holds before it blends back.</summary>
        public float PlateauDepth;

        /// <summary>Thickness of one rock layer in metres; ledges sit at multiples of it in world height.</summary>
        public float LayerThickness;

        /// <summary>Horizontal depth of each ledge in metres; 0 gives a face without strata.</summary>
        public float LedgeDepth;

        /// <summary>Talus height as a fraction of the cliff height, 0 (none) to 1.</summary>
        public float Talus;

        /// <summary>Amplitude of the ridged face roughness in metres.</summary>
        public float Roughness;

        /// <summary>Amplitude of the erosion noise (gullies and bays along the face) in metres.</summary>
        public float Erosion;

        /// <summary>Wavelength of the roughness noise in metres; erosion uses three times this.</summary>
        public float NoiseScale;

        /// <summary>Noise seed.</summary>
        public uint Seed;

        /// <summary>Puts the high side on the right of the drawing direction instead of the left.</summary>
        public bool FlipSide;

        /// <summary>
        /// Palette material of the face and the talus (0 to 255), or -1 to keep the lifted terrain's own material. The
        /// plateau keeps its material either way. Default: 2, rock in the default palette.
        /// </summary>
        public int FaceMaterial;

        /// <summary>The defaults used by the review gate: an 80° rock face with 5 m layers, 2.5 m ledges and a talus apron.</summary>
        public static CliffShapeSettings Default => new CliffShapeSettings
        {
            FaceAngle = 80f, PlateauDepth = 12f, LayerThickness = 5f, LedgeDepth = 2.5f, Talus = 0.3f,
            Roughness = 0.8f, Erosion = 2f, NoiseScale = 6f, Seed = 1u, FaceMaterial = 2,
        };

        /// <inheritdoc/>
        public bool Equals(CliffShapeSettings o) =>
            FaceAngle == o.FaceAngle && PlateauDepth == o.PlateauDepth && LayerThickness == o.LayerThickness && LedgeDepth == o.LedgeDepth &&
            Talus == o.Talus && Roughness == o.Roughness && Erosion == o.Erosion && NoiseScale == o.NoiseScale && Seed == o.Seed && FlipSide == o.FlipSide &&
            FaceMaterial == o.FaceMaterial;

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is CliffShapeSettings o && Equals(o);

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            int h = HashCode.Combine(FaceAngle, PlateauDepth, LayerThickness, LedgeDepth, Talus);
            return HashCode.Combine(h, Roughness, Erosion, NoiseScale, Seed, FlipSide, FaceMaterial);
        }
    }

    /// <summary>
    /// Cliff (T-12, ST-07): lifts the terrain on one side of a curve. The nodes lie on the terrain at the foot of the face
    /// and carry the cliff height. The curve is smoothed (Catmull-Rom, <see cref="Subdivisions"/> points per segment);
    /// every column gets a signed horizontal distance <c>s</c> from it (positive on the high side) and is lifted by a
    /// profile <c>L(s)</c>: 0 in front, a face of the chosen angle with horizontal ledges at world heights that are
    /// multiples of the layer thickness (strata), the full height on a plateau, then a smooth fall back to the old terrain.
    /// A concave talus apron covers the foot. Ridged noise (roughness) and low-frequency noise (erosion) shift <c>s</c>, so
    /// they move steep parts sideways and leave flat parts alone. The height tapers to zero over one cliff height past
    /// each end. The lift is a vertical displacement of the old field, so the top follows the old terrain and caves move
    /// with it (DECISIONS T12-2).
    /// </summary>
    public unsafe struct CliffOp : IFieldOp
    {
        /// <summary>Largest number of user nodes.</summary>
        public const int MaxNodes = 32;

        /// <summary>Curve points per node segment after smoothing.</summary>
        public const int Subdivisions = 4;

        /// <summary>Largest number of curve points.</summary>
        public const int MaxPoints = (MaxNodes - 1) * Subdivisions + 1;

        /// <summary>Slope of the talus apron in degrees (rubble's angle of repose).</summary>
        public const float TalusAngle = 35f;

        /// <summary>Width of the fall behind the plateau, in cliff heights.</summary>
        public const float BackSlopeHeights = 1.5f;

        /// <summary>Fraction of a layer over which a ledge step happens (the ledge's tread slope).</summary>
        private const float LedgeRiser = 0.12f;

        private const int BisectionSteps = 12;

        /// <summary>Curve points: x, y, z in metres and the cliff height in metres, four floats per point.</summary>
        public fixed float Points[MaxPoints * 4];

        /// <summary>Points in use.</summary>
        public int PointCount;

        /// <summary>Shape settings (angles and noise are sanitised by <see cref="Create"/>).</summary>
        public CliffShapeSettings Shape;

        /// <summary>Lift or added volume.</summary>
        public CliffOpMode Mode;

        /// <summary>Voxel edge length in metres.</summary>
        public float VoxelSize;

        private Aabb _bounds;
        private float _cotFace;
        private float _talusRun;

        /// <summary>
        /// Creates a cliff op from node positions (on the terrain at the foot of the face) and cliff heights in metres.
        /// </summary>
        public static CliffOp Create(IReadOnlyList<float3> nodes, IReadOnlyList<float> heights, in CliffShapeSettings shape, CliffOpMode mode, float voxelSize)
        {
            if (nodes == null || heights == null || nodes.Count != heights.Count)
            {
                throw new ArgumentException("Nodes and heights must have the same length.");
            }

            if (nodes.Count < 2 || nodes.Count > MaxNodes)
            {
                throw new ArgumentException($"A cliff needs 2 to {MaxNodes} nodes.", nameof(nodes));
            }

            var op = new CliffOp { Shape = shape, Mode = mode, VoxelSize = voxelSize };
            op.Shape.FaceAngle = math.clamp(math.isfinite(shape.FaceAngle) ? shape.FaceAngle : 75f, 30f, 85f);
            op.Shape.PlateauDepth = math.clamp(shape.PlateauDepth, 0f, 200f);
            op.Shape.LayerThickness = math.max(shape.LayerThickness, voxelSize);
            op.Shape.LedgeDepth = math.clamp(shape.LedgeDepth, 0f, 2f * op.Shape.LayerThickness);
            op.Shape.Talus = math.saturate(shape.Talus);
            op.Shape.Roughness = math.clamp(shape.Roughness, 0f, 16f);
            op.Shape.Erosion = math.clamp(shape.Erosion, 0f, 32f);
            op.Shape.NoiseScale = math.max(shape.NoiseScale, voxelSize);
            op.Shape.FaceMaterial = math.clamp(shape.FaceMaterial, -1, 255);
            op._cotFace = 1f / math.tan(math.radians(op.Shape.FaceAngle));
            op._talusRun = 1f / math.tan(math.radians(TalusAngle));

            // Smooth the node polyline (uniform Catmull-Rom, end nodes mirrored); heights interpolate linearly.
            int n = nodes.Count;
            for (int i = 0; i < n - 1; i++)
            {
                float3 p0 = i > 0 ? nodes[i - 1] : 2f * nodes[0] - nodes[1];
                float3 p1 = nodes[i];
                float3 p2 = nodes[i + 1];
                float3 p3 = i + 2 < n ? nodes[i + 2] : 2f * nodes[n - 1] - nodes[n - 2];
                for (int k = 0; k < Subdivisions; k++)
                {
                    float t = k / (float)Subdivisions;
                    op.SetPoint(op.PointCount++, CatmullRom(p0, p1, p2, p3, t), math.lerp(heights[i], heights[i + 1], t));
                }
            }

            op.SetPoint(op.PointCount++, nodes[n - 1], heights[n - 1]);
            op._bounds = op.ComputeBounds();
            return op;
        }

        private static float3 CatmullRom(float3 p0, float3 p1, float3 p2, float3 p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (3f * p1 - p0 - 3f * p2 + p3) * t3);
        }

        private void SetPoint(int i, float3 position, float height)
        {
            Points[i * 4] = position.x;
            Points[i * 4 + 1] = position.y;
            Points[i * 4 + 2] = position.z;
            Points[i * 4 + 3] = math.clamp(math.isfinite(height) ? height : 0f, 0f, 512f);
        }

        /// <summary>Position of curve point <paramref name="i"/>.</summary>
        public float3 Position(int i) => new float3(Points[i * 4], Points[i * 4 + 1], Points[i * 4 + 2]);

        /// <summary>Cliff height at curve point <paramref name="i"/>.</summary>
        public float Height(int i) => Points[i * 4 + 3];

        /// <summary>Horizontal width of the face (foot to top edge) for a height and the world height of the foot.</summary>
        public float FaceWidth(float height, float footY) => FaceOffset(height, footY, height);

        /// <summary>Horizontal reach of the op beyond the curve on the high side, for a height (face, plateau, back slope).</summary>
        public float ReachBehind(float height) =>
            height * _cotFace + Shape.LedgeDepth * (height / Shape.LayerThickness + 1f) + Shape.PlateauDepth + BackSlopeHeights * height;

        private float NoiseReach => Shape.Roughness + Shape.Erosion;

        private Aabb ComputeBounds()
        {
            // Every curve point pushes the box by its own reach: far behind (on its high side), little in front, and
            // past the ends by the taper. A curve's nearest-point normals lie between the sampled ones; the 15 % extra
            // reach covers the bulge between them.
            var min = new float3(float.MaxValue);
            var max = new float3(float.MinValue);
            float sign = Shape.FlipSide ? -1f : 1f;
            float margin = NoiseReach + 2f * VoxelSize;
            float reachMax = 0f;
            for (int i = 0; i < PointCount; i++)
            {
                float3 p = Position(i);
                float h = Height(i);
                int a = math.max(i - 1, 0);
                int b = math.min(i + 1, PointCount - 1);
                float2 dir = math.normalizesafe(Position(b).xz - Position(a).xz, new float2(1f, 0f));
                float2 normal = new float2(-dir.y, dir.x) * sign;
                float behind = 1.15f * ReachBehind(h) + margin;
                float front = Shape.Talus * h * _talusRun + margin;
                float along = i == 0 || i == PointCount - 1 ? h + margin : margin;
                float2 lo = math.min(p.xz + normal * behind, p.xz - normal * front);
                float2 hi = math.max(p.xz + normal * behind, p.xz - normal * front);
                lo = math.min(lo, p.xz - math.abs(dir) * along - margin);
                hi = math.max(hi, p.xz + math.abs(dir) * along + margin);
                min = math.min(min, new float3(lo.x, p.y, lo.y));
                max = math.max(max, new float3(hi.x, p.y + h, hi.y));
                reachMax = math.max(reachMax, behind);
            }

            // Gentle terrain: allow the old surface to differ from the foot by a quarter of the reach (DECISIONS T12-2).
            float slack = 0.25f * reachMax + 2f * VoxelSize;
            return new Aabb(new float3(min.x, min.y - slack, min.z), new float3(max.x, max.y + slack, max.z));
        }

        /// <summary>
        /// Fits the vertical range of <see cref="Bounds"/> to the terrain under the op: samples the topmost surface every
        /// <paramref name="step"/> metres and keeps the range from the lowest surface to the highest surface plus the
        /// cliff height, with a margin. This replaces the gentle-terrain guess of <see cref="Create"/> (a quarter of the
        /// reach above and below the nodes), so the op and its preview touch fewer bricks and follow steeper terrain.
        /// Columns whose surface lies outside twice the guessed range keep the guess on that side.
        /// </summary>
        /// <returns>False if no surface was found (the bounds stay as they are).</returns>
        public bool FitToTerrain(TerrainField field, float step = 6f)
        {
            Aabb b = _bounds;
            float guess = b.Max.y - b.Min.y;
            float searchTop = b.Max.y + 0.5f * guess;
            int searchVoxels = (int)math.ceil(2f * guess / field.VoxelSize);
            float searchBottom = searchTop - searchVoxels * field.VoxelSize;
            float lo = float.MaxValue;
            float hi = float.MinValue;
            step = math.max(step, field.VoxelSize);
            var stepVoxels = (int)math.round(step / field.VoxelSize);
            var min = (int2)math.floor(b.Min.xz / field.VoxelSize);
            var max = (int2)math.ceil(b.Max.xz / field.VoxelSize);
            for (int z = min.y; z <= max.y + stepVoxels - 1; z += stepVoxels)
            {
                for (int x = min.x; x <= max.x + stepVoxels - 1; x += stepVoxels)
                {
                    var column = new int2(math.min(x, max.x), math.min(z, max.y));
                    if (TileOperations.TrySurfaceHeight(field, column, searchTop, searchVoxels, out float h))
                    {
                        lo = math.min(lo, h);
                        hi = math.max(hi, h);
                    }
                    else if (field.GetVoxel(new int3(column.x, (int)math.floor(searchBottom / field.VoxelSize), column.y)).IsSolid)
                    {
                        hi = math.max(hi, searchTop);
                    }
                    else
                    {
                        lo = math.min(lo, searchBottom);
                    }
                }
            }

            if (lo > hi)
            {
                return false;
            }

            float hMax = 0f;
            for (int i = 0; i < PointCount; i++)
            {
                hMax = math.max(hMax, Height(i));
            }

            // The margin covers the coarse sampling on gentle slopes and the saturated band below the surface that the
            // displacement reads.
            float margin = 0.5f * step + (FieldConstants.MaxDistance + 2f) * field.VoxelSize;
            _bounds = new Aabb(new float3(b.Min.x, lo - margin, b.Min.z), new float3(b.Max.x, hi + hMax + NoiseReach + margin, b.Max.z));
            return true;
        }

        /// <inheritdoc/>
        public Aabb Bounds => _bounds;

        /// <inheritdoc/>
        public int ReadMargin => 2;

        /// <inheritdoc/>
        public void Prepare(in FieldRegion source)
        {
        }

        /// <summary>Column frame: signed distance from the curve (positive on the high side), height after the end taper, foot height.</summary>
        public void Column(float2 xz, out float s, out float height, out float footY)
        {
            float best = float.MaxValue;
            int seg = 0;
            float tRaw = 0f;
            for (int i = 0; i < PointCount - 1; i++)
            {
                float2 a = new float2(Points[i * 4], Points[i * 4 + 2]);
                float2 ab = new float2(Points[i * 4 + 4], Points[i * 4 + 6]) - a;
                float len2 = math.max(math.dot(ab, ab), 1e-12f);
                float t = math.dot(xz - a, ab) / len2;
                float d2 = math.distancesq(xz, a + ab * math.saturate(t));
                if (d2 < best)
                {
                    best = d2;
                    seg = i;
                    tRaw = t;
                }
            }

            float2 pa = new float2(Points[seg * 4], Points[seg * 4 + 2]);
            float2 pb = new float2(Points[seg * 4 + 4], Points[seg * 4 + 6]);
            float2 dir = math.normalizesafe(pb - pa, new float2(1f, 0f));
            float2 normal = new float2(-dir.y, dir.x); // left of the drawing direction
            float tc = math.saturate(tRaw);
            float beyond = 0f;
            if (seg == 0 && tRaw < 0f)
            {
                beyond = -math.dot(xz - pa, dir);
                s = math.dot(xz - pa, normal);
            }
            else if (seg == PointCount - 2 && tRaw > 1f)
            {
                beyond = math.dot(xz - pb, dir);
                s = math.dot(xz - pb, normal);
            }
            else
            {
                float2 q = math.lerp(pa, pb, tc);
                float2 side = normal;
                if (tc <= 0f && seg > 0)
                {
                    float2 prev = new float2(Points[seg * 4 - 4], Points[seg * 4 - 2]);
                    float2 d0 = math.normalizesafe(pa - prev, dir);
                    side = normal + new float2(-d0.y, d0.x);
                }
                else if (tc >= 1f && seg < PointCount - 2)
                {
                    float2 next = new float2(Points[seg * 4 + 8], Points[seg * 4 + 10]);
                    float2 d1 = math.normalizesafe(next - pb, dir);
                    side = normal + new float2(-d1.y, d1.x);
                }

                s = math.sqrt(best) * (math.dot(xz - q, side) < 0f ? -1f : 1f);
            }

            if (Shape.FlipSide)
            {
                s = -s;
            }

            float h = math.lerp(Points[seg * 4 + 3], Points[seg * 4 + 7], tc);
            footY = math.lerp(Points[seg * 4 + 1], Points[seg * 4 + 5], tc);
            float taper = math.max(h, 2f * VoxelSize);
            height = h * (1f - math.smoothstep(0f, taper, beyond));
        }

        /// <summary>Layer count function: rises by one per layer, mostly within a thin band at each layer boundary.</summary>
        private float Layers(float worldY)
        {
            float u = worldY / Shape.LayerThickness;
            float n = math.floor(u);
            return n + math.smoothstep(1f - LedgeRiser, 1f, u - n);
        }

        /// <summary>Horizontal offset of the face from its foot at height <paramref name="y"/> above the foot.</summary>
        private float FaceOffset(float height, float footY, float y)
        {
            float offset = y * _cotFace;
            if (Shape.LedgeDepth > 0f)
            {
                offset += Shape.LedgeDepth * (Layers(footY + y) - Layers(footY));
            }

            return offset;
        }

        /// <summary>Lift of the face profile at horizontal offset <paramref name="s"/> from the foot (inverse of <see cref="FaceOffset"/>).</summary>
        private float FaceLift(float s, float height, float footY, float width)
        {
            if (s <= 0f)
            {
                return 0f;
            }

            if (s >= width)
            {
                return height;
            }

            float lo = 0f;
            float hi = height;
            for (int i = 0; i < BisectionSteps; i++)
            {
                float mid = 0.5f * (lo + hi);
                if (FaceOffset(height, footY, mid) < s)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            return 0.5f * (lo + hi);
        }

        /// <summary>Lift of the terrain at a world position, in metres (0 outside the cliff).</summary>
        public float Lift(float3 p) => Lift(p, out _);

        /// <summary>Lift at a world position; <paramref name="face"/> is true on the face and the talus (not on the plateau).</summary>
        public float Lift(float3 p, out bool face)
        {
            face = false;
            Column(p.xz, out float s, out float height, out float footY);
            if (!(height > 0f))
            {
                return 0f;
            }

            float width = FaceWidth(height, footY);
            float talusHeight = Shape.Talus * height;
            float talusWidth = talusHeight * _talusRun;
            float noise = NoiseReach;
            float end = width + Shape.PlateauDepth + BackSlopeHeights * height;
            if (s < -(talusWidth + noise) || s > end)
            {
                return 0f;
            }

            float back = 1f - math.smoothstep(width + Shape.PlateauDepth, end, s);
            float sn = s;
            if (noise > 0f && s < width + noise)
            {
                float f = 1f / Shape.NoiseScale;
                if (Shape.Roughness > 0f)
                {
                    // Ridged noise squashed vertically: horizontal bands of broken rock.
                    sn += Shape.Roughness * (2f * Noise.Ridged(p * new float3(f, 2f * f, f), Shape.Seed + 0xC11Fu, 3) - 1f);
                }

                if (Shape.Erosion > 0f)
                {
                    // Low-frequency noise stretched vertically: gullies and bays along the face.
                    float fe = f / 3f;
                    sn += Shape.Erosion * Noise.Fbm(p * new float3(fe, 0.3f * fe, fe), Shape.Seed + 0xE705u, 2);
                }
            }

            float lift = FaceLift(sn, height, footY, width);
            if (talusHeight > 0f)
            {
                // Concave apron leaning on the face: quadratic from its toe up to where the face reaches the talus height
                // (average slope TalusAngle), flat beyond, where the face is higher anyway.
                float meet = FaceOffset(height, footY, talusHeight);
                float u = math.saturate((sn - meet + talusWidth) / talusWidth);
                lift = math.max(lift, talusHeight * u * u);
            }

            face = lift > 0.25f * VoxelSize && lift < height - 0.25f * VoxelSize;
            return math.max(lift, 0f) * back;
        }

        /// <inheritdoc/>
        public FieldSample Apply(int3 voxel, in Voxel current, in FieldRegion source)
        {
            var result = new FieldSample { Distance = current.DistanceVoxels, MaterialBits = current.MaterialBits };
            if (Mode == CliffOpMode.AddedVolume && current.DistanceVoxels <= -FieldConstants.MaxDistance)
            {
                // Deep rock is never added rock: max(lifted, -d) is saturated air whatever the lift.
                result.Distance = FieldConstants.MaxDistance;
                return result;
            }

            float lift = Lift((float3)voxel * VoxelSize, out bool face) / VoxelSize;
            float lifted = current.DistanceVoxels;
            if (lift > 1e-4f)
            {
                var from = (float3)voxel - new float3(0f, lift, 0f);
                lifted = source.Sample(from);
                if (lifted < 0f)
                {
                    Voxel origin = source.Get((int3)math.round(from));
                    if (face && Shape.FaceMaterial >= 0)
                    {
                        result.MaterialBits = FieldConstants.Solid((byte)Shape.FaceMaterial).MaterialBits;
                    }
                    else if (origin.IsSolid)
                    {
                        result.MaterialBits = origin.MaterialBits;
                    }
                }
            }

            result.Distance = Mode == CliffOpMode.AddedVolume ? math.max(lifted, -current.DistanceVoxels) : lifted;
            return result;
        }
    }
}
