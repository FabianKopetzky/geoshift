using System;
using System.Collections.Generic;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// Maps type IDs (the 12 bits in <see cref="FoliageInstance.TypeVariant"/>) to foliage type GUIDs for one world.
    /// IDs are append-only: a removed or missing type keeps its slot, so instances never change meaning. Tile files
    /// store the GUIDs they use and are remapped through this table on load; unknown GUIDs get new IDs (no data loss).
    /// </summary>
    public sealed class FoliageTypeTable
    {
        private readonly List<string> _guids = new List<string>();
        private readonly List<FoliageType> _types = new List<FoliageType>();
        private readonly Dictionary<string, int> _ids = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>Creates an empty table.</summary>
        public FoliageTypeTable()
        {
        }

        /// <summary>Creates a table from a world's registered types (index = type ID; null entries keep their slot).</summary>
        public FoliageTypeTable(IReadOnlyList<FoliageType> registered)
        {
            if (registered == null)
            {
                return;
            }

            for (int i = 0; i < registered.Count; i++)
            {
                FoliageType t = registered[i];
                string guid = t != null ? t.Guid : "missing-" + i;
                if (_ids.ContainsKey(guid))
                {
                    guid = "duplicate-" + i; // the same asset twice: the second slot stays unused
                    t = null;
                }

                _ids[guid] = i;
                _guids.Add(guid);
                _types.Add(t);
            }
        }

        /// <summary>Number of IDs.</summary>
        public int Count => _guids.Count;

        /// <summary>GUID of a type ID.</summary>
        public string GuidOf(int id) => (uint)id < (uint)_guids.Count ? _guids[id] : null;

        /// <summary>The type asset of an ID, or null if it is unknown or missing.</summary>
        public FoliageType TypeOf(int id) => (uint)id < (uint)_types.Count ? _types[id] : null;

        /// <summary>The ID of a GUID, or -1.</summary>
        public int IdOf(string guid) => guid != null && _ids.TryGetValue(guid, out int id) ? id : -1;

        /// <summary>The ID of a type, adding it if needed.</summary>
        public int GetOrAdd(FoliageType type)
        {
            if (type == null)
            {
                throw new ArgumentNullException(nameof(type));
            }

            int id = GetOrAdd(type.Guid);
            _types[id] = type;
            return id;
        }

        /// <summary>The ID of a GUID, adding it (without an asset) if needed.</summary>
        public int GetOrAdd(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                throw new ArgumentException("Empty foliage type GUID.", nameof(guid));
            }

            if (_ids.TryGetValue(guid, out int id))
            {
                return id;
            }

            if (_guids.Count >= FoliageInstance.MaxTypes)
            {
                throw new InvalidOperationException($"A world holds at most {FoliageInstance.MaxTypes} foliage types.");
            }

            id = _guids.Count;
            _guids.Add(guid);
            _types.Add(null);
            _ids[guid] = id;
            return id;
        }
    }
}
