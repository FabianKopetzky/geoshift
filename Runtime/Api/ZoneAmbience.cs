using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Zones;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// Crossfades ambient audio by zone (T-35, ZN-08, WE-07). A string property of the zones (default "Ambient Audio" of the
    /// starter schema) names the sound: each entry maps one property value to an <see cref="AudioClip"/>. At the followed
    /// position the zone with the highest priority decides; the wanted sound fades in while the others fade out at the same
    /// rate, over <see cref="FadeSeconds"/> (a linear ramp per frame, no clicks). Silent sounds are stopped.
    /// </summary>
    [AddComponentMenu("Low Poly Worldbuilder/Zone Ambience")]
    public sealed class ZoneAmbience : MonoBehaviour
    {
        /// <summary>One ambient sound.</summary>
        [Serializable]
        public sealed class Sound
        {
            /// <summary>The property value that selects this sound (case-insensitive).</summary>
            public string Key = "";

            /// <summary>The looping clip.</summary>
            public AudioClip Clip;

            /// <summary>Volume at full fade.</summary>
            [Range(0f, 1f)] public float Volume = 1f;
        }

        [SerializeField, Tooltip("Name of the zone property whose text selects the sound.")] private string _property = "Ambient Audio";
        [SerializeField, Tooltip("The transform whose position decides; empty uses the main camera.")] private Transform _target;
        [SerializeField] private List<Sound> _sounds = new List<Sound>();
        [SerializeField, Min(0.01f), Tooltip("Seconds a sound needs to fade fully in or out.")] private float _fadeSeconds = 2f;
        [SerializeField, Tooltip("Plays the sounds as 2D ambience (no distance falloff).")] private bool _is2D = true;

        private readonly AmbienceMixer _mixer = new AmbienceMixer();
        private AudioSource[] _sources = Array.Empty<AudioSource>();
        private ZoneIndex _fixedIndex;

        /// <summary>The sounds.</summary>
        public List<Sound> Sounds => _sounds;

        /// <summary>The zone property that names the sound.</summary>
        public string Property { get => _property; set => _property = value; }

        /// <summary>Seconds for a full fade.</summary>
        public float FadeSeconds { get => _fadeSeconds; set => _fadeSeconds = Mathf.Max(0.01f, value); }

        /// <summary>The followed transform (the main camera if unset).</summary>
        public Transform Target { get => _target; set => _target = value; }

        /// <summary>The mixer state (fades per sound).</summary>
        public AmbienceMixer Mixer => _mixer;

        /// <summary>Answers from this index instead of the first loaded world.</summary>
        public void UseIndex(ZoneIndex index) => _fixedIndex = index;

        private void Update()
        {
            Transform t = _target != null ? _target : (Camera.main != null ? Camera.main.transform : null);
            if (t != null)
            {
                Step(t.position, Time.deltaTime);
            }
        }

        /// <summary>Picks the sound for <paramref name="position"/> and moves the fades by <paramref name="deltaTime"/>.</summary>
        public void Step(Vector3 position, float deltaTime)
        {
            ZoneIndex index = _fixedIndex;
            if (index == null && WorldManager.Instances.Count > 0)
            {
                index = WorldManager.Instances[0].Zones;
            }

            EnsureSources();
            int wanted = -1;
            if (index != null && !string.IsNullOrEmpty(_property))
            {
                string value = index.GetString(position, _property);
                if (!string.IsNullOrEmpty(value))
                {
                    for (int i = 0; i < _sounds.Count; i++)
                    {
                        if (string.Equals(_sounds[i].Key, value, StringComparison.OrdinalIgnoreCase))
                        {
                            wanted = i;
                            break;
                        }
                    }
                }
            }

            _mixer.FadeSeconds = _fadeSeconds;
            _mixer.Step(wanted, deltaTime);
            for (int i = 0; i < _sources.Length; i++)
            {
                AudioSource source = _sources[i];
                float fade = _mixer.Fade(i);
                source.volume = fade * _sounds[i].Volume;
                if (fade > 0f && !source.isPlaying && _sounds[i].Clip != null)
                {
                    source.Play();
                }
                else if (fade <= 0f && source.isPlaying)
                {
                    source.Stop();
                }
            }
        }

        private void EnsureSources()
        {
            if (_sources.Length == _sounds.Count)
            {
                return;
            }

            foreach (AudioSource old in _sources)
            {
                if (old != null)
                {
                    Destroy(old);
                }
            }

            _sources = new AudioSource[_sounds.Count];
            for (int i = 0; i < _sources.Length; i++)
            {
                AudioSource s = gameObject.AddComponent<AudioSource>();
                s.clip = _sounds[i].Clip;
                s.loop = true;
                s.playOnAwake = false;
                s.spatialBlend = _is2D ? 0f : 1f;
                s.volume = 0f;
                _sources[i] = s;
            }

            _mixer.Resize(_sources.Length);
        }
    }
}
