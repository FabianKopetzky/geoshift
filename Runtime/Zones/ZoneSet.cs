using System;
using System.Collections.Generic;
using System.IO;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Zones
{
    /// <summary>One zone (ZN-01): name, GUID, colour, priority, tags, parent, feather, shapes and property values.</summary>
    public sealed class ZoneDefinition
    {
        /// <summary>Stable identifier (GUID string).</summary>
        public string Id = Guid.NewGuid().ToString("N");

        /// <summary>Display name (<see cref="ZoneIndex.GetZoneByName"/>).</summary>
        public string Name = "Zone";

        /// <summary>Overlay and map colour.</summary>
        public Color Color = new Color(0.3f, 0.8f, 0.4f, 1f);

        /// <summary>Higher priority wins where zones overlap; a child beats its parent at equal priority.</summary>
        public int Priority;

        /// <summary>Free tags for game code.</summary>
        public List<string> Tags = new List<string>();

        /// <summary>Id of the parent zone (nesting), or empty.</summary>
        public string ParentId = "";

        /// <summary>Width in metres of the band inside the border where the zone's influence fades in (0 = hard border).</summary>
        public float Feather;

        /// <summary>The shapes; the zone covers their union.</summary>
        public List<ZoneShape> Shapes = new List<ZoneShape>();

        /// <summary>Property values set on this zone by key; unset properties are inherited from the parent, then the schema default.</summary>
        public Dictionary<string, ZoneValue> Values = new Dictionary<string, ZoneValue>();

        /// <summary>Position in the zone list of its set (set by <see cref="ZoneSet"/> and <see cref="ZoneIndex"/>).</summary>
        public int Index { get; internal set; }

        /// <summary>True if the zone has the tag.</summary>
        public bool HasTag(string tag) => Tags.Contains(tag);

        /// <summary>A deep copy with the same Id.</summary>
        public ZoneDefinition Clone()
        {
            var copy = (ZoneDefinition)MemberwiseClone();
            copy.Tags = new List<string>(Tags);
            copy.Shapes = new List<ZoneShape>(Shapes.Count);
            foreach (ZoneShape s in Shapes)
            {
                copy.Shapes.Add(s.Clone());
            }

            copy.Values = new Dictionary<string, ZoneValue>(Values);
            return copy;
        }
    }

    /// <summary>
    /// All zones of a world plus a snapshot of the schema they were authored against (T-34). Stored as
    /// <c>zones.lpwz</c> in the world's data folder and copied into the baked archive, so a build needs no schema asset.
    /// </summary>
    public sealed class ZoneSet
    {
        /// <summary>File name inside the data folder.</summary>
        public const string FileName = "zones.lpwz";

        private const uint Magic = 0x5A57504C; // "LPWZ"
        private const int FormatVersion = 1;

        /// <summary>The zones.</summary>
        public List<ZoneDefinition> Zones { get; } = new List<ZoneDefinition>();

        /// <summary>The schema properties at the last <see cref="SyncSchema"/> (a copy).</summary>
        public List<ZonePropertyDefinition> Properties { get; } = new List<ZonePropertyDefinition>();

        /// <summary>Incremented by every change made through this class and by <see cref="MarkChanged"/>.</summary>
        public int Version { get; private set; }

        /// <summary>True when changes are not saved yet.</summary>
        public bool IsDirty { get; private set; }

        /// <summary>Adds a zone.</summary>
        public ZoneDefinition Add(ZoneDefinition zone)
        {
            Zones.Add(zone);
            MarkChanged();
            return zone;
        }

        /// <summary>Removes a zone; its children lose their parent.</summary>
        public bool Remove(ZoneDefinition zone)
        {
            if (!Zones.Remove(zone))
            {
                return false;
            }

            foreach (ZoneDefinition z in Zones)
            {
                if (z.ParentId == zone.Id)
                {
                    z.ParentId = "";
                }
            }

            MarkChanged();
            return true;
        }

        /// <summary>Finds a zone by id.</summary>
        public ZoneDefinition Find(string id)
        {
            foreach (ZoneDefinition z in Zones)
            {
                if (z.Id == id)
                {
                    return z;
                }
            }

            return null;
        }

        /// <summary>Marks the set changed (call after editing a zone in place).</summary>
        public void MarkChanged()
        {
            Version++;
            IsDirty = true;
            for (int i = 0; i < Zones.Count; i++)
            {
                Zones[i].Index = i;
            }
        }

        /// <summary>Marks the set saved.</summary>
        public void MarkSaved() => IsDirty = false;

        /// <summary>
        /// Copies the schema's properties into the set. Values stay keyed by property name, so added, removed or
        /// reordered properties keep every existing value (a value whose property is gone is kept but not used).
        /// </summary>
        /// <returns>True if the snapshot changed.</returns>
        public bool SyncSchema(ZoneSchema schema)
        {
            var next = new List<ZonePropertyDefinition>();
            if (schema != null)
            {
                foreach (ZonePropertyDefinition p in schema.Properties)
                {
                    if (p != null && !string.IsNullOrEmpty(p.Key))
                    {
                        next.Add(p.Clone());
                    }
                }
            }

            if (SameProperties(Properties, next))
            {
                return false;
            }

            Properties.Clear();
            Properties.AddRange(next);
            Version++;
            return true;
        }

        /// <summary>A deep copy (used for undo snapshots and by the runtime index).</summary>
        public ZoneSet Clone()
        {
            var copy = new ZoneSet();
            foreach (ZonePropertyDefinition p in Properties)
            {
                copy.Properties.Add(p.Clone());
            }

            foreach (ZoneDefinition z in Zones)
            {
                copy.Zones.Add(z.Clone());
            }

            copy.MarkChanged();
            copy.IsDirty = false;
            return copy;
        }

        /// <summary>Replaces this set's content with <paramref name="other"/>'s (undo).</summary>
        public void CopyFrom(ZoneSet other)
        {
            ZoneSet copy = other.Clone();
            Zones.Clear();
            Zones.AddRange(copy.Zones);
            Properties.Clear();
            Properties.AddRange(copy.Properties);
            MarkChanged();
        }

        /// <summary>Serialises the set (stable: values are written sorted by key).</summary>
        public byte[] ToBytes()
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                w.Write(Magic);
                w.Write(FormatVersion);
                w.Write(Properties.Count);
                foreach (ZonePropertyDefinition p in Properties)
                {
                    w.Write(p.Key ?? "");
                    w.Write((int)p.Type);
                    w.Write(p.DefaultNumber);
                    w.Write(p.DefaultText ?? "");
                    WriteColor(w, p.DefaultColor);
                    w.Write(p.Min);
                    w.Write(p.Max);
                    w.Write(p.Unit ?? "");
                    string[] options = p.EnumOptions ?? Array.Empty<string>();
                    w.Write(options.Length);
                    foreach (string o in options)
                    {
                        w.Write(o ?? "");
                    }

                    w.Write(p.CustomTypeId ?? "");
                }

                w.Write(Zones.Count);
                foreach (ZoneDefinition z in Zones)
                {
                    w.Write(z.Id);
                    w.Write(z.Name ?? "");
                    WriteColor(w, z.Color);
                    w.Write(z.Priority);
                    w.Write(z.Feather);
                    w.Write(z.ParentId ?? "");
                    w.Write(z.Tags.Count);
                    foreach (string t in z.Tags)
                    {
                        w.Write(t ?? "");
                    }

                    w.Write(z.Shapes.Count);
                    foreach (ZoneShape s in z.Shapes)
                    {
                        WriteShape(w, s);
                    }

                    var keys = new List<string>(z.Values.Keys);
                    keys.Sort(StringComparer.Ordinal);
                    w.Write(keys.Count);
                    foreach (string key in keys)
                    {
                        ZoneValue v = z.Values[key];
                        w.Write(key);
                        w.Write(v.X);
                        w.Write(v.Y);
                        w.Write(v.Z);
                        w.Write(v.W);
                        w.Write(v.Text ?? "");
                    }
                }

                w.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>Reads a set written by <see cref="ToBytes"/>. Throws <see cref="InvalidDataException"/> for foreign or newer data.</summary>
        public static ZoneSet FromBytes(byte[] bytes, int offset = 0, int length = -1)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            using (var stream = new MemoryStream(bytes, offset, length < 0 ? bytes.Length - offset : length))
            using (var r = new BinaryReader(stream))
            {
                try
                {
                    if (r.ReadUInt32() != Magic)
                    {
                        throw new InvalidDataException("Not a zone file.");
                    }

                    int version = r.ReadInt32();
                    if (version > FormatVersion)
                    {
                        throw new InvalidDataException("The zone file was written by a newer version (" + version + ").");
                    }

                    var set = new ZoneSet();
                    int props = r.ReadInt32();
                    for (int i = 0; i < props; i++)
                    {
                        var p = new ZonePropertyDefinition
                        {
                            Key = r.ReadString(),
                            Type = (ZonePropertyType)r.ReadInt32(),
                            DefaultNumber = r.ReadSingle(),
                            DefaultText = r.ReadString(),
                            DefaultColor = ReadColor(r),
                            Min = r.ReadSingle(),
                            Max = r.ReadSingle(),
                            Unit = r.ReadString(),
                        };
                        p.EnumOptions = new string[r.ReadInt32()];
                        for (int o = 0; o < p.EnumOptions.Length; o++)
                        {
                            p.EnumOptions[o] = r.ReadString();
                        }

                        p.CustomTypeId = r.ReadString();
                        set.Properties.Add(p);
                    }

                    int zones = r.ReadInt32();
                    for (int i = 0; i < zones; i++)
                    {
                        var z = new ZoneDefinition
                        {
                            Id = r.ReadString(),
                            Name = r.ReadString(),
                            Color = ReadColor(r),
                            Priority = r.ReadInt32(),
                            Feather = r.ReadSingle(),
                            ParentId = r.ReadString(),
                        };
                        int tags = r.ReadInt32();
                        for (int t = 0; t < tags; t++)
                        {
                            z.Tags.Add(r.ReadString());
                        }

                        int shapes = r.ReadInt32();
                        for (int s = 0; s < shapes; s++)
                        {
                            z.Shapes.Add(ReadShape(r));
                        }

                        int values = r.ReadInt32();
                        for (int v = 0; v < values; v++)
                        {
                            string key = r.ReadString();
                            z.Values[key] = new ZoneValue { X = r.ReadSingle(), Y = r.ReadSingle(), Z = r.ReadSingle(), W = r.ReadSingle(), Text = r.ReadString() };
                        }

                        set.Zones.Add(z);
                    }

                    set.MarkChanged();
                    set.IsDirty = false;
                    return set;
                }
                catch (EndOfStreamException e)
                {
                    throw new InvalidDataException("The zone data is truncated.", e);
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

        private static bool SameProperties(List<ZonePropertyDefinition> a, List<ZonePropertyDefinition> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }

            var set = new ZoneSet();
            set.Properties.AddRange(a);
            var other = new ZoneSet();
            other.Properties.AddRange(b);
            byte[] x = set.ToBytes();
            byte[] y = other.ToBytes();
            return x.AsSpan().SequenceEqual(y);
        }

        private static void WriteColor(BinaryWriter w, Color c)
        {
            w.Write(c.r);
            w.Write(c.g);
            w.Write(c.b);
            w.Write(c.a);
        }

        private static Color ReadColor(BinaryReader r) => new Color(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        private static void WriteShape(BinaryWriter w, ZoneShape s)
        {
            w.Write((int)s.Kind);
            w.Write(s.Points.Length);
            foreach (float2 p in s.Points)
            {
                w.Write(p.x);
                w.Write(p.y);
            }

            w.Write(s.MinY);
            w.Write(s.MaxY);
            WriteFloat3(w, s.Center);
            WriteFloat3(w, s.Size);
            w.Write(s.YawDegrees);
            w.Write(s.Radius);
            w.Write(s.HullPoints.Length);
            foreach (float3 p in s.HullPoints)
            {
                WriteFloat3(w, p);
            }
        }

        private static ZoneShape ReadShape(BinaryReader r)
        {
            var s = new ZoneShape { Kind = (ZoneShapeKind)r.ReadInt32() };
            s.Points = new float2[r.ReadInt32()];
            for (int i = 0; i < s.Points.Length; i++)
            {
                s.Points[i] = new float2(r.ReadSingle(), r.ReadSingle());
            }

            s.MinY = r.ReadSingle();
            s.MaxY = r.ReadSingle();
            s.Center = ReadFloat3(r);
            s.Size = ReadFloat3(r);
            s.YawDegrees = r.ReadSingle();
            s.Radius = r.ReadSingle();
            s.HullPoints = new float3[r.ReadInt32()];
            for (int i = 0; i < s.HullPoints.Length; i++)
            {
                s.HullPoints[i] = ReadFloat3(r);
            }

            s.Prepare();
            return s;
        }

        private static void WriteFloat3(BinaryWriter w, float3 v)
        {
            w.Write(v.x);
            w.Write(v.y);
            w.Write(v.z);
        }

        private static float3 ReadFloat3(BinaryReader r) => new float3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }
}
