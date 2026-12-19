using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Dynamics;
using LowPolyWorldbuilder.Streaming.Instancing;
using Unity.Profiling;
using UnityEngine;

namespace LowPolyWorldbuilder.Debugging
{
    /// <summary>
    /// Measures the whole world system for the T-43 performance report (NF-P01 to NF-P04, NF-P08): waits until the world
    /// has streamed in, spawns <see cref="DynamicCount"/> registered dynamic objects, then records a steady-state turn
    /// (no loading) and a walk that streams. Per frame it records the world's main-thread cost (world tick plus instanced
    /// culling callbacks), CPU and GPU frame time (<see cref="FrameTimingManager"/>), draw calls, triangles and GC
    /// allocations; memory is measured against a baseline taken before the world loads. Writes a key-value report to the
    /// path after <c>-lpwBenchmarkReport</c> (or <see cref="Application.persistentDataPath"/>) and quits a player.
    /// </summary>
    /// <remarks>
    /// Put it on the main camera of a World Scene with a <see cref="WorldBootstrap"/>. Render counters (draw calls,
    /// triangles) and GC per frame need a development player or the editor; frame timings need
    /// <c>PlayerSettings.enableFrameTimingStats</c>. The recorder allocates nothing while it measures.
    /// </remarks>
    [DefaultExecutionOrder(-10000)]
    public sealed class WorldBenchmarkRecorder : MonoBehaviour
    {
        /// <summary>Command-line argument that names the report file.</summary>
        public const string ReportArgument = "-lpwBenchmarkReport";

        private const int MaxFrames = 1 << 15;

        [SerializeField] private float _steadySeconds = 20f;
        [SerializeField] private float _walkSeconds = 40f;
        [SerializeField] private float _walkSpeed = 10f;
        [SerializeField] private float _eyeHeight = 12f;
        [SerializeField] private float _pitch = 10f;
        [SerializeField] private int _dynamicCount = 200;
        [SerializeField] private float _timeoutSeconds = 600f;
        [SerializeField] private bool _quitWhenDone = true;

        private readonly float[] _world = new float[MaxFrames];
        private readonly float[] _cpu = new float[MaxFrames];
        private readonly float[] _gpu = new float[MaxFrames];
        private readonly float[] _gc = new float[MaxFrames];
        private readonly FrameTiming[] _timing = new FrameTiming[1];
        private WorldBootstrap _bootstrap;
        private string _outputPath;
        private long _baseSystem, _baseGfx, _baseManaged;
        private ProfilerRecorder _systemMemory, _gfxMemory, _managedMemory, _drawCalls, _setPass, _triangles, _gcAlloc, _batches;

        /// <summary>Seconds of the steady-state turn.</summary>
        public float SteadySeconds { get => _steadySeconds; set => _steadySeconds = value; }

        /// <summary>Seconds of the streaming walk.</summary>
        public float WalkSeconds { get => _walkSeconds; set => _walkSeconds = value; }

        /// <summary>Dynamic objects spawned and registered around the camera.</summary>
        public int DynamicCount { get => _dynamicCount; set => _dynamicCount = value; }

        /// <summary>Quit the player when the report is written.</summary>
        public bool QuitWhenDone { get => _quitWhenDone; set => _quitWhenDone = value; }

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

                return Path.Combine(Application.persistentDataPath, "lpw_world_benchmark.txt");
            }

            set => _outputPath = value;
        }

        private void Awake()
        {
            // Baseline before the world loads (the bootstrap starts loading in Start).
            _systemMemory = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "System Used Memory");
            _gfxMemory = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Gfx Used Memory");
            _managedMemory = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Used Memory");
            _drawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            _batches = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
            _setPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            _triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            _gcAlloc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
        }

        private void OnDestroy()
        {
            _systemMemory.Dispose();
            _gfxMemory.Dispose();
            _managedMemory.Dispose();
            _drawCalls.Dispose();
            _batches.Dispose();
            _setPass.Dispose();
            _triangles.Dispose();
            _gcAlloc.Dispose();
        }

        private IEnumerator Start()
        {
            QualitySettings.vSyncCount = 0;
            Application.runInBackground = true; // a windowed player that loses focus must not pause the measurement
            Application.targetFrameRate = -1;
            yield return null;
            _baseSystem = _systemMemory.LastValue;
            _baseGfx = _gfxMemory.LastValue;
            _baseManaged = _managedMemory.LastValue;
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

            float loadSeconds = Time.realtimeSinceStartup;
            WorldInstance world = _bootstrap.Instance;
            Vector3 home = transform.position;
            GameObject[] dynamics = SpawnDynamics(world, home);
            for (float t = 0f; t < 4f; t += Time.unscaledDeltaTime)
            {
                transform.rotation = Quaternion.Euler(_pitch, t * 90f, 0f); // warm-up: shader variants, first culls, physics settles
                yield return null;
            }

            // Settle (at most two minutes): what still streams, merges or fades would otherwise be measured as steady.
            float settleStart = Time.realtimeSinceStartup;
            string settleTimeout = null;
            while (FoliageBenchmarkRecorder.Busy(world))
            {
                if (Time.realtimeSinceStartup - settleStart > 120f)
                {
                    settleTimeout = BusyReason(world);
                    break;
                }

                yield return null;
            }

            GC.Collect();
            yield return null;
            yield return null;

            // Steady state: turn in place, nothing loads.
            var steady = new Stats();
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < _steadySeconds && steady.Frames < MaxFrames)
            {
                float f = (Time.realtimeSinceStartup - start) / _steadySeconds;
                transform.SetPositionAndRotation(home, Quaternion.Euler(_pitch, f * 360f, 0f));
                yield return null;
                Record(world, ref steady);
            }

            long system = _systemMemory.LastValue, gfx = _gfxMemory.LastValue, managed = _managedMemory.LastValue;
            int steadyLoads = world.Streamer.CountInState(world.TerrainLayerIndex, Streaming.ChunkState.Loading);
            string steadyReport = Summary("steady", steady, _world, _cpu, _gpu);
            float terrainResident = TerrainTriangles(world);
            int foliageVisible = world.FoliageLayer?.Renderer?.LastCameraVisible ?? 0;
            int foliageResident = world.FoliageLayer?.Renderer?.InstanceCount ?? 0;
            int objectsResident = world.ObjectLayer?.Renderer?.InstanceCount ?? 0;

            // The same turn with the dynamic objects hidden: the world's own draw calls (NF-P02 counts terrain, foliage
            // and objects; the 200 rigidbodies are the game's renderers, one draw each per camera and shadow pass).
            SetRenderersEnabled(dynamics, false);
            var worldOnly = new Stats();
            start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < _steadySeconds * 0.5f && worldOnly.Frames < MaxFrames)
            {
                float f = (Time.realtimeSinceStartup - start) / (_steadySeconds * 0.5f);
                transform.SetPositionAndRotation(home, Quaternion.Euler(_pitch, f * 360f, 0f));
                yield return null;
                Record(world, ref worldOnly);
            }

            SetRenderersEnabled(dynamics, true);

            // Walk: streams terrain, foliage and objects as the camera moves.
            var walk = new Stats();
            start = Time.realtimeSinceStartup;
            Vector3 direction = new Vector3(1f, 0f, 0.35f).normalized;
            while (Time.realtimeSinceStartup - start < _walkSeconds && walk.Frames < MaxFrames)
            {
                float d = (Time.realtimeSinceStartup - start) * _walkSpeed;
                Vector3 p = home + direction * d;
                p.y = world.Terrain.GetApproximateHeight(p.x, p.z) + _eyeHeight;
                transform.SetPositionAndRotation(p, Quaternion.LookRotation(direction + Vector3.down * 0.15f));
                yield return null;
                Record(world, ref walk);
            }

            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(2048);
            sb.Append("load_seconds ").Append(loadSeconds.ToString("0.0", c)).Append('\n');
            if (settleTimeout != null)
            {
                sb.Append("settle_timeout ").Append(settleTimeout).Append('\n');
            }

            sb.Append(steadyReport);
            sb.Append(Summary("walk", walk, _world, _cpu, _gpu));
            sb.Append("walk_metres ").Append((_walkSeconds * _walkSpeed).ToString("0", c)).Append('\n');
            sb.Append("steady_loading_chunks ").Append(steadyLoads).Append('\n');
            sb.Append("world_only_frames ").Append(worldOnly.Frames).Append('\n');
            sb.Append("world_only_draw_calls_avg ").Append((worldOnly.DrawCallsSum / Math.Max(1.0, worldOnly.Frames)).ToString("0", c)).Append('\n');
            sb.Append("world_only_draw_calls_max ").Append(worldOnly.DrawCallsMax).Append('\n');
            sb.Append("world_only_setpass_max ").Append(worldOnly.SetPassMax).Append('\n');
            sb.Append("ram_world_mb ").Append(((system - _baseSystem) / 1048576.0).ToString("0", c)).Append('\n');
            sb.Append("ram_total_mb ").Append((system / 1048576.0).ToString("0", c)).Append('\n');
            sb.Append("managed_world_mb ").Append(((managed - _baseManaged) / 1048576.0).ToString("0", c)).Append('\n');
            sb.Append("vram_world_mb ").Append(((gfx - _baseGfx) / 1048576.0).ToString("0", c)).Append('\n');
            sb.Append("vram_total_mb ").Append((gfx / 1048576.0).ToString("0", c)).Append('\n');
            sb.Append("instanced_gpu_mb ").Append(((Gpu(world.FoliageLayer?.Renderer) + Gpu(world.ObjectLayer?.Renderer)) / 1048576.0).ToString("0", c)).Append('\n');
            sb.Append("terrain_mesh_mb ").Append((world.TerrainLayer.MeshBytes / 1048576.0).ToString("0", c)).Append('\n');
            sb.Append("terrain_triangles_shown ").Append(terrainResident.ToString("0", c)).Append('\n');
            sb.Append("terrain_chunks_active ").Append(world.TerrainLayer.ActiveChunkCount).Append('\n');
            sb.Append("far_triangles_drawn ").Append(world.FarLayer?.DrawnTriangleCount ?? 0).Append('\n');
            sb.Append("foliage_resident ").Append(foliageResident).Append('\n');
            sb.Append("foliage_visible_last ").Append(foliageVisible).Append('\n');
            sb.Append("objects_resident ").Append(objectsResident).Append('\n');
            sb.Append("dynamics ").Append(dynamics.Length).Append('\n');
            sb.Append("screen ").Append(Screen.width).Append('x').Append(Screen.height).Append('\n');
            sb.Append("gpu ").Append(SystemInfo.graphicsDeviceName).Append(" (").Append(SystemInfo.graphicsDeviceType).Append(")\n");
            sb.Append("cpu ").Append(SystemInfo.processorType.Trim()).Append(" (").Append(SystemInfo.processorCount).Append(" threads)\n");
            sb.Append("development ").Append(Debug.isDebugBuild ? 1 : 0).Append('\n');
            sb.Append("frame_timing ").Append(FrameTimingManager.IsFeatureEnabled() ? 1 : 0).Append('\n');
            sb.Append("editor ").Append(Application.isEditor ? 1 : 0).Append('\n');
            foreach (GameObject go in dynamics)
            {
                Destroy(go);
            }

            // Control: the same kind of frames without the world (the player itself, the render pipeline, this recorder).
            WorldManager.Unload(world);
            for (int i = 0; i < 60; i++)
            {
                yield return null;
            }

            int controlFrames = 0;
            start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 10f && controlFrames < MaxFrames)
            {
                transform.SetPositionAndRotation(home, Quaternion.Euler(_pitch, (Time.realtimeSinceStartup - start) * 36f, 0f));
                yield return null;
                _gc[controlFrames++] = _gcAlloc.LastValue;
            }

            sb.Append("control_frames ").Append(controlFrames).Append('\n');
            sb.Append("control_gc_bytes_median ").Append(Percentile(_gc, controlFrames, 0.5f).ToString("0", c)).Append('\n');
            sb.Append("control_gc_bytes_max ").Append(Percentile(_gc, controlFrames, 1f).ToString("0", c)).Append('\n');
            Finish(sb.ToString());
        }

        private static long Gpu(InstanceBatchRenderer renderer) => renderer?.GpuBytes ?? 0;

        private static double Finish(WorldInstance world) =>
            (world.FoliageLayer?.Renderer?.LastFrameFinishMilliseconds ?? 0) + (world.ObjectLayer?.Renderer?.LastFrameFinishMilliseconds ?? 0);

        private static string BusyReason(WorldInstance world)
        {
            var sb = new StringBuilder();
            Streaming.ChunkStreamer st = world.Streamer;
            for (int layer = 0; layer < st.LayerCount; layer++)
            {
                sb.Append("layer").Append(layer).Append(" queue ").Append(st.GetQueueLength(layer))
                    .Append(" loading ").Append(st.CountInState(layer, Streaming.ChunkState.Loading))
                    .Append(" ready ").Append(st.CountInState(layer, Streaming.ChunkState.Ready)).Append("; ");
            }

            sb.Append("merges ").Append(world.TerrainLayer?.MergesPending ?? 0).Append(" switches ").Append(world.TerrainLayer?.SwitchesInFlight ?? 0)
                .Append(" foliage reloads ").Append(world.FoliageLayer?.ReloadsInFlight ?? 0);
            return sb.ToString();
        }

        private static string Phases(Unity.Mathematics.double4 p, CultureInfo c) =>
            p.x.ToString("0.000", c) + " " + p.y.ToString("0.000", c) + " " + p.z.ToString("0.000", c) + " " + p.w.ToString("0.000", c);

        private static void SetRenderersEnabled(GameObject[] objects, bool enabled)
        {
            foreach (GameObject go in objects)
            {
                if (go != null && go.TryGetComponent(out Renderer r))
                {
                    r.enabled = enabled;
                }
            }
        }

        private GameObject[] SpawnDynamics(WorldInstance world, Vector3 home)
        {
            var result = new GameObject[_dynamicCount];
            var rng = new Core.Rng(43u, 200u);
            for (int i = 0; i < result.Length; i++)
            {
                float angle = rng.NextFloat(0f, Mathf.PI * 2f);
                float radius = rng.NextFloat(8f, 110f);
                float x = home.x + Mathf.Cos(angle) * radius, z = home.z + Mathf.Sin(angle) * radius;
                float y = world.Terrain.TryGetGroundPosition(x, z, home.y + 400f, out Vector3 ground) ? ground.y : world.Terrain.GetApproximateHeight(x, z);
                GameObject go = GameObject.CreatePrimitive(i % 2 == 0 ? PrimitiveType.Cube : PrimitiveType.Sphere);
                go.name = "LPW Benchmark Dynamic " + i;
                go.transform.position = new Vector3(x, y + 1.5f, z);
                go.AddComponent<Rigidbody>();
                world.Dynamics.Register(go, DynamicMode.Tracked, UnloadPolicy.Freeze);
                result[i] = go;
            }

            return result;
        }

        private struct Stats
        {
            public int Frames;
            public double WorldSum, WorldMax, TickMax, WorldMaxWithoutCollection, StreamerMax, FarMax, CullMax, MergeMax;
            public Unity.Mathematics.double4 StreamerPhasesAtMax, TickPhasesAtMax, TickPhasesMax;
            public Unity.Mathematics.double3 DynamicsPhasesAtMax, DynamicsPhasesMax;
            public int FramesOver1ByPhase0, FramesOver1ByPhase1, FramesOver1ByPhase2, FramesOver1ByPhase3, FramesOver1ByCull;
            public double CullAtMax, FinishAtMax, FinishMax;
            public int Collections, CollectionCount;
            public long DrawCallsMax, DrawCallsSum, BatchesMax, SetPassMax, TrianglesMax, TrianglesSum, GcBytes;
            public int GcFrames, OverBudget, TerrainTrianglesMax, FoliageVisibleMax, GpuFrames;
        }

        private void Record(WorldInstance world, ref Stats s)
        {
            double tick = world.LastTickMilliseconds;
            double cull = (world.FoliageLayer?.Renderer?.LastFrameCullMilliseconds ?? 0) + (world.ObjectLayer?.Renderer?.LastFrameCullMilliseconds ?? 0);
            double w = tick + cull;
            int i = s.Frames;
            int collections = GC.CollectionCount(0);
            bool collected = s.Frames > 0 && collections != s.CollectionCount;
            s.Collections += collected ? 1 : 0;
            s.CollectionCount = collections;
            if (!collected)
            {
                s.WorldMaxWithoutCollection = Math.Max(s.WorldMaxWithoutCollection, w);
            }

            if (world.Streamer.LastTickMilliseconds > s.StreamerMax)
            {
                s.StreamerMax = world.Streamer.LastTickMilliseconds;
                s.StreamerPhasesAtMax = world.Streamer.LastTickPhases; // scan, poll, start loads, releases + activation + layer frames
            }
            s.FarMax = Math.Max(s.FarMax, world.FarLayer?.LastTickMilliseconds ?? 0);
            s.MergeMax = Math.Max(s.MergeMax, world.TerrainLayer?.LastMergeMilliseconds ?? 0);
            s.CullMax = Math.Max(s.CullMax, cull);
            _world[i] = (float)w;
            _cpu[i] = Time.unscaledDeltaTime * 1000f;
            FrameTimingManager.CaptureFrameTimings();
            _gpu[i] = FrameTimingManager.GetLatestTimings(1, _timing) > 0 ? (float)_timing[0].gpuFrameTime : 0f;
            s.GpuFrames += _gpu[i] > 0f ? 1 : 0;
            s.WorldSum += w;
            if (w > s.WorldMax)
            {
                s.WorldMax = w;
                s.TickPhasesAtMax = world.LastTickPhases; // what the slowest frame spent its time on
                s.DynamicsPhasesAtMax = world.Dynamics?.LastTickPhases ?? default;
                s.CullAtMax = cull;
                s.FinishAtMax = Finish(world);
            }

            s.FinishMax = Math.Max(s.FinishMax, Finish(world));

            s.TickPhasesMax = Unity.Mathematics.math.max(s.TickPhasesMax, world.LastTickPhases);
            s.DynamicsPhasesMax = Unity.Mathematics.math.max(s.DynamicsPhasesMax, world.Dynamics?.LastTickPhases ?? default);
            s.TickMax = Math.Max(s.TickMax, tick);
            s.OverBudget += w > 1.0 ? 1 : 0;
            if (w > 1.0)
            {
                // Which part made a frame miss the budget: the largest one.
                Unity.Mathematics.double4 p = world.LastTickPhases;
                double most = Math.Max(Math.Max(p.x, p.y), Math.Max(Math.Max(p.z, p.w), cull));
                s.FramesOver1ByPhase0 += most == p.x ? 1 : 0;
                s.FramesOver1ByPhase1 += most == p.y ? 1 : 0;
                s.FramesOver1ByPhase2 += most == p.z ? 1 : 0;
                s.FramesOver1ByPhase3 += most == p.w ? 1 : 0;
                s.FramesOver1ByCull += most == cull ? 1 : 0;
            }
            s.DrawCallsMax = Math.Max(s.DrawCallsMax, _drawCalls.LastValue);
            s.DrawCallsSum += _drawCalls.LastValue;
            s.BatchesMax = Math.Max(s.BatchesMax, _batches.LastValue);
            s.SetPassMax = Math.Max(s.SetPassMax, _setPass.LastValue);
            s.TrianglesMax = Math.Max(s.TrianglesMax, _triangles.LastValue);
            s.TrianglesSum += _triangles.LastValue;
            s.TerrainTrianglesMax = Math.Max(s.TerrainTrianglesMax, (int)TerrainTriangles(world));
            s.FoliageVisibleMax = Math.Max(s.FoliageVisibleMax, world.FoliageLayer?.Renderer?.LastCameraVisible ?? 0);
            long gc = _gcAlloc.LastValue;
            _gc[i] = gc;
            s.GcBytes += gc;
            s.GcFrames += gc > 0 ? 1 : 0;
            s.Frames++;
        }

        private static float TerrainTriangles(WorldInstance world)
        {
            long sum = 0;
            for (int lod = 0; lod < 8; lod++)
            {
                sum += world.TerrainLayer.GetTriangleCount(lod);
            }

            return sum + (world.FarLayer?.DrawnTriangleCount ?? 0);
        }

        private string Summary(string name, Stats s, float[] world, float[] cpu, float[] gpu)
        {
            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(512);
            int n = Math.Max(1, s.Frames);
            sb.Append(name).Append("_frames ").Append(s.Frames).Append('\n');
            sb.Append(name).Append("_world_ms_avg ").Append((s.WorldSum / n).ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_world_ms_p99 ").Append(Percentile(world, s.Frames, 0.99f).ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_world_ms_max ").Append(s.WorldMax.ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_world_tick_ms_max ").Append(s.TickMax.ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_world_ms_max_without_gc_collection ").Append(s.WorldMaxWithoutCollection.ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_streamer_ms_max ").Append(s.StreamerMax.ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_tick_phases_at_world_max ").Append(Phases(s.TickPhasesAtMax, c)).Append(" cull ").Append(s.CullAtMax.ToString("0.000", c))
                .Append(" (indirect upload ").Append(s.FinishAtMax.ToString("0.000", c)).Append(")\n");
            sb.Append(name).Append("_cull_upload_ms_max ").Append(s.FinishMax.ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_tick_phases_max ").Append(Phases(s.TickPhasesMax, c)).Append('\n');
            sb.Append(name).Append("_dynamics_phases_at_world_max ").Append(s.DynamicsPhasesAtMax.x.ToString("0.000", c)).Append(' ')
                .Append(s.DynamicsPhasesAtMax.y.ToString("0.000", c)).Append(' ').Append(s.DynamicsPhasesAtMax.z.ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_dynamics_phases_max ").Append(s.DynamicsPhasesMax.x.ToString("0.000", c)).Append(' ')
                .Append(s.DynamicsPhasesMax.y.ToString("0.000", c)).Append(' ').Append(s.DynamicsPhasesMax.z.ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_frames_over_1ms_by_part ").Append(s.FramesOver1ByPhase0).Append(' ').Append(s.FramesOver1ByPhase1).Append(' ')
                .Append(s.FramesOver1ByPhase2).Append(' ').Append(s.FramesOver1ByPhase3).Append(" cull ").Append(s.FramesOver1ByCull).Append('\n');
            sb.Append(name).Append("_streamer_phases_at_max ").Append(s.StreamerPhasesAtMax.x.ToString("0.000", c)).Append(' ')
                .Append(s.StreamerPhasesAtMax.y.ToString("0.000", c)).Append(' ').Append(s.StreamerPhasesAtMax.z.ToString("0.000", c)).Append(' ')
                .Append(s.StreamerPhasesAtMax.w.ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_far_ms_max ").Append(s.FarMax.ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_merge_ms_max ").Append(s.MergeMax.ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_cull_ms_max ").Append(s.CullMax.ToString("0.000", c)).Append('\n');
            sb.Append(name).Append("_gc_collection_frames ").Append(s.Collections).Append('\n');
            sb.Append(name).Append("_world_frames_over_1ms ").Append(s.OverBudget).Append('\n');
            sb.Append(name).Append("_cpu_frame_ms_median ").Append(Percentile(cpu, s.Frames, 0.5f).ToString("0.00", c)).Append('\n');
            sb.Append(name).Append("_cpu_frame_ms_p99 ").Append(Percentile(cpu, s.Frames, 0.99f).ToString("0.00", c)).Append('\n');
            sb.Append(name).Append("_gpu_ms_median ").Append(s.GpuFrames > 0 ? Percentile(gpu, s.Frames, 0.5f).ToString("0.00", c) : "n/a").Append('\n');
            sb.Append(name).Append("_gpu_ms_p99 ").Append(s.GpuFrames > 0 ? Percentile(gpu, s.Frames, 0.99f).ToString("0.00", c) : "n/a").Append('\n');
            sb.Append(name).Append("_draw_calls_avg ").Append(s.DrawCallsSum / n).Append('\n');
            sb.Append(name).Append("_draw_calls_max ").Append(s.DrawCallsMax).Append('\n');
            sb.Append(name).Append("_batches_max ").Append(s.BatchesMax).Append('\n');
            sb.Append(name).Append("_setpass_max ").Append(s.SetPassMax).Append('\n');
            sb.Append(name).Append("_triangles_avg ").Append(s.TrianglesSum / n).Append('\n');
            sb.Append(name).Append("_triangles_max ").Append(s.TrianglesMax).Append('\n');
            sb.Append(name).Append("_terrain_triangles_max ").Append(s.TerrainTrianglesMax).Append('\n');
            sb.Append(name).Append("_foliage_visible_max ").Append(s.FoliageVisibleMax).Append('\n');
            sb.Append(name).Append("_gc_bytes ").Append(s.GcBytes).Append('\n');
            sb.Append(name).Append("_gc_frames ").Append(s.GcFrames).Append('\n');
            sb.Append(name).Append("_gc_bytes_median ").Append(Percentile(_gc, s.Frames, 0.5f).ToString("0", c)).Append('\n');
            return sb.ToString();
        }

        /// <summary>Percentile of the first <paramref name="count"/> values (sorts them in place).</summary>
        private static float Percentile(float[] values, int count, float p)
        {
            if (count <= 0)
            {
                return 0f;
            }

            Array.Sort(values, 0, count);
            return values[Math.Min(count - 1, (int)(p * (count - 1) + 0.5f))];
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

            Debug.Log("[Geoshift] World benchmark:\n" + text);
            Done = true;
            if (_quitWhenDone && !Application.isEditor)
            {
                Application.Quit();
            }
        }
    }
}
