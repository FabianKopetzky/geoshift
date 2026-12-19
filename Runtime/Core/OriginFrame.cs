using Unity.Mathematics;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// The floating origin of one loaded world (T-43, WA-09): where Unity's origin lies in absolute world coordinates.
    /// A Unity-space position <c>u</c> is the world position <c>u + Offset</c>. Baked data, chunks, culling and every
    /// internal structure use absolute world coordinates; positions that come from or go to transforms and the public API
    /// are Unity space and pass through <see cref="ToWorld"/> and <see cref="ToUnity"/>.
    /// </summary>
    /// <remarks>
    /// The offset is kept in whole metres, so it is exact in single precision up to 16,777 km and section and chunk
    /// origins (whole metres too) re-base without rounding. Owned by the world (<c>WorldInstance.Origin</c>); systems
    /// hold a reference and read it, so one shift reaches all of them.
    /// </remarks>
    public sealed class OriginFrame
    {
        /// <summary>Absolute world position of Unity's origin, in metres (whole metres).</summary>
        public double3 Offset { get; private set; }

        /// <summary><see cref="Offset"/> in single precision (exact for whole metres).</summary>
        public float3 OffsetF { get; private set; }

        /// <summary>True while the offset is zero (Unity space equals world space).</summary>
        public bool IsIdentity { get; private set; } = true;

        /// <summary>Incremented on every change of the offset.</summary>
        public int Version { get; private set; }

        /// <summary>Converts a Unity-space position to absolute world coordinates.</summary>
        public float3 ToWorld(float3 unity) => IsIdentity ? unity : unity + OffsetF;

        /// <summary>Converts absolute world coordinates to a Unity-space position.</summary>
        public float3 ToUnity(float3 world) => IsIdentity ? world : world - OffsetF;

        /// <summary>
        /// Moves the origin by <paramref name="delta"/> (rounded to whole metres) and returns the applied delta. Only the
        /// frame changes here; the world re-bases its content (<c>WorldOrigin.Shift</c>).
        /// </summary>
        internal float3 Move(float3 delta)
        {
            var applied = (float3)math.round(delta);
            if (math.all(applied == 0f))
            {
                return float3.zero;
            }

            Offset += (double3)applied;
            OffsetF = (float3)Offset;
            IsIdentity = math.all(Offset == 0.0);
            Version++;
            return applied;
        }
    }
}
