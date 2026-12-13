using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// The runtime changes of a world's non-terrain content (T-33, RT-60): object enabled states by GUID (objects can
    /// span chunks, so they are keyed by GUID, not chunk) and removed foliage instances per chunk. The layers read them
    /// whenever a chunk loads. Terrain meshes are never affected (CD-1).
    /// </summary>
    public sealed class WorldStateDeltas
    {
        internal WorldStateDeltas()
        {
        }

        /// <summary>Object enabled overrides (key = <c>WorldObject.KeyOf(guid)</c>).</summary>
        public ObjectOverrides Objects { get; } = new ObjectOverrides();

        /// <summary>Removed foliage instances per chunk.</summary>
        public FoliageRemovals Foliage { get; } = new FoliageRemovals();

        /// <summary>True if nothing was changed.</summary>
        public bool IsEmpty => Objects.Count == 0 && Foliage.Count == 0;
    }

    /// <summary>One object enabled override in a <see cref="WorldStateSnapshot"/>.</summary>
    [Serializable]
    public struct ObjectStateEntry
    {
        /// <summary>The object's GUID.</summary>
        public string Guid;

        /// <summary>Its runtime enabled state.</summary>
        public bool Enabled;
    }

    /// <summary>One removed foliage instance in a <see cref="WorldStateSnapshot"/>.</summary>
    [Serializable]
    public struct FoliageStateEntry
    {
        /// <summary>Chunk X.</summary>
        public int ChunkX;

        /// <summary>Chunk Z.</summary>
        public int ChunkZ;

        /// <summary>Index in the chunk's blob when captured.</summary>
        public int Index;

        /// <summary>Foliage type asset name (empty if unknown).</summary>
        public string Type;

        /// <summary>World position, used to match the instance again after a re-bake.</summary>
        public Vector3 Position;
    }

    /// <summary>One dynamic object's persistence data (<see cref="Dynamics.IWorldPersistent"/>) in a snapshot.</summary>
    [Serializable]
    public struct DynamicStateEntry
    {
        /// <summary>The object's GUID.</summary>
        public string Guid;

        /// <summary>Its captured state.</summary>
        public string State;
    }

    /// <summary>
    /// A serialisable copy of a world's runtime state (T-33, RT-60, DY-08): object enabled states, removed foliage and
    /// dynamic objects' persistence data. Plug it into your save system as JSON (<see cref="ToJson"/>) or binary
    /// (<see cref="ToBytes"/>); the package writes no files itself.
    /// </summary>
    [Serializable]
    public sealed class WorldStateSnapshot
    {
        /// <summary>Current format version.</summary>
        public const int CurrentVersion = 1;

        private const uint BinaryMagic = 0x5357504C; // "LPWS"

        /// <summary>Format version.</summary>
        public int Version = CurrentVersion;

        /// <summary>Name of the world it was captured from (informational).</summary>
        public string World = "";

        /// <summary>Object enabled overrides.</summary>
        public List<ObjectStateEntry> Objects = new List<ObjectStateEntry>();

        /// <summary>Removed foliage instances.</summary>
        public List<FoliageStateEntry> Foliage = new List<FoliageStateEntry>();

        /// <summary>Dynamic objects' states.</summary>
        public List<DynamicStateEntry> Dynamics = new List<DynamicStateEntry>();

        /// <summary>Serialises to JSON (<see cref="JsonUtility"/>).</summary>
        public string ToJson(bool pretty = false) => JsonUtility.ToJson(this, pretty);

        /// <summary>Reads a snapshot from <see cref="ToJson"/> output.</summary>
        public static WorldStateSnapshot FromJson(string json)
        {
            var snapshot = JsonUtility.FromJson<WorldStateSnapshot>(json);
            if (snapshot == null || snapshot.Version > CurrentVersion)
            {
                throw new InvalidDataException("Not a world state snapshot (or a newer version).");
            }

            return snapshot;
        }

        /// <summary>Serialises to a compact binary form.</summary>
        public byte[] ToBytes()
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Encoding.UTF8))
            {
                writer.Write(BinaryMagic);
                writer.Write(Version);
                writer.Write(World ?? "");
                writer.Write(Objects.Count);
                foreach (ObjectStateEntry o in Objects)
                {
                    writer.Write(o.Guid ?? "");
                    writer.Write(o.Enabled);
                }

                writer.Write(Foliage.Count);
                foreach (FoliageStateEntry f in Foliage)
                {
                    writer.Write(f.ChunkX);
                    writer.Write(f.ChunkZ);
                    writer.Write(f.Index);
                    writer.Write(f.Type ?? "");
                    writer.Write(f.Position.x);
                    writer.Write(f.Position.y);
                    writer.Write(f.Position.z);
                }

                writer.Write(Dynamics.Count);
                foreach (DynamicStateEntry d in Dynamics)
                {
                    writer.Write(d.Guid ?? "");
                    writer.Write(d.State != null);
                    writer.Write(d.State ?? "");
                }

                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>Reads a snapshot from <see cref="ToBytes"/> output.</summary>
        public static WorldStateSnapshot FromBytes(byte[] bytes)
        {
            using (var reader = new BinaryReader(new MemoryStream(bytes ?? Array.Empty<byte>()), Encoding.UTF8))
            {
                try
                {
                    if (reader.ReadUInt32() != BinaryMagic)
                    {
                        throw new InvalidDataException("Not a world state snapshot.");
                    }

                    var s = new WorldStateSnapshot { Version = reader.ReadInt32() };
                    if (s.Version > CurrentVersion)
                    {
                        throw new InvalidDataException("The snapshot is from a newer version.");
                    }

                    s.World = reader.ReadString();
                    for (int i = reader.ReadInt32(); i > 0; i--)
                    {
                        s.Objects.Add(new ObjectStateEntry { Guid = reader.ReadString(), Enabled = reader.ReadBoolean() });
                    }

                    for (int i = reader.ReadInt32(); i > 0; i--)
                    {
                        s.Foliage.Add(new FoliageStateEntry
                        {
                            ChunkX = reader.ReadInt32(), ChunkZ = reader.ReadInt32(), Index = reader.ReadInt32(), Type = reader.ReadString(),
                            Position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                        });
                    }

                    for (int i = reader.ReadInt32(); i > 0; i--)
                    {
                        string guid = reader.ReadString();
                        bool has = reader.ReadBoolean();
                        string state = reader.ReadString();
                        s.Dynamics.Add(new DynamicStateEntry { Guid = guid, State = has ? state : null });
                    }

                    return s;
                }
                catch (EndOfStreamException e)
                {
                    throw new InvalidDataException("The snapshot is truncated.", e);
                }
            }
        }
    }

    /// <summary>
    /// Captures and restores a world's runtime state (T-33, RT-60, DY-08). Use <c>world.State</c>; to restore a save
    /// before anything streams in, pass the snapshot as <c>WorldLoadOptions.State</c>.
    /// </summary>
    public sealed class WorldState
    {
        private readonly WorldInstance _world;
        private readonly Dictionary<string, string> _scratch = new Dictionary<string, string>();

        internal WorldState(WorldInstance world, WorldStateDeltas deltas)
        {
            _world = world;
            Deltas = deltas;
        }

        /// <summary>The live deltas.</summary>
        public WorldStateDeltas Deltas { get; }

        /// <summary>Raised after <see cref="Restore"/> applied a snapshot.</summary>
        public event Action<WorldStateSnapshot> OnRestored;

        /// <summary>Copies the current state: object overrides, removed foliage and dynamic objects' states.</summary>
        public WorldStateSnapshot Capture()
        {
            var s = new WorldStateSnapshot { World = _world.Name };
            foreach (KeyValuePair<ulong, bool> o in Deltas.Objects.Entries)
            {
                string guid = _world.Objects.GuidOf(o.Key);
                if (guid != null)
                {
                    s.Objects.Add(new ObjectStateEntry { Guid = guid, Enabled = o.Value });
                }
            }

            s.Objects.Sort((a, b) => string.CompareOrdinal(a.Guid, b.Guid));
            foreach (ChunkCoord chunk in Deltas.Foliage.Chunks)
            {
                foreach (FoliageRemoval r in Deltas.Foliage.Of(chunk))
                {
                    s.Foliage.Add(new FoliageStateEntry
                    {
                        ChunkX = chunk.X, ChunkZ = chunk.Z, Index = r.Index, Type = _world.Foliage.NameOf(r.Type) ?? "", Position = r.Position,
                    });
                }
            }

            if (_world.Dynamics != null)
            {
                _world.Dynamics.CaptureStates(_scratch);
                foreach (KeyValuePair<string, string> kv in _scratch)
                {
                    s.Dynamics.Add(new DynamicStateEntry { Guid = kv.Key, State = kv.Value });
                }

                s.Dynamics.Sort((a, b) => string.CompareOrdinal(a.Guid, b.Guid));
            }

            return s;
        }

        /// <summary>
        /// Replaces the world's runtime state with a snapshot: loaded chunks update at once (foliage chunks rebuild in the
        /// background), unloaded ones when they load. Unknown GUIDs are ignored; removed foliage of re-baked chunks is
        /// matched again by type and position.
        /// </summary>
        public void Restore(WorldStateSnapshot snapshot)
        {
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            // Objects: every key whose override changes is pushed to the loaded layers.
            var changed = new HashSet<ulong>();
            foreach (KeyValuePair<ulong, bool> o in Deltas.Objects.Entries)
            {
                changed.Add(o.Key);
            }

            Deltas.Objects.Clear();
            foreach (ObjectStateEntry o in snapshot.Objects)
            {
                if (string.IsNullOrEmpty(o.Guid))
                {
                    continue;
                }

                ulong key = WorldObject.KeyOf(o.Guid);
                Deltas.Objects.Set(key, o.Enabled, _world.Objects.BakedEnabled(o.Guid));
                changed.Add(key);
            }

            _world.Objects.ApplyAll(changed);

            // Foliage: loaded chunks with removals before or after rebuild.
            var chunks = new HashSet<ChunkCoord>(Deltas.Foliage.Chunks);
            Deltas.Foliage.Clear();
            foreach (FoliageStateEntry f in snapshot.Foliage)
            {
                var chunk = new ChunkCoord(f.ChunkX, f.ChunkZ);
                int type = string.IsNullOrEmpty(f.Type) ? -1 : _world.Foliage.IndexOfName(f.Type);
                Deltas.Foliage.Add(chunk, new FoliageRemoval { Index = f.Index, Type = type, Position = f.Position });
                chunks.Add(chunk);
            }

            foreach (ChunkCoord chunk in chunks)
            {
                _world.FoliageLayer?.Refresh(chunk);
                _world.FoliageCollisionLayer?.RefreshHidden(chunk);
            }

            // Dynamics.
            if (_world.Dynamics != null)
            {
                _scratch.Clear();
                foreach (DynamicStateEntry d in snapshot.Dynamics)
                {
                    if (!string.IsNullOrEmpty(d.Guid) && d.State != null)
                    {
                        _scratch[d.Guid] = d.State;
                    }
                }

                _world.Dynamics.RestoreStates(_scratch);
            }

            OnRestored?.Invoke(snapshot);
        }

        /// <summary>Restores every object and foliage instance (an empty snapshot); dynamic states are cleared.</summary>
        public void Reset() => Restore(new WorldStateSnapshot());
    }
}
