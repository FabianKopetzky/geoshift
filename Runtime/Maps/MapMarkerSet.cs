using System;
using System.Collections.Generic;
using System.IO;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Maps
{
    /// <summary>A marker authored in the World Scene (<see cref="MapMarker"/>), as stored in the world data.</summary>
    public sealed class AuthoredMarker
    {
        /// <summary>Stable identifier.</summary>
        public string Id = Guid.NewGuid().ToString("N");

        /// <summary>Name of the <see cref="MapMarkerType"/> asset (resolved against <see cref="MapAsset.MarkerTypes"/>).</summary>
        public string TypeName = "";

        /// <summary>World position.</summary>
        public float3 Position;

        /// <summary>Heading in degrees clockwise from north.</summary>
        public float Yaw;

        /// <summary>Label text.</summary>
        public string Text = "";

        /// <summary>False for markers the player must discover first.</summary>
        public bool Discovered = true;
    }

    /// <summary>
    /// The authored markers of a world (MM-04, T-37): collected from <see cref="MapMarker"/> components, saved as
    /// <c>markers.lpwm</c> in the world data and baked into the archive as one always-resident section.
    /// </summary>
    public sealed class MapMarkerSet
    {
        /// <summary>Name of the file in the world data folder.</summary>
        public const string FileName = "markers.lpwm";

        private const uint Magic = 0x4D575050; // "PPWM" little endian marker, checked on read
        private const int FormatVersion = 1;

        /// <summary>The markers.</summary>
        public List<AuthoredMarker> Markers { get; } = new List<AuthoredMarker>();

        /// <summary>Serialises the set.</summary>
        public byte[] ToBytes()
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                w.Write(Magic);
                w.Write(FormatVersion);
                w.Write(Markers.Count);
                foreach (AuthoredMarker m in Markers)
                {
                    w.Write(m.Id ?? "");
                    w.Write(m.TypeName ?? "");
                    w.Write(m.Position.x);
                    w.Write(m.Position.y);
                    w.Write(m.Position.z);
                    w.Write(m.Yaw);
                    w.Write(m.Text ?? "");
                    w.Write(m.Discovered);
                }

                return stream.ToArray();
            }
        }

        /// <summary>Reads a set written by <see cref="ToBytes"/>; throws <see cref="InvalidDataException"/> for foreign or newer data.</summary>
        public static MapMarkerSet FromBytes(byte[] bytes)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            using (var stream = new MemoryStream(bytes))
            using (var r = new BinaryReader(stream))
            {
                try
                {
                    if (r.ReadUInt32() != Magic)
                    {
                        throw new InvalidDataException("Not a marker file.");
                    }

                    int version = r.ReadInt32();
                    if (version > FormatVersion)
                    {
                        throw new InvalidDataException("The marker file was written by a newer version (" + version + ").");
                    }

                    var set = new MapMarkerSet();
                    int count = r.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        var m = new AuthoredMarker { Id = r.ReadString(), TypeName = r.ReadString() };
                        m.Position = new float3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        m.Yaw = r.ReadSingle();
                        m.Text = r.ReadString();
                        m.Discovered = r.ReadBoolean();
                        set.Markers.Add(m);
                    }

                    return set;
                }
                catch (EndOfStreamException e)
                {
                    throw new InvalidDataException("The marker data is truncated.", e);
                }
            }
        }

        /// <summary>A 64-bit hash of the serialised content (bake change detection).</summary>
        public ulong ContentHash()
        {
            ulong h = 0xCBF29CE484222325UL;
            foreach (byte b in ToBytes())
            {
                h = (h ^ b) * 0x100000001B3UL;
            }

            return h;
        }
    }
}
