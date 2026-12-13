using UnityEngine;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>How a placed object is drawn at runtime (PO-05).</summary>
    public enum ObjectBatchMode : byte
    {
        /// <summary>
        /// Chosen at bake time: objects made only of mesh renderers, LOD groups and colliders become Instanced (repeated
        /// prefabs, LOD groups, cull distances) or Merged (unique pieces); anything else becomes GameObject.
        /// </summary>
        Auto = 0,

        /// <summary>Static meshes of a chunk combined per material at bake time.</summary>
        Merged = 1,

        /// <summary>Drawn through GPU instancing like foliage.</summary>
        Instanced = 2,

        /// <summary>A real pooled instance, for scripts, animators, lights and anything non-static (streamed from T-30).</summary>
        GameObject = 3,
    }

    /// <summary>
    /// Marks a placed object of a World Scene (T-29, PO-02): a stable GUID, the runtime batch mode, an optional cull
    /// distance and the grounded flag. The editor adds it to GameObjects dropped into the World Scene and moves them
    /// under the world's <c>Objects</c> child. The bake turns every active one into an <see cref="ObjectRecord"/>.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Low Poly Worldbuilder/World Object")]
    public sealed class WorldObject : MonoBehaviour
    {
        [SerializeField, HideInInspector] private string _guid = "";
        [SerializeField, Tooltip("Runtime batch mode (PO-05). Auto picks Instanced or Merged for plain mesh objects and GameObject for anything with scripts.")]
        private ObjectBatchMode _batchMode = ObjectBatchMode.Auto;
        [SerializeField, Min(0f), Tooltip("Not drawn beyond this many metres from the camera; 0 for no limit (PO-07).")]
        private float _cullDistance;
        [SerializeField, Tooltip("The object should rest on the terrain: the editor reports it when a terrain edit leaves it floating or buried (PO-08).")]
        private bool _grounded;
        [SerializeField, Tooltip("Keep foliage away from the object's footprint: painting and scatter skip it, and foliage under it is removed when it is placed or moved (FO-15).")]
        private bool _clearFoliageUnder;
        [SerializeField, HideInInspector] private Vector3 _groundProbe;
        [SerializeField, HideInInspector] private float _groundHeight = float.NaN;

        /// <summary>Stable identifier (32 hex digits), unique in the world.</summary>
        public string Guid => _guid;

        /// <summary>64-bit key of <see cref="Guid"/>, as stored in baked chunks.</summary>
        public ulong Key => KeyOf(_guid);

        /// <summary>Runtime batch mode.</summary>
        public ObjectBatchMode BatchMode { get => _batchMode; set => _batchMode = value; }

        /// <summary>Cull distance in metres; 0 for none.</summary>
        public float CullDistance { get => _cullDistance; set => _cullDistance = Mathf.Max(0f, value); }

        /// <summary>True if the object should rest on the terrain (PO-08).</summary>
        public bool Grounded { get => _grounded; set => _grounded = value; }

        /// <summary>True if foliage is kept away from the object's footprint (T-31, FO-15).</summary>
        public bool ClearFoliageUnder { get => _clearFoliageUnder; set => _clearFoliageUnder = value; }

        /// <summary>
        /// The terrain height under the object when its grounding was last confirmed (T-31, PO-08), and the position it was
        /// measured at. False if none is recorded. The editor compares it after terrain edits; the object itself never moves.
        /// </summary>
        public bool TryGetGroundReference(out Vector3 probe, out float height)
        {
            probe = _groundProbe;
            height = _groundHeight;
            return !float.IsNaN(_groundHeight);
        }

        /// <summary>Records the terrain height under the object, measured at <paramref name="probe"/>.</summary>
        public void SetGroundReference(Vector3 probe, float height)
        {
            _groundProbe = probe;
            _groundHeight = height;
        }

        /// <summary>Forgets the ground reference.</summary>
        public void ClearGroundReference() => _groundHeight = float.NaN;

        /// <summary>Gives the object a GUID if it has none. Returns true if it changed.</summary>
        public bool EnsureGuid()
        {
            if (!string.IsNullOrEmpty(_guid))
            {
                return false;
            }

            _guid = System.Guid.NewGuid().ToString("N");
            return true;
        }

        /// <summary>Replaces the GUID (the editor does this for duplicated objects).</summary>
        public void RegenerateGuid() => _guid = System.Guid.NewGuid().ToString("N");

        /// <summary>
        /// The 64-bit key of a GUID string: the two halves of its 32 hex digits combined; other strings are hashed.
        /// </summary>
        public static ulong KeyOf(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return 0UL;
            }

            if (guid.Length == 32 && ulong.TryParse(guid.Substring(0, 16), System.Globalization.NumberStyles.HexNumber, null, out ulong a) &&
                ulong.TryParse(guid.Substring(16), System.Globalization.NumberStyles.HexNumber, null, out ulong b))
            {
                return a ^ (b * 0x9E3779B97F4A7C15UL);
            }

            ulong h = 1469598103934665603UL;
            foreach (char c in guid)
            {
                h = (h ^ c) * 1099511628211UL;
            }

            return h;
        }

        private void Reset() => EnsureGuid();

        private void OnValidate() => EnsureGuid();
    }
}
