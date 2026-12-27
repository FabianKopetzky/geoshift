using System;
using System.Collections.Generic;
using UnityEngine;

namespace LowPolyWorldbuilder.Zones
{
    /// <summary>The type of a zone property (ZN-02).</summary>
    public enum ZonePropertyType
    {
        /// <summary>A float; blended across overlaps and feather bands.</summary>
        Float,

        /// <summary>An integer; blended like a float and rounded.</summary>
        Int,

        /// <summary>A bool; categorical (the highest-priority zone decides).</summary>
        Bool,

        /// <summary>A string; categorical.</summary>
        String,

        /// <summary>A colour; blended per channel.</summary>
        Color,

        /// <summary>One of a list of options (stored as the option index); categorical.</summary>
        Enum,

        /// <summary>A type supplied through <see cref="IZonePropertyType"/>, found by <see cref="ZonePropertyDefinition.CustomTypeId"/>.</summary>
        Custom,
    }

    /// <summary>
    /// The value of one property in one zone. Numbers, bools and enum indices use <see cref="X"/>; colours use
    /// <see cref="X"/> to <see cref="W"/> (RGBA); strings use <see cref="Text"/>. Custom types may use all fields.
    /// </summary>
    public struct ZoneValue : IEquatable<ZoneValue>
    {
        /// <summary>First number (float, int, bool, enum index, red).</summary>
        public float X;

        /// <summary>Second number (green).</summary>
        public float Y;

        /// <summary>Third number (blue).</summary>
        public float Z;

        /// <summary>Fourth number (alpha).</summary>
        public float W;

        /// <summary>Text of a string value.</summary>
        public string Text;

        /// <summary>A float value.</summary>
        public static ZoneValue FromFloat(float value) => new ZoneValue { X = value };

        /// <summary>An integer value.</summary>
        public static ZoneValue FromInt(int value) => new ZoneValue { X = value };

        /// <summary>A bool value.</summary>
        public static ZoneValue FromBool(bool value) => new ZoneValue { X = value ? 1f : 0f };

        /// <summary>A string value.</summary>
        public static ZoneValue FromString(string value) => new ZoneValue { Text = value ?? "" };

        /// <summary>A colour value.</summary>
        public static ZoneValue FromColor(Color value) => new ZoneValue { X = value.r, Y = value.g, Z = value.b, W = value.a };

        /// <summary>The value as a colour.</summary>
        public Color AsColor => new Color(X, Y, Z, W);

        /// <inheritdoc/>
        public bool Equals(ZoneValue other) => X == other.X && Y == other.Y && Z == other.Z && W == other.W && string.Equals(Text ?? "", other.Text ?? "", StringComparison.Ordinal);

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is ZoneValue v && Equals(v);

        /// <inheritdoc/>
        public override int GetHashCode() => HashCode.Combine(X, Y, Z, W, Text);
    }

    /// <summary>
    /// A custom zone property type (ZN-02). Register an implementation with <see cref="ZoneTypeRegistry"/>, set
    /// <see cref="ZonePropertyDefinition.Type"/> to <see cref="ZonePropertyType.Custom"/> and its
    /// <see cref="ZonePropertyDefinition.CustomTypeId"/> to <see cref="Id"/>.
    /// </summary>
    public interface IZonePropertyType
    {
        /// <summary>Identifier stored in the schema.</summary>
        string Id { get; }

        /// <summary>True if values blend across overlaps (<see cref="Blend"/>); false if the highest priority decides.</summary>
        bool Blendable { get; }

        /// <summary>Blends <paramref name="a"/> towards <paramref name="b"/> by <paramref name="t"/> (0 to 1). Must not allocate.</summary>
        ZoneValue Blend(in ZoneValue a, in ZoneValue b, float t);
    }

    /// <summary>The custom property types known to a <see cref="ZoneIndex"/>. An instance, never global (PK-04).</summary>
    public sealed class ZoneTypeRegistry
    {
        private readonly Dictionary<string, IZonePropertyType> _types = new Dictionary<string, IZonePropertyType>();

        /// <summary>Adds or replaces a type.</summary>
        public void Register(IZonePropertyType type)
        {
            if (type == null || string.IsNullOrEmpty(type.Id))
            {
                throw new ArgumentException("A custom zone property type needs an Id.", nameof(type));
            }

            _types[type.Id] = type;
        }

        /// <summary>Finds a type by identifier.</summary>
        public bool TryGet(string id, out IZonePropertyType type)
        {
            type = null;
            return id != null && _types.TryGetValue(id, out type);
        }
    }

    /// <summary>Definition of one zone property: key, type, default, range and unit (ZN-02).</summary>
    [Serializable]
    public sealed class ZonePropertyDefinition
    {
        /// <summary>Unique key (the name used in queries).</summary>
        public string Key = "Property";

        /// <summary>Property type.</summary>
        public ZonePropertyType Type;

        /// <summary>Default of a float, int, bool (0 or 1) or enum (option index) property.</summary>
        public float DefaultNumber;

        /// <summary>Default of a string property.</summary>
        public string DefaultText = "";

        /// <summary>Default of a colour property.</summary>
        public Color DefaultColor = Color.white;

        /// <summary>Smallest value of a float or int property (applies when <see cref="Max"/> is above it).</summary>
        public float Min;

        /// <summary>Largest value of a float or int property; not above <see cref="Min"/> means no range.</summary>
        public float Max;

        /// <summary>Unit label for the inspector, for example "°C".</summary>
        public string Unit = "";

        /// <summary>Options of an enum property.</summary>
        public string[] EnumOptions = Array.Empty<string>();

        /// <summary>Identifier of a custom type (<see cref="IZonePropertyType.Id"/>).</summary>
        public string CustomTypeId = "";

        /// <summary>True if the property has a range.</summary>
        public bool HasRange => Max > Min;

        /// <summary>The default as a value.</summary>
        public ZoneValue DefaultValue
        {
            get
            {
                switch (Type)
                {
                    case ZonePropertyType.String:
                        return ZoneValue.FromString(DefaultText);
                    case ZonePropertyType.Color:
                        return ZoneValue.FromColor(DefaultColor);
                    case ZonePropertyType.Custom:
                        return new ZoneValue { X = DefaultNumber, Text = DefaultText ?? "" };
                    default:
                        return ZoneValue.FromFloat(DefaultNumber);
                }
            }
        }

        /// <summary>Clamps a number to the range (if any).</summary>
        public float Clamp(float value) => HasRange ? Mathf.Clamp(value, Min, Max) : value;

        /// <summary>A copy.</summary>
        public ZonePropertyDefinition Clone()
        {
            var copy = (ZonePropertyDefinition)MemberwiseClone();
            copy.EnumOptions = (string[])(EnumOptions ?? Array.Empty<string>()).Clone();
            return copy;
        }
    }

    /// <summary>
    /// The properties zones can carry (ZN-02, T-34). Create it with <i>Assets > Create > Geoshift > Zone Schema</i>
    /// (a new schema has one placeholder property) and assign it to the world.
    /// Values are stored per zone by property key, so adding or reordering properties keeps existing values.
    /// </summary>
    [CreateAssetMenu(fileName = "ZoneSchema", menuName = "Geoshift/Zone Schema")]
    public sealed class ZoneSchema : ScriptableObject
    {
        [SerializeField]
        private List<ZonePropertyDefinition> _properties = new List<ZonePropertyDefinition>();

        /// <summary>The properties in display order.</summary>
        public List<ZonePropertyDefinition> Properties => _properties;

        /// <summary>Index of a property by key, or -1.</summary>
        public int IndexOf(string key)
        {
            for (int i = 0; i < _properties.Count; i++)
            {
                if (_properties[i] != null && string.Equals(_properties[i].Key, key, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Adds a property (keys must be unique; an existing key is replaced).</summary>
        public void Add(ZonePropertyDefinition property)
        {
            int index = IndexOf(property.Key);
            if (index >= 0)
            {
                _properties[index] = property;
            }
            else
            {
                _properties.Add(property);
            }
        }

        /// <summary>Replaces all properties with a single placeholder, as in a new asset.</summary>
        public void ResetToDefaults()
        {
            _properties.Clear();
            _properties.Add(new ZonePropertyDefinition());
        }

        /// <summary>Fills the schema with the starter template of ZN-02 (Temperature, Humidity, Danger Level, Ambient Audio).</summary>
        public void ApplyStarterTemplate()
        {
            _properties.Clear();
            _properties.Add(new ZonePropertyDefinition { Key = "Temperature", Type = ZonePropertyType.Float, DefaultNumber = 15f, Min = -50f, Max = 60f, Unit = "°C" });
            _properties.Add(new ZonePropertyDefinition { Key = "Humidity", Type = ZonePropertyType.Float, DefaultNumber = 0.5f, Min = 0f, Max = 1f, Unit = "" });
            _properties.Add(new ZonePropertyDefinition { Key = "Danger Level", Type = ZonePropertyType.Int, DefaultNumber = 0f, Min = 0f, Max = 10f });
            _properties.Add(new ZonePropertyDefinition { Key = "Ambient Audio", Type = ZonePropertyType.String, DefaultText = "" });
        }

        /// <summary>Creates a schema in memory with the starter template (tests and scripts).</summary>
        public static ZoneSchema CreateStarter()
        {
            var schema = CreateInstance<ZoneSchema>();
            schema.ApplyStarterTemplate();
            return schema;
        }

        private void Reset() => ResetToDefaults();
    }
}
