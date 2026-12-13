using System.Collections.Generic;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>
    /// Runtime enabled state of placed objects by GUID key (T-33, RT-60, RT-61): the object layers read it whenever a
    /// chunk loads, so a hidden object stays hidden across unload and reload. Only objects whose state differs from the
    /// bake are stored. Owned by the world; changes are pushed to loaded chunks by the world's object API.
    /// </summary>
    public sealed class ObjectOverrides
    {
        private readonly Dictionary<ulong, bool> _enabled = new Dictionary<ulong, bool>(64);

        /// <summary>Objects with an override.</summary>
        public int Count => _enabled.Count;

        /// <summary>Incremented on every change.</summary>
        public int Version { get; private set; }

        /// <summary>The overrides (key, enabled).</summary>
        public IEnumerable<KeyValuePair<ulong, bool>> Entries => _enabled;

        /// <summary>True if an override hides the object.</summary>
        public bool IsHidden(ulong key) => _enabled.Count > 0 && _enabled.TryGetValue(key, out bool on) && !on;

        /// <summary>The override of an object, if any.</summary>
        public bool TryGet(ulong key, out bool enabled) => _enabled.TryGetValue(key, out enabled);

        /// <summary>Effective enabled state: the override, else the baked state.</summary>
        public bool IsEnabled(ulong key, bool baked) => _enabled.TryGetValue(key, out bool on) ? on : baked;

        /// <summary>Sets the enabled state; an override equal to the baked state is removed. True if it changed.</summary>
        public bool Set(ulong key, bool enabled, bool baked)
        {
            bool before = IsEnabled(key, baked);
            if (enabled == baked)
            {
                _enabled.Remove(key);
            }
            else
            {
                _enabled[key] = enabled;
            }

            Version++;
            return before != enabled;
        }

        /// <summary>Removes every override.</summary>
        public void Clear()
        {
            _enabled.Clear();
            Version++;
        }
    }
}
