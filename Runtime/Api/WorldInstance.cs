using System;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// One loaded world. Owns all runtime state of that world (settings, chunk grid, streamer, layers, modules).
    /// </summary>
    /// <remarks>
    /// T-00 skeleton: only identity and registration. Construction moves behind <c>WorldManager.LoadAsync</c> in T-17.
    /// </remarks>
    public sealed class WorldInstance : IDisposable
    {
        /// <summary>Creates a world and registers it with <see cref="WorldManager"/>.</summary>
        /// <param name="name">Display name used in logs and debug views.</param>
        internal WorldInstance(string name)
        {
            Name = string.IsNullOrEmpty(name) ? "World" : name;
            WorldManager.Register(this);
        }

        /// <summary>Display name used in logs and debug views.</summary>
        public string Name { get; }

        /// <summary>True after <see cref="Dispose"/> has run.</summary>
        public bool IsDisposed { get; private set; }

        /// <summary>Releases everything the world owns and unregisters it. Safe to call more than once.</summary>
        public void Dispose()
        {
            if (IsDisposed)
            {
                return;
            }

            IsDisposed = true;
            WorldManager.Unregister(this);
        }
    }
}
