using Unity.Mathematics;

namespace LowPolyWorldbuilder.Wind
{
    /// <summary>The blended wind parameters at a position, before gusts and turbulence (see <see cref="WindSystem.StateAt"/>).</summary>
    public struct WindState
    {
        /// <summary>Direction times strength.</summary>
        public float3 Vector;

        /// <summary>Gust travel speed in metres per second.</summary>
        public float Speed;

        /// <summary>Sideways variation, as a share of the strength.</summary>
        public float Turbulence;

        /// <summary>Gust pulse amount.</summary>
        public float Gust;
    }
}
