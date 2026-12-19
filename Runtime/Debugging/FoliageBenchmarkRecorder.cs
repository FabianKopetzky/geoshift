using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Instancing;
using UnityEngine;

namespace LowPolyWorldbuilder.Debugging
{
    /// <summary>
    /// Measures foliage rendering for the T-24 gate (FO-32): waits until the world has streamed in, then turns the camera
    /// once around over <see cref="Seconds"/> seconds and records frame times, drawn instances and draw commands. Writes a
    /// report to the path after <c>-lpwFoliageReport</c> (or <see cref="Application.persistentDataPath"/>) and quits a
    /// player. Put it on the camera of a World Scene.
    /// </summary>
    public sealed class FoliageBenchmarkRecorder : MonoBehaviour
    {
        /// <summary>Command-line argument that names the report file.</summary>
        public const string ReportArgument = "-lpwFoliageReport";

        [SerializeField] private float _seconds = 30f;
        [SerializeField] private float _pitch = 12f;
        [SerializeField] private float _timeoutSeconds = 180f;
        [SerializeField] private bool _quitWhenDone = true;
        private WorldBootstrap _bootstrap;
        private string _outputPath;
        private float[] _frames = new float[1 << 16];

        /// <summary>Length of the measured turn in seconds.</summary>
        public float Seconds { get => _seconds; set => _seconds = value; }

        /// <summary>Downward camera angle in degrees.</summary>
        public float Pitch { get => _pitch; set => _pitch = value; }

        /// <summary>Quit the player when the report is written.</summary>
        public bool QuitWhenDone { get => _quitWhenDone; set => _quitWhenDone = value; }

        /// <summary>True once the report is written.</summary>
        public bool Done { get; private set; }

        /// <summary>The report text (after <see cref="Done"/>).</summary>
        public string Report { get; private set; }

        /// <summary>
        /// Report file. Defaults to the path after <see cref="ReportArgument"/> on the command line, else a file in
        /// <see cref="Application.persistentDataPath"/>.
        /// </summary>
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

                return Path.Combine(Application.persistentDataPath, "lpw_foliage_benchmark.txt");
            }

            set => _outputPath = value;
        }

        private IEnumerator Start()
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            float waited = 0f;
            while (_bootstrap == null || !_bootstrap.IsReady || Busy(_bootstrap.Instance))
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

            // A batch-mode editor presents no Game view, so nothing renders: draw the camera into a 1080p target each frame.
            Camera view = GetComponent<Camera>();
            RenderTexture target = null;
            if (Application.isBatchMode && view != null)
            {
                target = new RenderTexture(1920, 1080, 24);
                view.targetTexture = target;
            }

            // Warm-up turn (shader variants, first culls), then the measured turn.
            Vector3 position = transform.position;
            for (float t = 0f; t < 3f; t += Time.unscaledDeltaTime)
            {
                transform.rotation = Quaternion.Euler(_pitch, t * 120f, 0f);
                RenderManually(view, target);
                yield return null;
            }

            int frames = 0;
            long gcBefore = GC.CollectionCount(0);
            float start = Time.realtimeSinceStartup;
            int minVisible = int.MaxValue, maxCommands = 0, minCommands = int.MaxValue;
            long sumVisible = 0;
            while (Time.realtimeSinceStartup - start < _seconds && frames < _frames.Length)
            {
                float f = (Time.realtimeSinceStartup - start) / _seconds;
                transform.SetPositionAndRotation(position, Quaternion.Euler(_pitch, f * 360f, 0f));
                RenderManually(view, target);
                yield return null;
                _frames[frames] = Time.unscaledDeltaTime;
                int visible = renderer.LastCameraVisible;
                minVisible = Math.Min(minVisible, visible);
                sumVisible += visible;
                maxCommands = Math.Max(maxCommands, renderer.LastCameraDrawCommands);
                minCommands = Math.Min(minCommands, renderer.LastCameraDrawCommands);
                frames++;
            }

            double elapsed = Time.realtimeSinceStartup - start;
            Array.Sort(_frames, 0, frames);
            float worst1 = _frames[Math.Max(0, frames - 1 - frames / 100)];
            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(1024);
            sb.Append("frames ").Append(frames).Append('\n');
            sb.Append("seconds ").Append(elapsed.ToString("0.00", c)).Append('\n');
            sb.Append("fps_avg ").Append((frames / elapsed).ToString("0.0", c)).Append('\n');
            sb.Append("fps_1pct_low ").Append((1.0 / Math.Max(1e-6f, worst1)).ToString("0.0", c)).Append('\n');
            sb.Append("frame_ms_median ").Append((_frames[frames / 2] * 1000f).ToString("0.00", c)).Append('\n');
            sb.Append("visible_min ").Append(minVisible).Append('\n');
            sb.Append("visible_avg ").Append(frames > 0 ? sumVisible / frames : 0).Append('\n');
            sb.Append("draw_commands_min ").Append(minCommands).Append('\n');
            sb.Append("draw_commands_max ").Append(maxCommands).Append('\n');
            sb.Append("shadow_visible_last ").Append(renderer.LastShadowVisible).Append('\n');
            sb.Append("resident_instances ").Append(renderer.InstanceCount).Append('\n');
            sb.Append("groups ").Append(renderer.GroupCount).Append('\n');
            sb.Append("gpu_mb ").Append((renderer.GpuBytes / 1048576.0).ToString("0.0", c)).Append('\n');
            sb.Append("gc_collections ").Append(GC.CollectionCount(0) - gcBefore).Append('\n');
            sb.Append("screen ").Append(target != null ? target.width : Screen.width).Append('x').Append(target != null ? target.height : Screen.height)
                .Append(target != null ? " (render texture, batch mode)" : string.Empty).Append('\n');
            if (target != null)
            {
                view.targetTexture = null;
                target.Release();
                Destroy(target);
            }

            sb.Append("gpu ").Append(SystemInfo.graphicsDeviceName).Append(" (").Append(SystemInfo.graphicsDeviceType).Append(")\n");
            sb.Append("cpu ").Append(SystemInfo.processorType).Append('\n');
            sb.Append("editor ").Append(Application.isEditor ? 1 : 0).Append('\n');
            Finish(sb.ToString());
        }

        private static void RenderManually(Camera view, RenderTexture target)
        {
            if (target != null)
            {
                view.Render();
            }
        }

        internal static bool Busy(WorldInstance world)
        {
            if (world == null)
            {
                return true;
            }

            ChunkStreamer s = world.Streamer;
            for (int layer = 0; layer < s.LayerCount; layer++)
            {
                if (s.IsScanPending(layer) || s.GetQueueLength(layer) > 0 || s.CountInState(layer, ChunkState.Loading) > 0 || s.CountInState(layer, ChunkState.Ready) > 0)
                {
                    return true;
                }
            }

            // Merged far terrain still being rebuilt and LOD cross-fades also cost frame time (T-43).
            if (world.TerrainLayer != null && (world.TerrainLayer.MergesPending > 0 || world.TerrainLayer.SwitchesInFlight > 0))
            {
                return true;
            }

            return world.FoliageLayer != null && world.FoliageLayer.ReloadsInFlight > 0;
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

            Debug.Log("[Geoshift] Foliage benchmark:\n" + text);
            Done = true;
            if (_quitWhenDone && !Application.isEditor)
            {
                Application.Quit();
            }
        }
    }
}
