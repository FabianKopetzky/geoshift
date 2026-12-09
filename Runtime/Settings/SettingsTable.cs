using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace LowPolyWorldbuilder.Settings
{
    /// <summary>One runtime-adjustable setting found in <see cref="WorldSettingsValues"/>.</summary>
    public sealed class SettingField
    {
        private readonly FieldInfo _outer;
        private readonly FieldInfo _leaf;

        internal SettingField(FieldInfo outer, FieldInfo leaf, RuntimeAdjustableAttribute attribute)
        {
            _outer = outer;
            _leaf = leaf;
            Path = outer != null ? outer.Name + "." + leaf.Name : leaf.Name;
            Label = !string.IsNullOrEmpty(attribute.Label) ? attribute.Label : SplitWords(leaf.Name);
            Group = !string.IsNullOrEmpty(attribute.Group) ? attribute.Group : outer != null ? SplitWords(outer.Name) : "General";
            Tooltip = leaf.GetCustomAttribute<TooltipAttribute>()?.tooltip ?? "";
            var range = leaf.GetCustomAttribute<RangeAttribute>();
            var min = leaf.GetCustomAttribute<MinAttribute>();
            Min = range != null ? range.min : min != null ? min.min : float.NegativeInfinity;
            Max = range != null ? range.max : float.PositiveInfinity;
        }

        /// <summary>
        /// Dotted path from <see cref="WorldSettingsValues"/>, for example <c>Radii.TerrainVisual</c>. It is also the
        /// serialized property path below the values field, and the key in presets.
        /// </summary>
        public string Path { get; }

        /// <summary>Display label.</summary>
        public string Label { get; }

        /// <summary>Group heading.</summary>
        public string Group { get; }

        /// <summary>Tooltip text (from <see cref="TooltipAttribute"/>).</summary>
        public string Tooltip { get; }

        /// <summary>Value type: float, int, bool or an enum.</summary>
        public Type ValueType => _leaf.FieldType;

        /// <summary>Smallest valid value (from <see cref="RangeAttribute"/> or <see cref="MinAttribute"/>).</summary>
        public float Min { get; }

        /// <summary>Largest valid value (from <see cref="RangeAttribute"/>), or infinity.</summary>
        public float Max { get; }

        /// <summary>Reads the value (boxed).</summary>
        public object GetValue(WorldSettingsValues values)
        {
            object holder = _outer != null ? _outer.GetValue(values) : values;
            return _leaf.GetValue(holder);
        }

        /// <summary>Writes a value (boxed; converted to the field type).</summary>
        public void SetValue(WorldSettingsValues values, object value)
        {
            object converted = Convert(value);
            if (_outer == null)
            {
                _leaf.SetValue(values, converted);
                return;
            }

            object holder = _outer.GetValue(values); // boxed struct copy
            _leaf.SetValue(holder, converted);
            _outer.SetValue(values, holder);
        }

        /// <summary>Copies this field from one set of values to another.</summary>
        public void Copy(WorldSettingsValues from, WorldSettingsValues to) => SetValue(to, GetValue(from));

        /// <summary>True if both sets hold the same value.</summary>
        public bool AreEqual(WorldSettingsValues a, WorldSettingsValues b) => Equals(GetValue(a), GetValue(b));

        /// <summary>The value as invariant text.</summary>
        public string Format(WorldSettingsValues values) => System.Convert.ToString(GetValue(values), CultureInfo.InvariantCulture);

        /// <summary>Parses invariant text into the field; false if it does not parse.</summary>
        public bool TryParse(WorldSettingsValues values, string text)
        {
            try
            {
                Type t = ValueType;
                object v = t.IsEnum ? Enum.Parse(t, text) : System.Convert.ChangeType(text, t, CultureInfo.InvariantCulture);
                SetValue(values, v);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private object Convert(object value)
        {
            Type t = ValueType;
            if (value != null && value.GetType() == t)
            {
                return value;
            }

            if (t.IsEnum)
            {
                return Enum.ToObject(t, value);
            }

            return System.Convert.ChangeType(value, t, CultureInfo.InvariantCulture);
        }

        private static string SplitWords(string name)
        {
            var sb = new StringBuilder(name.Length + 8);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (i > 0 && char.IsUpper(c) && !char.IsUpper(name[i - 1]))
                {
                    sb.Append(' ');
                }

                sb.Append(i > 0 && char.IsUpper(c) && !char.IsUpper(name[i - 1]) ? char.ToLowerInvariant(c) : c);
            }

            return sb.ToString();
        }
    }

    /// <summary>
    /// The table of runtime-adjustable settings (RT-40), built once by reflection over <see cref="WorldSettingsValues"/>.
    /// The inspector, the Project Settings page, quality presets and the settings panel iterate it, so new settings need
    /// no extra plumbing.
    /// </summary>
    /// <remarks>
    /// Reading or writing through the table boxes values; it is meant for menus, presets and tools, not per-frame code.
    /// Applying settings to a loaded world does not use it and allocates nothing.
    /// </remarks>
    public sealed class SettingsTable
    {
        private readonly SettingField[] _fields;

        private SettingsTable(SettingField[] fields) => _fields = fields;

        /// <summary>The table of <see cref="WorldSettingsValues"/> (built on first use, then shared and read-only).</summary>
        public static SettingsTable Default { get; } = Build();

        /// <summary>Number of settings.</summary>
        public int Count => _fields.Length;

        /// <summary>A setting by index, in declaration order.</summary>
        public SettingField this[int index] => _fields[index];

        /// <summary>A setting by <see cref="SettingField.Path"/>, or null.</summary>
        public SettingField Find(string path)
        {
            for (int i = 0; i < _fields.Length; i++)
            {
                if (string.Equals(_fields[i].Path, path, StringComparison.Ordinal))
                {
                    return _fields[i];
                }
            }

            return null;
        }

        private static SettingsTable Build()
        {
            var list = new List<SettingField>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            foreach (FieldInfo field in typeof(WorldSettingsValues).GetFields(flags))
            {
                var attribute = field.GetCustomAttribute<RuntimeAdjustableAttribute>();
                if (IsLeaf(field.FieldType))
                {
                    if (attribute != null)
                    {
                        list.Add(new SettingField(null, field, attribute));
                    }

                    continue;
                }

                if (!field.FieldType.IsValueType)
                {
                    continue;
                }

                foreach (FieldInfo leaf in field.FieldType.GetFields(flags))
                {
                    var leafAttribute = leaf.GetCustomAttribute<RuntimeAdjustableAttribute>();
                    if (leafAttribute != null && IsLeaf(leaf.FieldType))
                    {
                        if (string.IsNullOrEmpty(leafAttribute.Group) && attribute != null && !string.IsNullOrEmpty(attribute.Group))
                        {
                            leafAttribute = new RuntimeAdjustableAttribute { Label = leafAttribute.Label, Group = attribute.Group };
                        }

                        list.Add(new SettingField(field, leaf, leafAttribute));
                    }
                }
            }

            return new SettingsTable(list.ToArray());
        }

        private static bool IsLeaf(Type t) => t == typeof(float) || t == typeof(int) || t == typeof(bool) || t.IsEnum;
    }
}
