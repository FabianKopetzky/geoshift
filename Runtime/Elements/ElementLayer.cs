using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Assets;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Elements
{
    /// <summary>
    /// The element rules that do not follow chunks (T-30, WE-02, WE-04, WE-06, WE-07): Always placements load at the
    /// first tick and stay; By distance placements load when any interest source comes within their load distance of their
    /// bounds and unload a little farther out, regardless of chunk membership. It also runs the <see cref="LightBudget"/>
    /// over every streamed instance and pauses particle systems beyond their element's effect distance (prewarming them
    /// on load when asked). With-chunk elements are placed by the object GameObject layer through the same pool.
    /// </summary>
    public sealed class ElementLayer : IDisposable
    {
        /// <summary>Extra metres beyond the load distance before a By distance placement unloads.</summary>
        public const float UnloadMargin = 10f;

        private readonly IReadOnlyList<GlobalPlacement> _globals;
        private readonly PrefabInstancePool _pool;
        private readonly InterestSet _interests;
        private readonly GameObject[] _instances;
        private readonly List<Effect> _effects = new List<Effect>(32);
        private readonly List<ParticleSystem> _scratch = new List<ParticleSystem>(8);
        private readonly Action<GameObject> _onActivated;
        private readonly Action<GameObject> _onReleasing;
        private bool _disposed;

        private struct Effect
        {
            public ParticleSystem System;
            public GameObject Owner;
            public float Distance;
            public bool Paused;
        }

        /// <summary>Creates the layer and starts following the pool's instances.</summary>
        /// <param name="registry">The world's prefab registry (its global placements); null for none.</param>
        /// <param name="pool">The instance pool shared with the object GameObject layer.</param>
        /// <param name="interests">Interest sources (By distance rule).</param>
        public ElementLayer(WorldPrefabRegistry registry, PrefabInstancePool pool, InterestSet interests)
        {
            _globals = registry != null ? registry.Globals : Array.Empty<GlobalPlacement>();
            _pool = pool ?? throw new ArgumentNullException(nameof(pool));
            _interests = interests ?? throw new ArgumentNullException(nameof(interests));
            _instances = new GameObject[_globals.Count];
            _onActivated = OnActivated;
            _onReleasing = OnReleasing;
            _pool.Activated += _onActivated;
            _pool.Releasing += _onReleasing;
        }

        /// <summary>The light budget.</summary>
        public LightBudget Lights { get; } = new LightBudget();

        /// <summary>Placed By distance and Always elements.</summary>
        public int ActiveGlobalCount { get; private set; }

        /// <summary>Particle systems currently paused by distance.</summary>
        public int PausedEffectCount { get; private set; }

        /// <summary>True if the global placement at an index is placed.</summary>
        public bool IsGlobalActive(int index) => _instances[index] != null;

        /// <summary>Loads and unloads global placements, pauses far effects and applies the light budget.</summary>
        /// <param name="viewer">Camera position (effects and lights are ranked from it).</param>
        /// <param name="settings">Light budget.</param>
        public void Tick(float3 viewer, in ElementSettings settings)
        {
            for (int i = 0; i < _globals.Count; i++)
            {
                GlobalPlacement g = _globals[i];
                bool placed = _instances[i] != null;
                bool want = g.Rule == ElementLoadRule.Always || NearestSource(g.Bounds) <= g.LoadDistance + (placed ? UnloadMargin : 0f);
                if (want && !placed)
                {
                    _instances[i] = _pool.Acquire(g.Prefab, (float4x4)g.LocalToWorld, g.Layer, g.Tag, g.Active);
                    ActiveGlobalCount += _instances[i] != null ? 1 : 0;
                }
                else if (!want && placed)
                {
                    _pool.Release(g.Prefab, _instances[i]);
                    _instances[i] = null;
                    ActiveGlobalCount--;
                }
            }

            int paused = 0;
            for (int i = 0; i < _effects.Count; i++)
            {
                Effect e = _effects[i];
                if (e.System == null)
                {
                    continue;
                }

                bool far = e.Distance > 0f && math.distancesq(viewer, e.System.transform.position) > e.Distance * e.Distance;
                if (far != e.Paused)
                {
                    if (far)
                    {
                        e.System.Pause(true);
                    }
                    else
                    {
                        e.System.Play(true);
                    }

                    e.Paused = far;
                    _effects[i] = e;
                }

                paused += e.Paused ? 1 : 0;
            }

            PausedEffectCount = paused;
            Lights.Apply(viewer, settings.MaxRealtimeLights, settings.MaxShadowLights);
        }

        /// <summary>Returns the global placements to the pool and stops following it (the pool belongs to the caller).</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            for (int i = 0; i < _instances.Length; i++)
            {
                if (_instances[i] != null)
                {
                    _pool.Release(_globals[i].Prefab, _instances[i]);
                    _instances[i] = null;
                }
            }

            _pool.Activated -= _onActivated;
            _pool.Releasing -= _onReleasing;
            ActiveGlobalCount = 0;
        }

        private float NearestSource(Bounds bounds)
        {
            float best = float.MaxValue;
            for (int s = 0; s < _interests.Count; s++)
            {
                IInterestSource source = _interests[s];
                if (source.IsActive)
                {
                    best = math.min(best, math.sqrt(bounds.SqrDistance(_interests.WorldPosition(source)))); // bounds are absolute (T-43)
                }
            }

            return best;
        }

        private void OnActivated(GameObject instance)
        {
            Lights.Add(instance);
            var element = instance.GetComponent<WorldElement>();
            _scratch.Clear();
            instance.GetComponentsInChildren(true, _scratch);
            foreach (ParticleSystem ps in _scratch)
            {
                if (element != null && element.Prewarm && ps.main.loop)
                {
                    ps.Simulate(ps.main.duration, false, true, false);
                    ps.Play(false);
                }

                _effects.Add(new Effect { System = ps, Owner = instance, Distance = element != null ? element.EffectDistance : 0f });
            }
        }

        private void OnReleasing(GameObject instance)
        {
            Lights.Remove(instance);
            for (int i = _effects.Count - 1; i >= 0; i--)
            {
                if (_effects[i].Owner == instance)
                {
                    _effects[i] = _effects[_effects.Count - 1];
                    _effects.RemoveAt(_effects.Count - 1);
                }
            }
        }
    }
}
