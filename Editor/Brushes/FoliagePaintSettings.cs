using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Foliage;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Brushes
{
    /// <summary>What the foliage Modify tool changes (FO-11).</summary>
    public enum FoliageModifyMode : byte
    {
        /// <summary>Grow instances (Ctrl held: shrink).</summary>
        Scale = 0,

        /// <summary>Turn instances about their up axis (Ctrl held: the other way).</summary>
        Rotate = 1,
    }

    /// <summary>
    /// Palette state of one foliage type (FO-04): whether the tools may touch it, whether it is selected, and the
    /// per-type brush overrides. Keyed by the type's GUID.
    /// </summary>
    [Serializable]
    public sealed class FoliagePaletteEntry
    {
        /// <summary><see cref="FoliageType.Guid"/> of the type.</summary>
        public string TypeGuid;

        /// <summary>False locks the type: no tool paints, erases or edits it.</summary>
        public bool Enabled = true;

        /// <summary>Selected in the palette: the tools work on the selected types.</summary>
        public bool Selected;

        /// <summary>Use <see cref="Density"/> instead of the type's density.</summary>
        public bool OverrideDensity;

        /// <summary>Density override in instances per square metre.</summary>
        [Min(0f)] public float Density = 1f;

        /// <summary>Use <see cref="AlignToSurface"/> instead of the type's alignment.</summary>
        public bool OverrideAlign;

        /// <summary>Alignment override, 0 (upright) to 1 (along the surface normal).</summary>
        [Range(0f, 1f)] public float AlignToSurface = 1f;

        /// <summary>Use <see cref="ScaleRange"/> instead of the type's scale range.</summary>
        public bool OverrideScale;

        /// <summary>Scale range override.</summary>
        public Vector2 ScaleRange = new Vector2(0.8f, 1.2f);

        /// <summary>The density painting uses for <paramref name="type"/>.</summary>
        public float EffectiveDensity(FoliageType type) => OverrideDensity ? Density : type.Density;
    }

    /// <summary>Settings of the foliage tools (T-25), saved with the brush session.</summary>
    [Serializable]
    public sealed class FoliagePaintSettings
    {
        [SerializeField] private List<FoliagePaletteEntry> _entries = new List<FoliagePaletteEntry>();
        [SerializeField] private string _search = string.Empty;
        [SerializeField] private bool _eraseSelectedOnly = true;
        [SerializeField] private string _replaceTarget;
        [SerializeField] private FoliageModifyMode _modifyMode = FoliageModifyMode.Scale;
        [SerializeField] private bool _snapToSurface = true;
        [SerializeField] private bool _rotateHandle;
        [SerializeField] private bool _updateOnSculpt = true;

        /// <summary>Palette search text.</summary>
        public string Search { get => _search ?? string.Empty; set => _search = value ?? string.Empty; }

        /// <summary>Erase only the selected types (true) or all enabled types (false).</summary>
        public bool EraseSelectedOnly { get => _eraseSelectedOnly; set => _eraseSelectedOnly = value; }

        /// <summary>GUID of the type Replace turns instances into.</summary>
        public string ReplaceTarget { get => _replaceTarget; set => _replaceTarget = value; }

        /// <summary>What Modify changes.</summary>
        public FoliageModifyMode ModifyMode { get => _modifyMode; set => _modifyMode = value; }

        /// <summary>Select/Move puts moved instances back onto the surface.</summary>
        public bool SnapToSurface { get => _snapToSurface; set => _snapToSurface = value; }

        /// <summary>Select/Move shows the rotation handle instead of the position handle.</summary>
        public bool RotateHandle { get => _rotateHandle; set => _rotateHandle = value; }

        /// <summary>
        /// Session switch for terrain following (T-26, FO-13): foliage moves with sculpt strokes. Off leaves foliage where
        /// it is for the rest of the session (each type can also opt out with <see cref="FoliageType.FollowTerrain"/>).
        /// </summary>
        public bool UpdateOnSculpt { get => _updateOnSculpt; set => _updateOnSculpt = value; }

        /// <summary>All entries.</summary>
        public IReadOnlyList<FoliagePaletteEntry> Entries => _entries ??= new List<FoliagePaletteEntry>();

        /// <summary>The entry of a type, created (enabled, not selected) if missing.</summary>
        public FoliagePaletteEntry EntryOf(FoliageType type)
        {
            string guid = type.Guid;
            _entries ??= new List<FoliagePaletteEntry>();
            foreach (FoliagePaletteEntry e in _entries)
            {
                if (e.TypeGuid == guid)
                {
                    return e;
                }
            }

            var entry = new FoliagePaletteEntry { TypeGuid = guid, Density = type.Density, AlignToSurface = type.Variation.AlignToNormal, ScaleRange = type.Variation.ScaleRange };
            _entries.Add(entry);
            return entry;
        }

        /// <summary>True if the tools work on <paramref name="type"/>: selected and enabled.</summary>
        public bool IsActive(FoliageType type)
        {
            if (type == null)
            {
                return false;
            }

            FoliagePaletteEntry e = EntryOf(type);
            return e.Enabled && e.Selected;
        }

        /// <summary>Selects only <paramref name="type"/> (or adds it to the selection when <paramref name="additive"/>).</summary>
        public void Select(FoliageType type, IReadOnlyList<FoliageType> all, bool additive)
        {
            if (!additive)
            {
                foreach (FoliageType t in all)
                {
                    if (t != null)
                    {
                        EntryOf(t).Selected = false;
                    }
                }
            }

            FoliagePaletteEntry e = EntryOf(type);
            e.Selected = !additive || !e.Selected;
        }
    }
}
