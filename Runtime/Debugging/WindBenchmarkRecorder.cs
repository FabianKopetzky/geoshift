using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming.Instancing;
using UnityEngine;

namespace LowPolyWorldbuilder.Debugging
{
    /// <summary>
    /// Measures what wind costs the CPU for the T-27 gate (WI-02): waits until the world has streamed in, draws only the
    /// grass (bush and tree draw distances 0), then switches the wind between High and Off every <see cref="SegmentSeconds"/>
    /// with the camera still, and records the main-thread CPU time of each frame from <see cref="FrameTimingManager"/>.
    /// Writes a report to the path after <c>-lpwWindReport</c> (or <see cref="Application.persistentDataPath"/>) and quits a
    /// player. Needs <i>Frame Timing Stats</i> in the player settings (the benchmark build turns it on).
    /// </summary>
    public sealed class WindBenchmarkRecorder : MonoBehaviour
    {
        /// <summary>Command-line argument that names the report file.</summary>
        public const string ReportArgument = "-lpwWindReport";

        private const int SettleFrames = 20;

        [SerializeField] private float _seconds = 60f;
        [SerializeField] private float _segmentSeconds = 1f;
        [SerializeField] private float _pitch = 12f;
        [SerializeField] private float _timeoutSeconds = 240f;
        [SerializeField] private bool _quitWhenDone = true;
        private readonly FrameTiming[] _timing = new FrameTiming[1];
        private readonly double[][] _main = { new double[1 << 15], new double[1 << 15] };
        private readonly double[][] _work = { new double[1 << 15], new double[1 << 15] };
        private readonly double[][] _render = { new double[1 << 15], new double[1 << 15] };
        private readonly double[][] _frame = { new double[1 << 15], new double[1 << 15] };
        private readonly int[] _count = new int[2];
        private readonly long[] _visible = new long[2];
        private WorldBootstrap _bootstrap;
        private string _outputPath;

        /// <summary>Measured seconds (both modes together).</summary>
        public float Seconds { get => _seconds; set => _seconds = value; }

        /// <summary>Seconds per wind mode before switching.</summary>
        public float SegmentSeconds { get => _segmentSeconds; set => _segmentSeconds = value; }

        /// <summary>True once the report is written.</summary>
        public bool Done { get; private set; }

        /// <summary>The report text (after <see cref="Done"/>).</summary>
        public string Report { get; private set; }

        /// <summary>Report file: the path after <see cref="ReportArgument"/>, else a file in <see cref="Application.persistentDataPath"/>.</summary>
        public string OutputPath
        {
            get
            {
                if (!string.IsNullOrEmpty(_outputPath))
                {
                    return _outputPath;
                }

                string[] args = Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (args[i] == ReportArgument)
                    {
                        return args[i + 1];
                    }
                }

                return Path.Combine(Application.persistentDataPath, "lpw_wind_benchmark.txt");
            }

            set => _outputPath = value;
        }

        private IEnumerator Start()
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            transform.rotation = Quaternion.Euler(_pitch, 0f, 0f);
            float waited = 0f;
            while (_bootstrap == null || !_bootstrap.IsReady || FoliageBenchmarkRecorder.Busy(_bootstrap.Instance))
            {
                if (_bootstrap == null)
                {
                    _bootstrap = FindAnyObjectByType<WorldBootstrap>();
                }

                waited += Time.unscaledDeltaTime;
                if (waited > _timeoutSeconds)
                {
                    Finish("ERROR world did not load\n");
                    yield break;
                }

                yield return null;
            }

            WorldInstance world = _bootstrap.Instance;
            InstanceBatchRenderer renderer = world.FoliageLayer?.Renderer;
            if (renderer == null)
            {
                Finish("ERROR world has no foliage layer\n");
                yield break;
            }

            // Grass only: every drawn instance is wind-animated grass.
            FoliageSettings foliage = world.Settings.Foliage;
            foliage.BushDistanceScale = 0f;
            foliage.TreeDistanceScale = 0f;
            foliage.OtherDistanceScale = 0f;
            world.Settings.Foliage = foliage;
            for (int i = 0; i < 30 || FoliageBenchmarkRecorder.Busy(world); i++)
            {
                yield return null;
            }

            // Warm-up in both modes.
            for (int mode = 0; mode < 2; mode++)
            {
                SetWind(world, mode == 0);
                for (float t = 0f; t < 2f; t += Time.unscaledDeltaTime)
                {
                    yield return null;
                }
            }

            long gcBefore = GC.CollectionCount(0);
            float start = Time.realtimeSinceStartup;
            int segment = 0;
            while (Time.realtimeSinceStartup - start < _seconds)
            {
                int mode = segment & 1; // 0 = wind High, 1 = wind Off
                SetWind(world, mode == 0);
                float segmentStart = Time.realtimeSinceStartup;
                int frame = 0;
                while (Time.realtimeSinceStartup - segmentStart < _segmentSeconds)
                {
                    yield return null;
                    FrameTimingManager.CaptureFrameTimings();
                    if (++frame <= SettleFrames || FrameTimingManager.GetLatestTimings(1, _timing) < 1 || _count[mode] >= _main[mode].Length)
                    {
                        continue;
                    }

                    FrameTiming f = _timing[0];
                    int n = _count[mode]++;
                    _main[mode][n] = f.cpuMainThreadFrameTime;
                    _work[mode][n] = f.cpuMainThreadFrameTime - f.cpuMainThreadPresentWaitTime;
                    _render[mode][n] = f.cpuRenderThreadFrameTime;
                    _frame[mode][n] = Time.unscaledDeltaTime * 1000.0;
                    _visible[mode] += renderer.LastCameraVisible;
                }

                segment++;
            }

            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(2048);
            sb.Append("segments ").Append(segment).Append(" of ").Append(_segmentSeconds.ToString("0.0", c)).Append(" s, first ").Append(SettleFrames)
                .Append(" frames of each skipped\n");
            Append(sb, "wind_high", 0, c);
            Append(sb, "wind_off", 1, c);
            if (_count[0] == 0 || _count[1] == 0 || Median(_main[0], _count[0]) <= 0.0)
            {
                sb.Append("ERROR no frame timings (enable Frame Timing Stats)\n");
            }

            sb.Append("delta_cpu_main_median_ms ").Append((Median(_main[0], _count[0]) - Median(_main[1], _count[1])).ToString("0.000", c)).Append('\n');
            sb.Append("delta_cpu_main_mean_ms ").Append((Mean(_main[0], _count[0]) - Mean(_main[1], _count[1])).ToString("0.000", c)).Append('\n');
            sb.Append("delta_cpu_main_work_median_ms ").Append((Median(_work[0], _count[0]) - Median(_work[1], _count[1])).ToString("0.000", c)).Append('\n');
            sb.Append("delta_frame_median_ms ").Append((Median(_frame[0], _count[0]) - Median(_frame[1], _count[1])).ToString("0.000", c)).Append('\n');
            sb.Append("gc_collections ").Append(GC.CollectionCount(0) - gcBefore).Append('\n');
            sb.Append("screen ").Append(Screen.width).Append('x').Append(Screen.height).Append('\n');
            sb.Append("gpu ").Append(SystemInfo.graphicsDeviceName).Append(" (").Append(SystemInfo.graphicsDeviceType).Append(")\n");
            sb.Append("cpu ").Append(SystemInfo.processorType).Append('\n');
            sb.Append("editor ").Append(Application.isEditor ? 1 : 0).Append('\n');
            Finish(sb.ToString());
        }

        private static void SetWind(WorldInstance world, bool on)
        {
            // Directly on the wind system: a settings change would also re-apply streaming and foliage settings.
            world.Wind.Quality = on ? WindQuality.High : WindQuality.Off;
            world.Wind.SimplifyDistance = 1000f;
        }

        private void Append(StringBuilder sb, string name, int mode, CultureInfo c)
        {
            int n = _count[mode];
            sb.Append(name).Append("_frames ").Append(n).Append('\n');
            sb.Append(name).Append("_visible_avg ").Append(n > 0 ? _visible[mode] / n : 0).Append('\n');
            sb.Append(name).Append("_cpu_main_median_ms ").Append(Median(_main[mode], n).ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_cpu_main_mean_ms ").Append(Mean(_main[mode], n).ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_cpu_main_work_median_ms ").Append(Median(_work[mode], n).ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_cpu_render_median_ms ").Append(Median(_render[mode], n).ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_frame_median_ms ").Append(Median(_frame[mode], n).ToString("0.000", c)).Append('\n');
        }

        private static double Median(double[] values, int n)
        {
            if (n == 0)
            {
                return 0.0;
            }

            var copy = new double[n];
            Array.Copy(values, copy, n);
            Array.Sort(copy);
            return copy[n / 2];
        }

        private static double Mean(double[] values, int n)
        {
            double sum = 0.0;
            for (int i = 0; i < n; i++)
            {
                sum += values[i];
            }

            return n > 0 ? sum / n : 0.0;
        }

        private void Finish(string text)
        {
            Report = text;
            try
            {
                string path = OutputPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                File.WriteAllText(path, text);
            }
            catch (IOException e)
            {
                Debug.LogException(e);
            }

            Debug.Log("[Geoshift] Wind benchmark:\n" + text);
            Done = true;
            if (_quitWhenDone && !Application.isEditor)
            {
                Application.Quit();
            }
        }
    }
}
