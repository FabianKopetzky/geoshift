using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Layers;
using UnityEngine;

namespace LowPolyWorldbuilder.Debugging
{
    /// <summary>
    /// Records what streaming settles on along a fixed path (RT-18 check, T-22): moves its transform to each checkpoint,
    /// waits until nothing is queued, loading, switching or leaving, and writes the active terrain chunks with their LOD,
    /// the active collision chunks and the distant terrain state to a text file. Run the same scene in Editor Play Mode
    /// and in a player and compare the files: identical text means identical streaming.
    /// </summary>
    /// <remarks>
    /// Point the World Bootstrap's interest at this object. The output path comes from the command line
    /// (<c>-lpwTrace &lt;path&gt;</c>) or <see cref="OutputPath"/>; with <see cref="QuitWhenDone"/> a player exits afterwards.
    /// </remarks>
    [AddComponentMenu("Geoshift/Streaming Trace Recorder")]
    public sealed class StreamingTraceRecorder : MonoBehaviour
    {
        /// <summary>Command-line argument naming the output file.</summary>
        public const string TraceArgument = "-lpwTrace";

        [SerializeField] private WorldBootstrap _bootstrap;
        [SerializeField, Tooltip("Positions to visit, in order.")] private List<Vector3> _checkpoints = new List<Vector3>();
        [SerializeField, Tooltip("Output file when no -lpwTrace argument is given (empty: persistent data path).")] private string _outputPath = "";
        [SerializeField] private bool _quitWhenDone = true;
        [SerializeField, Tooltip("Frames without any change before a checkpoint counts as settled.")] private int _stableFrames = 10;
        [SerializeField, Tooltip("Give up on a checkpoint after this many seconds.")] private float _timeoutSeconds = 120f;

        private readonly List<ChunkEntry> _entries = new List<ChunkEntry>(1024);
        private readonly List<string> _lines = new List<string>(1024);

        /// <summary>The World Bootstrap whose world is recorded.</summary>
        public WorldBootstrap Bootstrap { get => _bootstrap; set => _bootstrap = value; }

        /// <summary>Positions to visit, in order.</summary>
        public List<Vector3> Checkpoints => _checkpoints;

        /// <summary>Output file when no <c>-lpwTrace</c> argument is given.</summary>
        public string OutputPath { get => _outputPath; set => _outputPath = value; }

        /// <summary>Quit the player when the trace is written.</summary>
        public bool QuitWhenDone { get => _quitWhenDone; set => _quitWhenDone = value; }

        /// <summary>True once the trace was written.</summary>
        public bool IsDone { get; private set; }

        /// <summary>The written trace (empty until done).</summary>
        public string Trace { get; private set; } = "";

        /// <summary>Where the trace is written.</summary>
        public string ResolvedOutputPath
        {
            get
            {
                string[] args = Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (args[i] == TraceArgument)
                    {
                        return args[i + 1];
                    }
                }

                return string.IsNullOrEmpty(_outputPath) ? Path.Combine(Application.persistentDataPath, "lpw_streaming_trace.txt") : _outputPath;
            }
        }

        private IEnumerator Start()
        {
            if (_checkpoints.Count > 0)
            {
                transform.position = _checkpoints[0];
            }

            float waited = 0f;
            while (_bootstrap == null || !_bootstrap.IsReady)
            {
                if (_bootstrap == null)
                {
                    _bootstrap = FindAnyObjectByType<WorldBootstrap>(); // may be added after this Start (World Scenes, T-22)
                }

                waited += Time.unscaledDeltaTime;
                if (waited > _timeoutSeconds)
                {
                    Finish("ERROR world did not load\n");
                    yield break;
                }

                yield return null;
            }

            var sb = new StringBuilder(64 * 1024);
            WorldInstance world = _bootstrap.Instance;
            sb.Append("world ").Append(world.Name).Append(" chunk ").Append(world.Grid.ChunkWorldSize).Append(" preset ").Append(world.Settings.ActivePreset).Append('\n');
            for (int i = 0; i < _checkpoints.Count; i++)
            {
                transform.position = _checkpoints[i];
                int stable = 0;
                int lastSignature = int.MinValue;
                float start = Time.realtimeSinceStartup;
                while (stable < _stableFrames)
                {
                    yield return null;
                    if (world.IsDisposed)
                    {
                        Finish(sb.Append("ERROR world unloaded\n").ToString());
                        yield break;
                    }

                    int signature = Signature(world);
                    stable = Busy(world) || signature != lastSignature ? 0 : stable + 1;
                    lastSignature = signature;
                    if (Time.realtimeSinceStartup - start > _timeoutSeconds)
                    {
                        sb.Append("TIMEOUT at checkpoint ").Append(i).Append('\n');
                        break;
                    }
                }

                Append(sb, world, i, _checkpoints[i]);
            }

            Finish(sb.ToString());
        }

        private static bool Busy(WorldInstance world)
        {
            ChunkStreamer s = world.Streamer;
            for (int layer = 0; layer < s.LayerCount; layer++)
            {
                if (s.IsScanPending(layer) || s.GetQueueLength(layer) > 0 || s.CountInState(layer, ChunkState.Loading) > 0 || s.CountInState(layer, ChunkState.Ready) > 0 ||
                    s.GetPendingReleaseCount(layer) > 0)
                {
                    return true;
                }
            }

            return world.TerrainLayer.SwitchesInFlight > 0 || (world.FarLayer != null && !world.FarLayer.IsReady);
        }

        private static int Signature(WorldInstance world)
        {
            unchecked
            {
                int h = world.Streamer.StateVersion;
                h = h * 31 + (int)world.TerrainLayer.TriangleCount;
                h = h * 31 + (world.FarLayer != null ? world.FarLayer.DrawnGroupCount * 7 + world.FarLayer.LoadedTileCount : 0);
                return h;
            }
        }

        private void Append(StringBuilder sb, WorldInstance world, int index, Vector3 position)
        {
            sb.Append("checkpoint ").Append(index).Append(' ').Append(position.x.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))
              .Append(' ').Append(position.z.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
            AppendLayer(sb, world, world.TerrainLayerIndex, "terrain", true);
            if (world.CollisionLayerIndex >= 0)
            {
                AppendLayer(sb, world, world.CollisionLayerIndex, "collision", false);
            }

            sb.Append("triangles ").Append(world.TerrainLayer.TriangleCount);
            if (world.FarLayer != null)
            {
                sb.Append(" far tiles ").Append(world.FarLayer.LoadedTileCount).Append(" groups ").Append(world.FarLayer.DrawnGroupCount)
                  .Append(" far triangles ").Append(world.FarLayer.DrawnTriangleCount);
            }

            sb.Append('\n');
        }

        private void AppendLayer(StringBuilder sb, WorldInstance world, int layer, string name, bool withLod)
        {
            world.Streamer.GetEntries(layer, _entries);
            _lines.Clear();
            for (int i = 0; i < _entries.Count; i++)
            {
                ChunkEntry e = _entries[i];
                if (e.State == ChunkState.Active)
                {
                    _lines.Add(withLod ? e.Chunk.X + "," + e.Chunk.Z + "@" + TerrainVisualLayer.GetLod(e) : e.Chunk.X + "," + e.Chunk.Z);
                }
            }

            _lines.Sort(StringComparer.Ordinal);
            sb.Append(name).Append(' ').Append(_lines.Count).Append(':');
            for (int i = 0; i < _lines.Count; i++)
            {
                sb.Append(' ').Append(_lines[i]);
            }

            sb.Append('\n');
        }

        private void Finish(string trace)
        {
            Trace = trace;
            string path = ResolvedOutputPath;
            try
            {
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                File.WriteAllText(path, trace);
                Debug.Log("[Geoshift] Streaming trace written to " + path);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            IsDone = true;
            if (_quitWhenDone && !Application.isEditor)
            {
                Application.Quit(trace.Contains("ERROR") || trace.Contains("TIMEOUT") ? 1 : 0);
            }
        }
    }
}
