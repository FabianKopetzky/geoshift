using System.Collections.Generic;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Editor.Brushes
{
    /// <summary>One brush application along a stroke.</summary>
    public struct BrushDab
    {
        /// <summary>World position.</summary>
        public float3 Position;

        /// <summary>Surface normal, interpolated along the cursor path.</summary>
        public float3 Normal;

        /// <summary>Index within the stroke, starting at 0. Seeds the per-dab jitter, so jitter does not depend on mouse speed.</summary>
        public int Index;

        /// <summary>Path length from the stroke start, in metres.</summary>
        public float StrokeDistance;
    }

    /// <summary>
    /// Turns a cursor path into dabs at a fixed spacing along the path (T-08): the first dab at the start point, then one
    /// every <see cref="Spacing"/> metres of path length. Dab positions depend only on the path, not on how often or how
    /// fast it was sampled.
    /// </summary>
    public sealed class BrushStrokeSampler
    {
        private float3 _last;
        private float3 _lastNormal;
        private float _travelled;
        private float _nextDabAt;
        private int _count;

        /// <summary>Distance between dabs in metres.</summary>
        public float Spacing { get; private set; }

        /// <summary>True between <see cref="Begin"/> and <see cref="End"/>.</summary>
        public bool Active { get; private set; }

        /// <summary>Dabs emitted in the current stroke.</summary>
        public int DabCount => _count;

        /// <summary>Path length of the current stroke in metres.</summary>
        public float Length => _travelled;

        /// <summary>Starts a stroke and emits its first dab at <paramref name="position"/>.</summary>
        /// <param name="position">Cursor position.</param>
        /// <param name="normal">Surface normal at the cursor.</param>
        /// <param name="spacing">Distance between dabs in metres (clamped to at least 1 mm).</param>
        /// <param name="output">Receives the dab.</param>
        public void Begin(float3 position, float3 normal, float spacing, List<BrushDab> output)
        {
            Spacing = math.max(spacing, 1e-3f);
            Active = true;
            _last = position;
            _lastNormal = normal;
            _travelled = 0f;
            _count = 0;
            Emit(position, normal, output);
            _nextDabAt = Spacing;
        }

        /// <summary>Extends the path to <paramref name="position"/> and emits every dab that falls on the new segment.</summary>
        /// <returns>Number of dabs added to <paramref name="output"/>.</returns>
        public int MoveTo(float3 position, float3 normal, List<BrushDab> output)
        {
            if (!Active)
            {
                return 0;
            }

            float3 delta = position - _last;
            float length = math.length(delta);
            if (length <= 0f)
            {
                _lastNormal = normal;
                return 0;
            }

            int added = 0;
            float segmentStart = _travelled;
            float segmentEnd = _travelled + length;
            while (_nextDabAt <= segmentEnd)
            {
                float f = (_nextDabAt - segmentStart) / length;
                float3 n = math.normalizesafe(math.lerp(_lastNormal, normal, f), normal);
                Emit(_last + delta * f, n, output);
                _nextDabAt += Spacing;
                added++;
            }

            _travelled = segmentEnd;
            _last = position;
            _lastNormal = normal;
            return added;
        }

        /// <summary>Ends the stroke.</summary>
        public void End() => Active = false;

        private void Emit(float3 position, float3 normal, List<BrushDab> output)
        {
            output.Add(new BrushDab { Position = position, Normal = normal, Index = _count, StrokeDistance = _count == 0 ? 0f : _nextDabAt });
            _count++;
        }
    }
}
