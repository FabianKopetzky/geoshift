using System.Collections.Generic;
using System.Text;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Editor.Baking;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.BakeProcessors
{
    /// <summary>
    /// Sample <see cref="IWorldBakeProcessor"/> (BK-08, T-22): logs per-chunk statistics of every bake — sections,
    /// vertices, triangles and compressed size per chunk and layer, then a summary with the heaviest chunks. Turn it on with
    /// <i>Tools &gt; Low Poly Worldbuilder &gt; Samples &gt; Log Chunk Statistics During Bake</i>.
    /// </summary>
    public sealed class ChunkStatisticsBakeProcessor : IWorldBakeProcessor
    {
        /// <summary>EditorPrefs key of the on/off switch.</summary>
        public const string EnabledKey = "LowPolyWorldbuilder.Samples.ChunkStatisticsBakeProcessor";

        private const string MenuPath = "Tools/Low Poly Worldbuilder/Samples/Log Chunk Statistics During Bake";

        private readonly List<ChunkBakeReport> _chunks = new List<ChunkBakeReport>();
        private readonly StringBuilder _log = new StringBuilder();

        /// <summary>True if the sample is switched on.</summary>
        public static bool Enabled
        {
            get => EditorPrefs.GetBool(EnabledKey, false);
            set => EditorPrefs.SetBool(EnabledKey, value);
        }

        /// <summary>The last report written (for tests), empty before the first bake.</summary>
        public string LastReport { get; private set; } = "";

        /// <inheritdoc/>
        public bool IsActive(BakeContext context) => Enabled;

        /// <inheritdoc/>
        public void OnBakeStarted(BakeContext context, BakeStatistics statistics)
        {
            _chunks.Clear();
            _log.Clear();
            _log.Append("[LPW sample] Bake of ").Append(context.Name).Append(": per-chunk statistics\n");
        }

        /// <inheritdoc/>
        public void OnChunkBaked(in ChunkBakeReport report)
        {
            _chunks.Add(report);
            ChunkBakeStats s = report.Stats;
            _log.Append(report.StepName).Append(' ').Append(report.Chunk).Append(": ").Append(s.Sections).Append(" sections, ")
                .Append(s.Vertices).Append(" vertices, ").Append(s.Triangles).Append(" triangles, ")
                .Append(s.CompressedBytes).Append(" bytes (").Append(s.RawBytes).Append(" raw)\n");
        }

        /// <inheritdoc/>
        public void OnBakeFinished(BakeContext context, BakeStatistics statistics)
        {
            _chunks.Sort((a, b) => b.Stats.Triangles.CompareTo(a.Stats.Triangles));
            _log.Append(_chunks.Count).Append(" chunks rebaked").Append(statistics.Cancelled ? " (cancelled)" : "").Append(". Heaviest:");
            for (int i = 0; i < _chunks.Count && i < 5; i++)
            {
                _log.Append(' ').Append(_chunks[i].StepName).Append(' ').Append(_chunks[i].Chunk).Append(" (").Append(_chunks[i].Stats.Triangles).Append(')');
            }

            LastReport = _log.ToString();
            Debug.Log(LastReport);
        }

        [MenuItem(MenuPath)]
        private static void ToggleMenu() => Enabled = !Enabled;

        [MenuItem(MenuPath, true)]
        private static bool ToggleMenuValidate()
        {
            Menu.SetChecked(MenuPath, Enabled);
            return true;
        }
    }
}
