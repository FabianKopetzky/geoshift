using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Wind
{
    /// <summary>
    /// The wind of a world (T-27, WI-01 to WI-07): global wind plus up to <see cref="MaxZones"/> zones, evaluated on the GPU
    /// from global shader data (<c>Shaders/Include/LPWWind.hlsl</c>) and on the CPU by <see cref="Sample(float3)"/>.
    /// </summary>
    /// <remarks>
    /// Each frame <see cref="Tick"/> advances the wind time and collects the active zones (highest priority first when there
    /// are more than <see cref="ZoneLimit"/>), and <see cref="Upload"/> writes the shader globals: time and global wind every
    /// frame (a few vectors), the zone array only when a zone changed. Nothing is done per instance and nothing allocates
    /// after the first upload. Zones are applied from low to high priority; an additive zone adds its wind, an override zone
    /// replaces the wind beneath it, both weighted by the zone's falloff. Gusts come from a tileable noise texture that
    /// scrolls along the wind; the CPU samples the same texels, so gameplay wind matches what foliage shows at High quality.
    /// </remarks>
    public sealed class WindSystem : IDisposable
    {
        /// <summary>Zones the shaders evaluate at most (size of the zone array).</summary>
        public const int MaxZones = 16;

        /// <summary>Shader vectors per zone in <c>_LPW_WindZones</c>.</summary>
        public const int VectorsPerZone = 5;

        /// <summary>Seed of the gust noise (fixed, so every world and the editor preview show the same gusts).</summary>
        public const uint NoiseSeed = 0x57494E44u;

        private static readonly int ParamsId = Shader.PropertyToID("_LPW_WindParams");
        private static readonly int Global0Id = Shader.PropertyToID("_LPW_WindGlobal0");
        private static readonly int Global1Id = Shader.PropertyToID("_LPW_WindGlobal1");
        private static readonly int ZonesId = Shader.PropertyToID("_LPW_WindZones");
        private static readonly int NoiseId = Shader.PropertyToID("_LPW_WindNoise");
        private static readonly int OriginId = Shader.PropertyToID("_LPW_WindOrigin");

        private readonly List<IWindZoneSource> _sources = new List<IWindZoneSource>();
        private readonly WindZoneData[] _active = new WindZoneData[MaxZones];
        private readonly Vector4[] _packed = new Vector4[MaxZones * VectorsPerZone];
        private readonly Vector4[] _uploaded = new Vector4[MaxZones * VectorsPerZone];
        private WindNoise _noise;
        private Texture2D _texture;
        private int _activeCount;
        private int _uploadedCount = -1;
        private int _zoneLimit = MaxZones;
        private bool _disposed;

        /// <summary>The global wind.</summary>
        public WindParameters Global { get; set; } = WindParameters.Default;

        /// <summary>Quality of the GPU animation (WI-07). Does not change <see cref="Sample(float3)"/>.</summary>
        public WindQuality Quality { get; set; } = WindQuality.High;

        /// <summary>Beyond this distance from the camera, foliage sways without gust noise and flutter (simplified wind, WI-07).</summary>
        public float SimplifyDistance { get; set; } = 80f;

        /// <summary>Most zones evaluated, 1 to <see cref="MaxZones"/> (WI-02). Lower values cost less on the GPU.</summary>
        public int ZoneLimit
        {
            get => _zoneLimit;
            set => _zoneLimit = math.clamp(value, 1, MaxZones);
        }

        /// <summary>Wind time in seconds, advanced by <see cref="Tick"/>. Shaders and the CPU sampler use the same time.</summary>
        public float Time { get; set; }

        /// <summary>
        /// World X and Z of Unity's origin (the floating origin, T-43). Zones and sample positions are Unity space; the gust
        /// noise is laid out in world coordinates, so it does not jump when the origin shifts.
        /// </summary>
        public double2 Origin { get; set; }

        /// <summary>The origin wrapped to one gust noise tile (the noise repeats), small enough for single precision.</summary>
        private float2 NoiseOrigin()
        {
            double size = math.max(1f, Global.NoiseScale);
            double2 o = Origin;
            return (float2)(o - math.floor(o / size) * size);
        }

        /// <summary>Zones collected by the last <see cref="Tick"/> (or <see cref="CollectZones"/>).</summary>
        public int ActiveZoneCount => _activeCount;

        /// <summary>Times <see cref="Upload"/> wrote the zone array (it writes only when a zone changed).</summary>
        public int ZoneUploads { get; private set; }

        /// <summary>Registered zone sources, active or not.</summary>
        public IReadOnlyList<IWindZoneSource> Sources => _sources;

        /// <summary>The gust noise (generated on first use).</summary>
        public WindNoise Noise => _noise ?? (_noise = new WindNoise(NoiseSeed));

        /// <summary>Registers a zone source (ignored if already registered).</summary>
        public void AddZone(IWindZoneSource zone)
        {
            if (zone != null && !_sources.Contains(zone))
            {
                _sources.Add(zone);
            }
        }

        /// <summary>Unregisters a zone source.</summary>
        public bool RemoveZone(IWindZoneSource zone) => _sources.Remove(zone);

        /// <summary>Advances the time by <paramref name="deltaTime"/> and collects the active zones. Allocation-free.</summary>
        public void Tick(float deltaTime)
        {
            Time += math.max(0f, deltaTime);
            CollectZones();
        }

        /// <summary>
        /// Gathers the active zones: the <see cref="ZoneLimit"/> with the highest priority, ordered from low to high priority
        /// (registration order among equal priorities). Destroyed components are unregistered.
        /// </summary>
        public void CollectZones()
        {
            _activeCount = 0;
            for (int i = 0; i < _sources.Count; i++)
            {
                IWindZoneSource source = _sources[i];
                if (source == null || (source is UnityEngine.Object o && o == null))
                {
                    _sources.RemoveAt(i--);
                    continue;
                }

                if (!source.IsZoneActive)
                {
                    continue;
                }

                WindZoneData zone = source.Zone;
                if (_activeCount == _zoneLimit)
                {
                    if (zone.Priority < _active[0].Priority)
                    {
                        continue;
                    }

                    // Drop the lowest priority zone (the first).
                    Array.Copy(_active, 1, _active, 0, _activeCount - 1);
                    _activeCount--;
                }

                int at = _activeCount;
                while (at > 0 && _active[at - 1].Priority > zone.Priority)
                {
                    _active[at] = _active[at - 1];
                    at--;
                }

                _active[at] = zone;
                _activeCount++;
            }
        }

        /// <summary>The active zone at <paramref name="index"/> (0 to <see cref="ActiveZoneCount"/> - 1), lowest priority first.</summary>
        public WindZoneData GetActiveZone(int index) => _active[index];

        /// <summary>
        /// Writes the shader globals every wind-capable material reads: time, quality, global wind, the noise texture and,
        /// when it changed, the zone array. Call from the main thread after <see cref="Tick"/>.
        /// </summary>
        public void Upload()
        {
            if (_disposed)
            {
                return;
            }

            if (_texture == null)
            {
                _texture = Noise.CreateTexture();
                _uploadedCount = -1;
            }

            WindParameters g = Global;
            float3 vector = math.normalizesafe(g.Direction, new float3(1f, 0f, 0f)) * g.Strength;
            Shader.SetGlobalVector(ParamsId, new Vector4(Time, (float)Quality, 1f / math.max(1f, g.NoiseScale), g.GustFrequency));
            Shader.SetGlobalVector(Global0Id, new Vector4(vector.x, vector.y, vector.z, g.Speed));
            Shader.SetGlobalVector(Global1Id, new Vector4(g.Turbulence, g.Gust, SimplifyDistance, _activeCount));
            Shader.SetGlobalTexture(NoiseId, _texture);
            float2 origin = NoiseOrigin();
            Shader.SetGlobalVector(OriginId, new Vector4(origin.x, 0f, origin.y, 0f));

            Pack();
            bool changed = _uploadedCount != _activeCount;
            for (int i = 0; !changed && i < _activeCount * VectorsPerZone; i++)
            {
                changed = _packed[i] != _uploaded[i];
            }

            if (changed)
            {
                Array.Copy(_packed, _uploaded, _packed.Length);
                _uploadedCount = _activeCount;
                Shader.SetGlobalVectorArray(ZonesId, _uploaded);
                ZoneUploads++;
            }
        }

        /// <summary>
        /// Sets the shader globals so wind-capable materials draw unmoved (quality Off). The editor uses it when no wind
        /// preview runs.
        /// </summary>
        public static void ClearShaderGlobals()
        {
            Shader.SetGlobalVector(ParamsId, Vector4.zero);
            Shader.SetGlobalVector(Global1Id, Vector4.zero);
        }

        /// <summary>The blended wind parameters at <paramref name="position"/>: the global wind with the active zones applied.</summary>
        public WindState StateAt(float3 position)
        {
            WindParameters g = Global;
            var s = new WindState
            {
                Vector = math.normalizesafe(g.Direction, new float3(1f, 0f, 0f)) * g.Strength, Speed = g.Speed, Turbulence = g.Turbulence, Gust = g.Gust,
            };
            for (int i = 0; i < _activeCount; i++)
            {
                WindZoneData z = _active[i];
                float w = z.WeightAt(position);
                if (w <= 0f)
                {
                    continue;
                }

                float3 v = math.normalizesafe(z.Direction, new float3(1f, 0f, 0f)) * z.Strength;
                s.Speed = math.lerp(s.Speed, z.Speed, w);
                if (z.Blend == WindBlendMode.Override)
                {
                    s.Vector = math.lerp(s.Vector, v, w);
                    s.Turbulence = math.lerp(s.Turbulence, z.Turbulence, w);
                    s.Gust = math.lerp(s.Gust, z.Gust, w);
                }
                else
                {
                    s.Vector += v * w;
                    s.Turbulence += z.Turbulence * w;
                    s.Gust += z.Gust * w;
                }
            }

            return s;
        }

        /// <summary>
        /// The wind vector at <paramref name="position"/> now (WI-06): direction times strength with gusts and turbulence,
        /// as the foliage shaders compute it at High quality. For particles, cloth and gameplay. Allocation-free.
        /// </summary>
        public float3 Sample(float3 position) => Sample(position, Time);

        /// <summary>The wind vector at <paramref name="position"/> at wind time <paramref name="time"/>.</summary>
        public float3 Sample(float3 position, float time)
        {
            WindState s = StateAt(position);
            float strength = math.length(s.Vector);
            if (strength < 1e-6f)
            {
                return float3.zero;
            }

            WindParameters g = Global;
            float2 dir = math.normalizesafe(s.Vector.xz, new float2(1f, 0f));
            float2 uv = (position.xz + NoiseOrigin() - dir * (s.Speed * time)) / math.max(1f, g.NoiseScale);
            float n = Noise.Sample(uv);
            float n2 = Noise.Sample(uv * 3f + 0.37f);
            return Combine(s, strength, dir, n, n2, time, g.GustFrequency);
        }

        /// <summary>Gusts and turbulence on top of the blended state (shared with the shader's formula in LPWWind.hlsl).</summary>
        internal static float3 Combine(WindState s, float strength, float2 dir, float n, float n2, float time, float gustFrequency)
        {
            float pulse = 0.5f + 0.5f * math.sin(2f * math.PI * (gustFrequency * time + n));
            float gust = math.max(0f, 1f + s.Gust * (4f * n * pulse - 1f));
            var side = new float3(-dir.y, 0f, dir.x);
            return s.Vector * gust + side * ((n2 * 2f - 1f) * s.Turbulence * strength);
        }

        /// <summary>Weight of a zone <paramref name="distance"/> metres outside its volume: 1 inside, smoothstep to 0 at the falloff.</summary>
        public static float FalloffWeight(float distance, float falloff)
        {
            if (distance <= 0f)
            {
                return 1f;
            }

            if (falloff <= 0f)
            {
                return 0f;
            }

            float w = math.saturate(1f - distance / falloff);
            return w * w * (3f - 2f * w);
        }

        private void Pack()
        {
            for (int i = 0; i < _activeCount; i++)
            {
                WindZoneData z = _active[i];
                int b = i * VectorsPerZone;
                float3 v = math.normalizesafe(z.Direction, new float3(1f, 0f, 0f)) * z.Strength;
                quaternion inverse = math.conjugate(math.normalizesafe(z.Rotation));
                _packed[b] = new Vector4(z.Center.x, z.Center.y, z.Center.z, (float)z.Shape);
                _packed[b + 1] = new Vector4(z.HalfExtents.x, z.HalfExtents.y, z.HalfExtents.z, math.max(0f, z.Falloff));
                _packed[b + 2] = new Vector4(v.x, v.y, v.z, (float)z.Blend);
                _packed[b + 3] = new Vector4(inverse.value.x, inverse.value.y, inverse.value.z, inverse.value.w);
                _packed[b + 4] = new Vector4(z.Speed, z.Turbulence, z.Gust, 0f);
            }
        }

        /// <summary>Destroys the noise texture and forgets the zones.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _sources.Clear();
            _activeCount = 0;
            if (_texture != null)
            {
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(_texture);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(_texture);
                }

                _texture = null;
            }
        }
    }
}
