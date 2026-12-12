using System.Collections.Generic;
using UnityEngine;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>
    /// The placed objects of a world as the bake sees them (T-29): prototypes (meshes, materials, LODs, colliders), the
    /// records, and the materials of merged meshes. Written by the bake into the world's data folder and referenced from
    /// <see cref="WorldAsset.ObjectRegistry"/>, so builds include every mesh and material it uses (decision D-4).
    /// Baked chunks store prototype and material indices into it.
    /// </summary>
    public sealed class WorldObjectRegistry : ScriptableObject
    {
        [SerializeField] private string _hash = "";
        [SerializeField] private List<ObjectPrototype> _prototypes = new List<ObjectPrototype>();
        [SerializeField] private List<ObjectRecord> _records = new List<ObjectRecord>();
        [SerializeField] private List<Material> _mergedMaterials = new List<Material>();

        /// <summary>Hash of the whole content (prototypes and records); equal hashes mean nothing changed.</summary>
        public string Hash => _hash;

        /// <summary>Prototypes; records and chunks refer to them by index.</summary>
        public IReadOnlyList<ObjectPrototype> Prototypes => _prototypes;

        /// <summary>Records, sorted by GUID.</summary>
        public IReadOnlyList<ObjectRecord> Records => _records;

        /// <summary>Materials of merged meshes; baked sections refer to them by index.</summary>
        public IReadOnlyList<Material> MergedMaterials => _mergedMaterials;

        /// <summary>Replaces the content (the bake's object collector).</summary>
        public void SetContent(List<ObjectPrototype> prototypes, List<ObjectRecord> records, List<Material> mergedMaterials, string hash)
        {
            _prototypes = prototypes ?? new List<ObjectPrototype>();
            _records = records ?? new List<ObjectRecord>();
            _mergedMaterials = mergedMaterials ?? new List<Material>();
            _hash = hash ?? "";
        }

        /// <summary>Copies another registry's content.</summary>
        public void CopyFrom(WorldObjectRegistry other)
        {
            SetContent(new List<ObjectPrototype>(other._prototypes), new List<ObjectRecord>(other._records), new List<Material>(other._mergedMaterials), other._hash);
        }

        /// <summary>Index of a merged material, or -1.</summary>
        public int MergedMaterialIndex(Material material) => _mergedMaterials.IndexOf(material);

        /// <summary>The record with a GUID; false if there is none.</summary>
        public bool TryGetRecord(string guid, out ObjectRecord record)
        {
            foreach (ObjectRecord r in _records)
            {
                if (r.Guid == guid)
                {
                    record = r;
                    return true;
                }
            }

            record = default;
            return false;
        }
    }
}
