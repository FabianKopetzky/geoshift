using System;
using System.Collections.Generic;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Zones
{
    /// <summary>One zone outline for a map overlay (<see cref="ZoneIndex.MapEntries"/>).</summary>
    public struct ZoneMapEntry
    {
        /// <summary>The zone.</summary>
        public ZoneDefinition Zone;

        /// <summary>Text to draw (the zone name).</summary>
        public string Label;

        /// <summary>Tint of the zone.</summary>
        public Color Color;

        /// <summary>Closed outline in world (x, z).</summary>
        public float2[] Outline;

        /// <summary>Where the label belongs, in world (x, z).</summary>
        public float2 LabelPosition;

        /// <summary>The zone's priority (entries are sorted low to high, the order to draw in).</summary>
        public int Priority;
    }

    /// <summary>One zone covering a point: the zone, how far inside it the point is and its influence there.</summary>
    public struct ZoneHit
    {
        /// <summary>The zone.</summary>
        public ZoneDefinition Zone;

        /// <summary>Signed distance to the zone's border in metres: negative inside.</summary>
        public float Distance;

        /// <summary>Influence from 0 at the border to 1 one feather distance inside (1 everywhere with no feather).</summary>
        public float Weight;
    }

    /// <summary>
    /// Spatial index and query API over a <see cref="ZoneSet"/> (ZN-04, ZN-06). Candidate shapes sit in a 64 m grid;
    /// a query tests only the shapes of one cell. Queries never allocate: the covering zones are collected in a
    /// stack buffer of <see cref="MaxStack"/> entries (more overlap than that drops the lowest priorities).
    /// </summary>
    /// <remarks>
    /// <b>Rules.</b> Zones covering a point are sorted by priority (highest first); at equal priority a child comes
    /// before its parent. A zone's property value is its own, else its parent's, else the schema default (a zone without
    /// any value leaves the property alone). <b>Numeric</b> properties (float, int, colour, blendable custom) start at
    /// the schema default and blend towards each covering zone from the lowest priority to the highest, by the zone's
    /// weight (<see cref="ZoneHit.Weight"/>), so a feathered border fades smoothly into whatever lies below.
    /// <b>Categorical</b> properties (bool, string, enum, other custom) take the highest-priority covering zone's value.
    /// The index is a snapshot: build a new one after the set changes.
    /// </remarks>
    public sealed class ZoneIndex
    {
        /// <summary>Edge of a grid cell in metres.</summary>
        public const float CellSize = 64f;

        /// <summary>Largest margin of <see cref="GetZonesNear"/> (shapes are registered in cells this far beyond their bounds).</summary>
        public const float MaxMargin = 16f;

        /// <summary>Most overlapping zones one query considers.</summary>
        public const int MaxStack = 32;

        private struct ShapeRef
        {
            public int Zone;
            public ZoneShape Shape;
        }

        private struct Candidate
        {
            public int Zone;
            public float Distance;
        }

        private readonly ZoneDefinition[] _zones;
        private readonly ZonePropertyDefinition[] _properties;
        private readonly Dictionary<string, int> _propertyIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, ZoneDefinition> _byId = new Dictionary<string, ZoneDefinition>(StringComparer.Ordinal);
        private readonly Dictionary<string, ZoneDefinition> _byName = new Dictionary<string, ZoneDefinition>(StringComparer.Ordinal);
        private readonly Dictionary<long, ShapeRef[]> _cells = new Dictionary<long, ShapeRef[]>();
        private readonly ShapeRef[][] _zoneShapes;
        private readonly ZoneValue[] _values; // zone × property
        private readonly bool[] _hasValue;
        private readonly int[] _depth;
        private readonly IZonePropertyType[] _custom;
        private ZoneMapEntry[] _mapEntries;

        /// <summary>An index with no zones.</summary>
        public ZoneIndex()
            : this(new ZoneSet())
        {
        }

        /// <summary>Builds the index from a copy of <paramref name="set"/>.</summary>
        /// <param name="set">The zones and their schema snapshot.</param>
        /// <param name="types">Custom property types; null knows none (their values are then categorical).</param>
        public ZoneIndex(ZoneSet set, ZoneTypeRegistry types = null)
        {
            if (set == null)
            {
                throw new ArgumentNullException(nameof(set));
            }

            ZoneSet copy = set.Clone();
            _zones = copy.Zones.ToArray();
            _properties = copy.Properties.ToArray();
            _custom = new IZonePropertyType[_properties.Length];
            for (int p = 0; p < _properties.Length; p++)
            {
                _propertyIndex[_properties[p].Key] = p;
                if (_properties[p].Type == ZonePropertyType.Custom && types != null && types.TryGet(_properties[p].CustomTypeId, out IZonePropertyType t))
                {
                    _custom[p] = t;
                }
            }

            for (int i = 0; i < _zones.Length; i++)
            {
                _zones[i].Index = i;
                _byId[_zones[i].Id] = _zones[i];
                _byName[_zones[i].Name ?? ""] = _zones[i];
            }

            _depth = new int[_zones.Length];
            for (int i = 0; i < _zones.Length; i++)
            {
                ZoneDefinition z = _zones[i];
                int depth = 0;
                for (ZoneDefinition up = ParentOf(z); up != null && depth < 64; up = ParentOf(up))
                {
                    depth++;
                }

                _depth[i] = depth;
            }

            int count = _properties.Length;
            _values = new ZoneValue[_zones.Length * count];
            _hasValue = new bool[_zones.Length * count];
            for (int i = 0; i < _zones.Length; i++)
            {
                for (int p = 0; p < count; p++)
                {
                    ResolveValue(_zones[i], p, out _values[i * count + p], out _hasValue[i * count + p]);
                }
            }

            _zoneShapes = new ShapeRef[_zones.Length][];
            var building = new Dictionary<long, List<ShapeRef>>();
            for (int i = 0; i < _zones.Length; i++)
            {
                _zoneShapes[i] = new ShapeRef[_zones[i].Shapes.Count];
                for (int s = 0; s < _zones[i].Shapes.Count; s++)
                {
                    ZoneShape shape = _zones[i].Shapes[s];
                    shape.Prepare();
                    var reference = new ShapeRef { Zone = i, Shape = shape };
                    _zoneShapes[i][s] = reference;
                    int x0 = (int)math.floor((shape.BoundsMin.x - MaxMargin) / CellSize), x1 = (int)math.floor((shape.BoundsMax.x + MaxMargin) / CellSize);
                    int z0 = (int)math.floor((shape.BoundsMin.z - MaxMargin) / CellSize), z1 = (int)math.floor((shape.BoundsMax.z + MaxMargin) / CellSize);
                    for (int cz = z0; cz <= z1; cz++)
                    {
                        for (int cx = x0; cx <= x1; cx++)
                        {
                            long key = Key(cx, cz);
                            if (!building.TryGetValue(key, out List<ShapeRef> list))
                            {
                                list = new List<ShapeRef>(4);
                                building[key] = list;
                            }

                            list.Add(reference);
                        }
                    }
                }
            }

            foreach (KeyValuePair<long, List<ShapeRef>> pair in building)
            {
                _cells[pair.Key] = pair.Value.ToArray();
            }
        }

        /// <summary>All zones in definition order.</summary>
        public IReadOnlyList<ZoneDefinition> Zones => _zones;

        /// <summary>Number of zones.</summary>
        public int Count => _zones.Length;

        /// <summary>The schema properties this index knows.</summary>
        public IReadOnlyList<ZonePropertyDefinition> Properties => _properties;

        /// <summary>
        /// Outlines and labels of the zones for map overlays (T-35, ZN-08, MM-05), one entry per polygon, box, sphere or hull
        /// shape (a box is its rotated rectangle, a sphere a 24-gon, a hull its horizontal bounding rectangle). Built once.
        /// </summary>
        public IReadOnlyList<ZoneMapEntry> MapEntries => _mapEntries ??= BuildMapEntries();

        /// <summary>
        /// The loaded world's floating origin (T-43), or null. Query positions are Unity space (what transforms report) and
        /// are converted to the zones' world coordinates; <see cref="MapEntries"/> stay in world coordinates.
        /// </summary>
        public LowPolyWorldbuilder.Core.OriginFrame Origin { get; set; }

        /// <summary>
        /// The share of each of <paramref name="zones"/> that shows at <paramref name="position"/> when the covering zones are
        /// stacked by priority: the highest-priority zone takes its weight, the next one takes its weight of what is left, and so
        /// on. Weights are continuous across feathered borders and never sum above 1. Used by <c>ZoneVolumeBlender</c>.
        /// </summary>
        /// <param name="position">Position in Unity space (see <see cref="Origin"/>).</param>
        /// <param name="zones">The zones to weigh.</param>
        /// <param name="result">Receives one weight per zone (at least <c>zones.Count</c> long); zones not covering the point get 0.</param>
        public unsafe void GetStackWeights(float3 position, IReadOnlyList<ZoneDefinition> zones, float[] result)
        {
            for (int i = 0; i < zones.Count; i++)
            {
                result[i] = 0f;
            }

            Candidate* buffer = stackalloc Candidate[MaxStack];
            int n = Collect(position, 0f, buffer);
            float remaining = 1f;
            for (int k = 0; k < n && remaining > 1e-5f; k++)
            {
                ZoneDefinition z = _zones[buffer[k].Zone];
                float w = WeightOf(z, buffer[k].Distance) * remaining;
                for (int i = 0; i < zones.Count; i++)
                {
                    if (ReferenceEquals(zones[i], z))
                    {
                        result[i] += w;
                    }
                }

                remaining -= w;
            }
        }

        /// <summary>The zone with the id, or null (<c>GetZoneById</c>).</summary>
        public ZoneDefinition GetZoneById(string id) => id != null && _byId.TryGetValue(id, out ZoneDefinition z) ? z : null;

        /// <summary>The zone with the name (the last one if several share it), or null (<c>GetZoneByName</c>).</summary>
        public ZoneDefinition GetZoneByName(string name) => name != null && _byName.TryGetValue(name, out ZoneDefinition z) ? z : null;

        /// <summary>The parent of a zone, or null.</summary>
        public ZoneDefinition GetParent(ZoneDefinition zone) => ParentOf(zone);

        /// <summary>True if the schema has a property with this key.</summary>
        public bool HasProperty(string key) => key != null && _propertyIndex.ContainsKey(key);

        /// <summary>The highest-priority zone covering <paramref name="position"/>, or null (<c>GetZoneAt</c>).</summary>
        public unsafe ZoneDefinition GetZoneAt(float3 position)
        {
            Candidate* buffer = stackalloc Candidate[MaxStack];
            int n = Collect(position, 0f, buffer);
            return n > 0 ? _zones[buffer[0].Zone] : null;
        }

        /// <summary>Fills <paramref name="result"/> with every zone covering the position, highest priority first (<c>GetZonesAt</c>).</summary>
        /// <returns>The number of zones.</returns>
        public unsafe int GetZonesAt(float3 position, List<ZoneDefinition> result)
        {
            result.Clear();
            Candidate* buffer = stackalloc Candidate[MaxStack];
            int n = Collect(position, 0f, buffer);
            for (int i = 0; i < n; i++)
            {
                result.Add(_zones[buffer[i].Zone]);
            }

            return n;
        }

        /// <summary>Like <see cref="GetZonesAt(float3, List{ZoneDefinition})"/> with each zone's distance and weight (the full stack, ZN-04).</summary>
        public unsafe int GetZoneStackAt(float3 position, List<ZoneHit> result)
        {
            result.Clear();
            Candidate* buffer = stackalloc Candidate[MaxStack];
            int n = Collect(position, 0f, buffer);
            for (int i = 0; i < n; i++)
            {
                ZoneDefinition z = _zones[buffer[i].Zone];
                result.Add(new ZoneHit { Zone = z, Distance = buffer[i].Distance, Weight = WeightOf(z, buffer[i].Distance) });
            }

            return n;
        }

        /// <summary>
        /// Fills <paramref name="result"/> with the zones whose border is within <paramref name="margin"/> metres of the
        /// position (inside or just outside), highest priority first. Used by trackers for hysteresis.
        /// </summary>
        public unsafe int GetZonesNear(float3 position, float margin, List<ZoneHit> result)
        {
            result.Clear();
            Candidate* buffer = stackalloc Candidate[MaxStack];
            int n = Collect(position, math.clamp(margin, 0f, MaxMargin), buffer);
            for (int i = 0; i < n; i++)
            {
                ZoneDefinition z = _zones[buffer[i].Zone];
                result.Add(new ZoneHit { Zone = z, Distance = buffer[i].Distance, Weight = WeightOf(z, buffer[i].Distance) });
            }

            return n;
        }

        /// <summary>Signed distance from the position to the zone's border (negative inside); <c>float.MaxValue</c> for a zone without shapes.</summary>
        public float SignedDistance(ZoneDefinition zone, float3 position)
        {
            if (zone == null || zone.Index < 0 || zone.Index >= _zones.Length || !ReferenceEquals(_zones[zone.Index], zone))
            {
                return float.MaxValue;
            }

            float best = float.MaxValue;
            position = Origin != null ? Origin.ToWorld(position) : position;
            ShapeRef[] shapes = _zoneShapes[zone.Index];
            for (int i = 0; i < shapes.Length; i++)
            {
                best = math.min(best, shapes[i].Shape.SignedDistance(position));
            }

            return best;
        }

        /// <summary>The zone's influence at the position: 0 outside or on the border, up to 1 deeper than its feather.</summary>
        public float GetWeight(ZoneDefinition zone, float3 position)
        {
            float d = SignedDistance(zone, position);
            return d > 0f ? 0f : WeightOf(zone, d);
        }

        /// <summary>A float property at the position (blended). Unknown keys and other types return 0.</summary>
        public float GetFloat(float3 position, string key) => _propertyIndex.TryGetValue(key ?? "", out int p) ? ReadNumber(position, p).X : 0f;

        /// <summary>An int property at the position (blended, rounded).</summary>
        public int GetInt(float3 position, string key) => _propertyIndex.TryGetValue(key ?? "", out int p) ? (int)math.round(ReadNumber(position, p).X) : 0;

        /// <summary>A colour property at the position (blended).</summary>
        public Color GetColor(float3 position, string key)
        {
            if (!_propertyIndex.TryGetValue(key ?? "", out int p))
            {
                return Color.white;
            }

            return ReadNumber(position, p).AsColor;
        }

        /// <summary>A bool property at the position (highest priority).</summary>
        public bool GetBool(float3 position, string key) => _propertyIndex.TryGetValue(key ?? "", out int p) && ReadCategorical(position, p).X > 0.5f;

        /// <summary>A string property at the position (highest priority); empty for unknown keys.</summary>
        public string GetString(float3 position, string key) => _propertyIndex.TryGetValue(key ?? "", out int p) ? ReadCategorical(position, p).Text ?? "" : "";

        /// <summary>An enum property's option index at the position (highest priority).</summary>
        public int GetEnumIndex(float3 position, string key) => _propertyIndex.TryGetValue(key ?? "", out int p) ? (int)ReadCategorical(position, p).X : 0;

        /// <summary>
        /// The raw value of a property at the position, blended or categorical by the property's type. Returns false for an
        /// unknown key.
        /// </summary>
        public bool TryGetValue(float3 position, string key, out ZoneValue value)
        {
            value = default;
            if (!_propertyIndex.TryGetValue(key ?? "", out int p))
            {
                return false;
            }

            value = IsNumeric(p) ? ReadNumber(position, p) : ReadCategorical(position, p);
            return true;
        }

        /// <summary>
        /// A property at the position (<c>GetProperty&lt;T&gt;</c>): <c>float</c>, <c>int</c>, <c>bool</c>, <c>string</c> or
        /// <c>UnityEngine.Color</c>. Numbers and colours blend across overlaps and feathers; the rest take the highest priority.
        /// Unknown keys and other types return the default of <typeparamref name="T"/>. Does not allocate (except a string result's
        /// own text, which is shared, never copied).
        /// </summary>
        public T GetProperty<T>(float3 position, string key)
        {
            T result = default;
            if (typeof(T) == typeof(float))
            {
                float v = GetFloat(position, key);
                result = UnsafeUtility.As<float, T>(ref v);
            }
            else if (typeof(T) == typeof(int))
            {
                int v = GetInt(position, key);
                result = UnsafeUtility.As<int, T>(ref v);
            }
            else if (typeof(T) == typeof(bool))
            {
                bool v = GetBool(position, key);
                result = UnsafeUtility.As<bool, T>(ref v);
            }
            else if (typeof(T) == typeof(Color))
            {
                Color v = GetColor(position, key);
                result = UnsafeUtility.As<Color, T>(ref v);
            }
            else if (typeof(T) == typeof(string))
            {
                string v = GetString(position, key);
                result = UnsafeUtility.As<string, T>(ref v);
            }

            return result;
        }

        /// <summary>The value of a property on one zone after inheritance (own, else parent's, else the default).</summary>
        public ZoneValue GetZoneValue(ZoneDefinition zone, string key)
        {
            if (zone == null || zone.Index < 0 || zone.Index >= _zones.Length || !_propertyIndex.TryGetValue(key ?? "", out int p) || !ReferenceEquals(_zones[zone.Index], zone))
            {
                return default;
            }

            int i = zone.Index * _properties.Length + p;
            return _hasValue[i] ? _values[i] : _properties[p].DefaultValue;
        }

        private bool IsNumeric(int property)
        {
            switch (_properties[property].Type)
            {
                case ZonePropertyType.Float:
                case ZonePropertyType.Int:
                case ZonePropertyType.Color:
                    return true;
                case ZonePropertyType.Custom:
                    return _custom[property] != null && _custom[property].Blendable;
                default:
                    return false;
            }
        }

        private unsafe ZoneValue ReadNumber(float3 position, int property)
        {
            Candidate* buffer = stackalloc Candidate[MaxStack];
            int n = Collect(position, 0f, buffer);
            ZonePropertyDefinition def = _properties[property];
            ZoneValue value = def.DefaultValue;
            int count = _properties.Length;
            for (int i = n - 1; i >= 0; i--)
            {
                int zone = buffer[i].Zone;
                int slot = zone * count + property;
                if (!_hasValue[slot])
                {
                    continue;
                }

                float w = WeightOf(_zones[zone], buffer[i].Distance);
                ZoneValue target = _values[slot];
                if (def.Type == ZonePropertyType.Custom)
                {
                    value = _custom[property].Blend(value, target, w);
                }
                else
                {
                    value = new ZoneValue
                    {
                        X = math.lerp(value.X, target.X, w),
                        Y = math.lerp(value.Y, target.Y, w),
                        Z = math.lerp(value.Z, target.Z, w),
                        W = math.lerp(value.W, target.W, w),
                    };
                }
            }

            if (def.Type == ZonePropertyType.Float || def.Type == ZonePropertyType.Int)
            {
                value.X = def.Clamp(value.X);
            }

            return value;
        }

        private unsafe ZoneValue ReadCategorical(float3 position, int property)
        {
            Candidate* buffer = stackalloc Candidate[MaxStack];
            int n = Collect(position, 0f, buffer);
            int count = _properties.Length;
            for (int i = 0; i < n; i++)
            {
                int slot = buffer[i].Zone * count + property;
                if (_hasValue[slot])
                {
                    return _values[slot];
                }
            }

            return _properties[property].DefaultValue;
        }

        private static float WeightOf(ZoneDefinition zone, float distance)
        {
            return zone.Feather > 1e-4f ? math.saturate(-distance / zone.Feather) : 1f;
        }

        private ZoneDefinition ParentOf(ZoneDefinition zone)
        {
            return zone != null && !string.IsNullOrEmpty(zone.ParentId) && _byId.TryGetValue(zone.ParentId, out ZoneDefinition p) && !ReferenceEquals(p, zone) ? p : null;
        }

        private void ResolveValue(ZoneDefinition zone, int property, out ZoneValue value, out bool has)
        {
            string key = _properties[property].Key;
            ZoneDefinition z = zone;
            for (int guard = 0; z != null && guard < 64; guard++)
            {
                if (z.Values.TryGetValue(key, out value))
                {
                    has = true;
                    return;
                }

                z = ParentOf(z);
            }

            value = default;
            has = false;
        }

        private ZoneMapEntry[] BuildMapEntries()
        {
            var list = new List<ZoneMapEntry>();
            foreach (ZoneDefinition zone in _zones)
            {
                foreach (ZoneShape shape in zone.Shapes)
                {
                    float2[] outline = OutlineOf(shape);
                    if (outline.Length < 3)
                    {
                        continue;
                    }

                    float2 centre = (new float2(shape.BoundsMin.x, shape.BoundsMin.z) + new float2(shape.BoundsMax.x, shape.BoundsMax.z)) * 0.5f;
                    list.Add(new ZoneMapEntry { Zone = zone, Label = zone.Name, Color = zone.Color, Outline = outline, LabelPosition = centre, Priority = zone.Priority });
                }
            }

            list.Sort((a, b) => a.Priority.CompareTo(b.Priority)); // low priority first: draw order
            return list.ToArray();
        }

        private static float2[] OutlineOf(ZoneShape s)
        {
            switch (s.Kind)
            {
                case ZoneShapeKind.Polygon:
                    return (float2[])s.Points.Clone();
                case ZoneShapeKind.Box:
                {
                    float2 sc = s.BoxSinCos;
                    float2 half = new float2(math.abs(s.Size.x), math.abs(s.Size.z)) * 0.5f;
                    var corners = new float2[4];
                    for (int i = 0; i < 4; i++)
                    {
                        float2 l = new float2((i == 0 || i == 3) ? -half.x : half.x, i < 2 ? -half.y : half.y);
                        corners[i] = new float2(s.Center.x + sc.y * l.x + sc.x * l.y, s.Center.z - sc.x * l.x + sc.y * l.y);
                    }

                    return corners;
                }

                case ZoneShapeKind.Sphere:
                {
                    var ring = new float2[24];
                    for (int i = 0; i < ring.Length; i++)
                    {
                        float a = i / (float)ring.Length * math.PI * 2f;
                        ring[i] = new float2(s.Center.x + math.cos(a) * s.Radius, s.Center.z + math.sin(a) * s.Radius);
                    }

                    return ring;
                }

                default:
                    if (s.HullPoints.Length == 0)
                    {
                        return Array.Empty<float2>();
                    }

                    return new[]
                    {
                        new float2(s.BoundsMin.x, s.BoundsMin.z), new float2(s.BoundsMax.x, s.BoundsMin.z),
                        new float2(s.BoundsMax.x, s.BoundsMax.z), new float2(s.BoundsMin.x, s.BoundsMax.z),
                    };
            }
        }

        private static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;

        /// <summary>
        /// Fills the buffer with the zones whose distance is at most <paramref name="margin"/>, sorted by priority
        /// (highest first), then depth (children first), then definition order.
        /// </summary>
        private unsafe int Collect(float3 p, float margin, Candidate* buffer)
        {
            p = Origin != null ? Origin.ToWorld(p) : p;
            if (!_cells.TryGetValue(Key((int)math.floor(p.x / CellSize), (int)math.floor(p.z / CellSize)), out ShapeRef[] cell))
            {
                return 0;
            }

            int n = 0;
            for (int i = 0; i < cell.Length; i++)
            {
                ShapeRef r = cell[i];
                if (math.any(p < r.Shape.BoundsMin - margin) || math.any(p > r.Shape.BoundsMax + margin))
                {
                    continue; // outside the bounding box by more than the margin: cannot be within it
                }

                float d = r.Shape.SignedDistance(p);
                if (d > margin)
                {
                    continue;
                }

                int found = -1;
                for (int k = 0; k < n; k++)
                {
                    if (buffer[k].Zone == r.Zone)
                    {
                        found = k;
                        break;
                    }
                }

                if (found >= 0)
                {
                    buffer[found].Distance = math.min(buffer[found].Distance, d);
                }
                else if (n < MaxStack)
                {
                    buffer[n++] = new Candidate { Zone = r.Zone, Distance = d };
                }
            }

            // Insertion sort: n is small.
            for (int i = 1; i < n; i++)
            {
                Candidate c = buffer[i];
                int j = i - 1;
                while (j >= 0 && Before(c.Zone, buffer[j].Zone))
                {
                    buffer[j + 1] = buffer[j];
                    j--;
                }

                buffer[j + 1] = c;
            }

            return n;
        }

        private bool Before(int a, int b)
        {
            int pa = _zones[a].Priority, pb = _zones[b].Priority;
            if (pa != pb)
            {
                return pa > pb;
            }

            if (_depth[a] != _depth[b])
            {
                return _depth[a] > _depth[b];
            }

            return a < b;
        }
    }
}
