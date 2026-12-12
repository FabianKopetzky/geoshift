using LowPolyWorldbuilder.Streaming.Assets;
using UnityEngine;

namespace LowPolyWorldbuilder.Elements
{
    /// <summary>
    /// A world element (T-30, WE-01, WE-02): a light, particle system, VFX, volume, audio source or reverb zone, probe or
    /// decal placed in a World Scene. Elements are baked as GameObject-mode objects and streamed by their
    /// <see cref="LoadRule"/>: with their chunks, by distance (large lights, volumes, ambient audio) or always (global
    /// volumes). Lights take part in the light budget by <see cref="Priority"/>; particle systems pause beyond
    /// <see cref="EffectDistance"/> and can be prewarmed.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Low Poly Worldbuilder/World Element")]
    public sealed class WorldElement : MonoBehaviour
    {
        [SerializeField, Tooltip("With chunk (default), By distance (loads within Load Distance of the player, regardless of chunks), or Always.")]
        private ElementLoadRule _loadRule = ElementLoadRule.WithChunk;
        [SerializeField, Min(0f), Tooltip("By distance: loads when an interest source is this close to the element's bounds (metres).")]
        private float _loadDistance = 100f;
        [SerializeField, Tooltip("Light budget priority: higher keeps its light and shadows first.")]
        private int _priority;
        [SerializeField, Tooltip("Particle systems: simulate ahead when the element loads, so ambient effects (fog, dust) start full.")]
        private bool _prewarm;
        [SerializeField, Min(0f), Tooltip("Particle systems pause beyond this distance from the camera (metres); 0 never pauses.")]
        private float _effectDistance = 120f;

        /// <summary>When the element is loaded (WE-02).</summary>
        public ElementLoadRule LoadRule { get => _loadRule; set => _loadRule = value; }

        /// <summary>Load distance in metres for <see cref="ElementLoadRule.ByDistance"/>.</summary>
        public float LoadDistance { get => _loadDistance; set => _loadDistance = Mathf.Max(0f, value); }

        /// <summary>Light budget priority (higher first).</summary>
        public int Priority { get => _priority; set => _priority = value; }

        /// <summary>Prewarm particle systems on load (WE-06).</summary>
        public bool Prewarm { get => _prewarm; set => _prewarm = value; }

        /// <summary>Particle systems pause beyond this distance; 0 never pauses (WE-06).</summary>
        public float EffectDistance { get => _effectDistance; set => _effectDistance = Mathf.Max(0f, value); }
    }
}
