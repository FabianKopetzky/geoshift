using System.Diagnostics;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>
    /// Stopwatch-based time slice for main-thread work. Call <see cref="BeginFrame"/> once per frame, then process work
    /// items while <see cref="HasTimeLeft"/> is true. Allocation free.
    /// </summary>
    public sealed class FrameBudget
    {
        private long _startTicks;

        /// <summary>Creates a budget.</summary>
        /// <param name="budgetMilliseconds">Time allowed per frame, for example 2 ms for streaming (RT-13).</param>
        public FrameBudget(double budgetMilliseconds)
        {
            BudgetMilliseconds = budgetMilliseconds;
            _startTicks = Stopwatch.GetTimestamp();
        }

        /// <summary>Time allowed per frame, in milliseconds. Can be changed at any time.</summary>
        public double BudgetMilliseconds { get; set; }

        /// <summary>Starts a new frame's time slice.</summary>
        public void BeginFrame()
        {
            _startTicks = Stopwatch.GetTimestamp();
        }

        /// <summary>Milliseconds since <see cref="BeginFrame"/>.</summary>
        public double ElapsedMilliseconds => (Stopwatch.GetTimestamp() - _startTicks) * 1000.0 / Stopwatch.Frequency;

        /// <summary>Milliseconds left in this frame's slice (may be negative).</summary>
        public double RemainingMilliseconds => BudgetMilliseconds - ElapsedMilliseconds;

        /// <summary>True while the slice has time left.</summary>
        public bool HasTimeLeft => ElapsedMilliseconds < BudgetMilliseconds;

        /// <summary>True when the slice is used up.</summary>
        public bool IsExhausted => !HasTimeLeft;
    }
}
