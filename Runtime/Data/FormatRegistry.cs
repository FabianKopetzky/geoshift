using System;
using System.Collections.Generic;

namespace LowPolyWorldbuilder.Data
{
    /// <summary>Upgrades the body of a binary file from one format version to the next (DS-04).</summary>
    public interface IFormatMigrator
    {
        /// <summary>File magic this migrator applies to (for example <see cref="TileFile.Magic"/>).</summary>
        uint Magic { get; }

        /// <summary>Version it reads; it produces <see cref="FromVersion"/> + 1.</summary>
        int FromVersion { get; }

        /// <summary>Converts a body (everything after the header) to the next version.</summary>
        byte[] Migrate(byte[] body);
    }

    /// <summary>
    /// Current format versions and the migrators between versions. An instance belongs to a data store (no static state).
    /// Reading an older file runs the chain of migrators up to the current version; a newer file is rejected.
    /// </summary>
    public sealed class FormatRegistry
    {
        private readonly Dictionary<uint, int> _current = new Dictionary<uint, int>();
        private readonly List<IFormatMigrator> _migrators = new List<IFormatMigrator>();

        /// <summary>Creates a registry with the built-in formats at their current versions.</summary>
        public FormatRegistry()
        {
            _current[TileFile.Magic] = TileFile.CurrentVersion;
            _current[WorldDataStore.FoliageMagic] = WorldDataStore.FoliageVersion;
        }

        /// <summary>Current version of a format.</summary>
        public int GetCurrentVersion(uint magic) => _current.TryGetValue(magic, out int v) ? v : throw new ArgumentException("Unknown format " + magic.ToString("X8"));

        /// <summary>Overrides the current version of a format (tests and future format bumps).</summary>
        public void SetCurrentVersion(uint magic, int version) => _current[magic] = version;

        /// <summary>Registers a migrator.</summary>
        public void Register(IFormatMigrator migrator) => _migrators.Add(migrator ?? throw new ArgumentNullException(nameof(migrator)));

        /// <summary>Upgrades a body from <paramref name="version"/> to the current version.</summary>
        /// <exception cref="InvalidOperationException">A migrator is missing or the file is newer than this code.</exception>
        public byte[] MigrateToCurrent(uint magic, int version, byte[] body)
        {
            int current = GetCurrentVersion(magic);
            if (version > current)
            {
                throw new InvalidOperationException($"File version {version} is newer than the supported version {current}. Update the tool.");
            }

            while (version < current)
            {
                IFormatMigrator migrator = Find(magic, version) ??
                                           throw new InvalidOperationException($"No migrator from version {version} for format {magic:X8}.");
                body = migrator.Migrate(body);
                version++;
            }

            return body;
        }

        private IFormatMigrator Find(uint magic, int version)
        {
            foreach (IFormatMigrator m in _migrators)
            {
                if (m.Magic == magic && m.FromVersion == version)
                {
                    return m;
                }
            }

            return null;
        }
    }
}
