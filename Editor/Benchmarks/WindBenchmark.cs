using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Debugging;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Foliage;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace LowPolyWorldbuilder.Editor.Benchmarks
{
    /// <summary>
    /// T-27 review gate (WI-02): what wind costs the CPU. Builds the T-24 benchmark world (<see cref="FoliageRenderBenchmark"/>),
    /// puts a <see cref="WindBenchmarkRecorder"/> on its camera, bakes, builds a Windows player with Frame Timing Stats and
    /// runs it windowed at 1920 × 1080: grass only, wind switched between High and Off every second, main-thread CPU time
    /// per frame. The report goes to <c>Docs/Benchmarks/T-27_Wind.md</c>.
    /// </summary>
    /// <remarks>
    /// Run with <c>-executeMethod LowPolyWorldbuilder.Editor.Benchmarks.WindBenchmark.RunFromCommandLine -quit</c> (without
    /// <c>-nographics</c>). It recreates the T-24 world in <see cref="FoliageRenderBenchmark.Folder"/>.
    /// </remarks>
    public static class WindBenchmark
    {
        /// <summary>Folder of the report and the player (<c>&lt;project&gt;/Logs/LPW/WindBenchmark</c>).</summary>
        public static string OutputFolder => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", "LPW", "WindBenchmark");

        /// <summary>Batch-mode entry point.</summary>
        public static void RunFromCommandLine()
        {
            int code;
            try
            {
                code = Run() ? 0 : 1;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                code = 1;
            }

            EditorApplication.Exit(code);
        }

        /// <summary>Creates the world, bakes, builds and runs the player and writes the report. True on success.</summary>
#if !GEOSHIFT_PACKAGE
        [MenuItem("Window/Geoshift/Development/Run Wind Benchmark (T-27)")]
#endif
        public static bool Run()
        {
            if (!FoliagePackAssets.Available)
            {
                Debug.LogError("[Geoshift] Wind benchmark: the Low Poly Nature Pack - Lite is not imported.");
                return false;
            }

            Directory.CreateDirectory(OutputFolder);
            var log = new StringBuilder();
            var clock = Stopwatch.StartNew();
            FoliageRenderBenchmark.CreateScene(out long instances, out FoliageType[] types);
            Camera camera = Camera.main;
            UnityEngine.Object.DestroyImmediate(camera.GetComponent<FoliageBenchmarkRecorder>());
            camera.gameObject.AddComponent<WindBenchmarkRecorder>();
            EditorSceneManager.MarkSceneDirty(camera.gameObject.scene);
            EditorSceneManager.SaveScene(camera.gameObject.scene);
            log.AppendLine("scene ready " + Seconds(clock) + " s, " + instances.ToString("N0", CultureInfo.InvariantCulture) + " instances; grass wind mode " + types[0].WindMode);

            int bake = BakeCommand.RunWithArgs(new[] { "-lpwWorld", FoliageRenderBenchmark.WorldPath, "-lpwClean" });
            log.AppendLine("BakeCommand exit code " + bake + " at " + Seconds(clock) + " s");
            if (bake != 0)
            {
                Debug.LogError("[Geoshift] Wind benchmark: bake failed.\n" + log);
                return false;
            }

            string playerFolder = Path.Combine(OutputFolder, "Player");
            string exe = Path.Combine(playerFolder, "LPWWindBenchmark.exe");
            bool timingStats = PlayerSettings.enableFrameTimingStats;
            BuildReport report;
            try
            {
                PlayerSettings.enableFrameTimingStats = true;
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { FoliageRenderBenchmark.ScenePath },
                    locationPathName = exe,
                    target = BuildTarget.StandaloneWindows64,
                    targetGroup = BuildTargetGroup.Standalone,
                    options = BuildOptions.None,
                });
            }
            finally
            {
                PlayerSettings.enableFrameTimingStats = timingStats;
            }

            if (report == null || report.summary.result != BuildResult.Succeeded)
            {
                Debug.LogError("[Geoshift] Wind benchmark: build failed.\n" + log);
                return false;
            }

            log.AppendLine("build " + report.summary.totalTime.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
            string reportPath = Path.Combine(OutputFolder, "player_report.txt");
            if (File.Exists(reportPath))
            {
                File.Delete(reportPath);
            }

            var start = new ProcessStartInfo(exe, "-screen-width 1920 -screen-height 1080 -screen-fullscreen 0 " + WindBenchmarkRecorder.ReportArgument + " \"" + reportPath +
                                                  "\" -logFile \"" + Path.Combine(OutputFolder, "player.log") + "\"")
            {
                UseShellExecute = false,
            };
            using (Process player = Process.Start(start))
            {
                if (player == null || !player.WaitForExit(8 * 60 * 1000))
                {
                    player?.Kill();
                    Debug.LogError("[Geoshift] Wind benchmark: the player did not finish.\n" + log);
                    return false;
                }
            }

            string result = File.Exists(reportPath) ? File.ReadAllText(reportPath) : "ERROR no report";
            WriteReport(result, instances, log.ToString());
            Debug.Log("[Geoshift] Wind benchmark:\n" + log + result);
            return !result.Contains("ERROR");
        }

        private static void WriteReport(string result, long instances, string log)
        {
            string docs = Path.Combine(Application.dataPath, "LowPolyWorldbuilder", "Docs", "Benchmarks", "T-27_Wind.md");
            var sb = new StringBuilder();
            sb.AppendLine("# T-27 Wind CPU benchmark");
            sb.AppendLine();
            sb.AppendLine("Generated by `WindBenchmark` (" + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "). Windows player,");
            sb.AppendLine("1920 × 1080 windowed, VSync off, Frame Timing Stats on. The T-24 benchmark world (" + instances.ToString("N0", CultureInfo.InvariantCulture) +
                          " instances) with bushes and trees hidden, so every drawn instance is grass with Wind Mode Grass. The camera stands still");
            sb.AppendLine("10 m above the centre; the wind quality switches between High (gusts, flutter, detail distance 1000 m) and Off every second,");
            sb.AppendLine("the first 20 frames after each switch are skipped. `cpu_main` is `FrameTiming.cpuMainThreadFrameTime`; `cpu_main_work`");
            sb.AppendLine("subtracts the present wait. Gate: wind adds no measurable CPU frame time (±0.1 ms).");
            sb.AppendLine();
            sb.AppendLine("```");
            sb.Append(result);
            sb.AppendLine("```");
            sb.AppendLine();
            sb.AppendLine("Run log:");
            sb.AppendLine();
            sb.AppendLine("```");
            sb.Append(log);
            sb.AppendLine("```");
            File.WriteAllText(docs, sb.ToString());
        }

        private static string Seconds(Stopwatch clock) => clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
    }
}
