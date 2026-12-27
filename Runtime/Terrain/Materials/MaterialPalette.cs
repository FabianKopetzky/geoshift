using System;
using System.Collections.Generic;
using UnityEngine;

namespace LowPolyWorldbuilder.Terrain.Materials
{
    /// <summary>Kind of a palette entry (MP-01).</summary>
    public enum PaletteEntryType
    {
        /// <summary>A plain colour; no texture lookups.</summary>
        Solid = 0,

        /// <summary>Triplanar textures (albedo, optional normal and mask map) multiplied by the tint.</summary>
        Textured = 1,
    }

    /// <summary>Edge length of the palette's texture array slices; every texture is resampled to it.</summary>
    public enum PaletteTextureSize
    {
        /// <summary>256 × 256.</summary>
        Size256 = 256,

        /// <summary>512 × 512 (default).</summary>
        Size512 = 512,

        /// <summary>1024 × 1024.</summary>
        Size1024 = 1024,
    }

    /// <summary>
    /// Appearance of a palette entry on one kind of surface (all surfaces, or the top-facing ones when the entry uses
    /// separate top settings, MP-02).
    /// </summary>
    [Serializable]
    public sealed class PaletteSurface
    {
        /// <summary>Colour of a solid entry, or the multiplier of a textured one.</summary>
        public Color Tint = Color.white;

        /// <summary>Albedo texture (textured entries). Any size and format; resampled to the palette's texture size.</summary>
        public Texture2D Albedo;

        /// <summary>Optional normal map (tangent space; normal-map imports and plain RGB both work).</summary>
        public Texture2D Normal;

        /// <summary>Optional mask map in URP layout: R metallic, G occlusion, A smoothness.</summary>
        public Texture2D Mask;

        /// <summary>World metres covered by one texture repeat.</summary>
        [Min(0.01f)] public float Scale = 4f;

        /// <summary>Triplanar blend sharpness: higher values give narrower transitions between the three projections.</summary>
        [Range(1f, 16f)] public float Sharpness = 4f;

        /// <summary>Normal map strength.</summary>
        [Range(0f, 2f)] public float NormalStrength = 1f;

        /// <summary>A copy of this surface.</summary>
        public PaletteSurface Clone() => (PaletteSurface)MemberwiseClone();
    }

    /// <summary>One material of a <see cref="MaterialPalette"/> (MP-01, MP-02).</summary>
    [Serializable]
    public sealed class PaletteEntry
    {
        /// <summary>Display name.</summary>
        public string Name = "Material";

        /// <summary>Solid colour or textured.</summary>
        public PaletteEntryType Type = PaletteEntryType.Solid;

        /// <summary>Surface type tag for the surface lookup (TC-32) and gameplay code, for example "Grass" or "Rock".</summary>
        public string SurfaceTag = "";

        /// <summary>Appearance on all surfaces (on side-facing surfaces when <see cref="UseTopSurface"/> is set).</summary>
        public PaletteSurface Side = new PaletteSurface();

        /// <summary>Use <see cref="Top"/> on top-facing surfaces (MP-02).</summary>
        public bool UseTopSurface;

        /// <summary>Appearance on top-facing surfaces, used when <see cref="UseTopSurface"/> is set.</summary>
        public PaletteSurface Top = new PaletteSurface();

        /// <summary>Slope angle in degrees from horizontal where top turns into side.</summary>
        [Range(0f, 90f)] public float TopBlendAngle = 40f;

        /// <summary>Width of the top/side transition in degrees.</summary>
        [Range(0f, 45f)] public float TopBlendSoftness = 8f;

        /// <summary>True if the shader samples textures for this entry.</summary>
        public bool IsTextured => Type == PaletteEntryType.Textured;

        /// <summary>A solid entry with a colour.</summary>
        public static PaletteEntry CreateSolid(string name, Color color, string tag = "")
        {
            return new PaletteEntry { Name = name, Type = PaletteEntryType.Solid, SurfaceTag = tag, Side = new PaletteSurface { Tint = color } };
        }

        /// <summary>A deep copy of this entry.</summary>
        public PaletteEntry Clone()
        {
            var copy = (PaletteEntry)MemberwiseClone();
            copy.Side = Side.Clone();
            copy.Top = Top.Clone();
            return copy;
        }
    }

    /// <summary>
    /// Material palette asset (MP-01): up to <see cref="MaxEntries"/> materials, addressed by index from the voxel
    /// material bytes. Bound to the terrain shader by <see cref="PaletteBinder"/>; changes show immediately.
    /// </summary>
    /// <remarks>
    /// Indices are stable: tools and saved worlds refer to entries by position. A new asset has one entry. The built-in
    /// palette of worlds without one (<see cref="CreateDefault"/>) keeps the indices the earlier tickets use (0 default,
    /// 1 grass, 2 rock, 3 cave rock, 4 sand, 5 snow, 6 dirt, 7 moss).
    /// </remarks>
    [CreateAssetMenu(menuName = "Geoshift/Material Palette", fileName = "NewMaterialPalette", order = 1)]
    public sealed class MaterialPalette : ScriptableObject
    {
        /// <summary>Largest number of entries (material indices 0 to 31).</summary>
        public const int MaxEntries = 32;

        [SerializeField] private PaletteTextureSize _textureSize = PaletteTextureSize.Size512;
        [SerializeField] private List<PaletteEntry> _entries = new List<PaletteEntry>();
        [SerializeField, Range(0f, 1f), Tooltip("Breaks material borders up with world-space noise and sharpens them (0: plain linear blend).")]
        private float _blendNoise = 0.4f;
        [SerializeField, Min(0.1f), Tooltip("Size in metres of the noise that shapes material borders.")]
        private float _blendNoiseScale = 1.5f;

        [NonSerialized] private int _version;

        /// <summary>Slice size of the texture arrays.</summary>
        public PaletteTextureSize TextureSize
        {
            get => _textureSize;
            set
            {
                _textureSize = value;
                MarkChanged();
            }
        }

        /// <summary>
        /// Strength of the noise and sharpening at material borders in the Blended mode (T-42 follow-up): 0 is the plain
        /// linear blend, higher values give irregular, more natural borders with a narrower mixed band.
        /// </summary>
        public float BlendNoise
        {
            get => _blendNoise;
            set
            {
                _blendNoise = Mathf.Clamp01(value);
                MarkChanged();
            }
        }

        /// <summary>Size in metres of the border noise.</summary>
        public float BlendNoiseScale
        {
            get => _blendNoiseScale;
            set
            {
                _blendNoiseScale = Mathf.Max(0.1f, value);
                MarkChanged();
            }
        }

        /// <summary>Number of entries.</summary>
        public int Count => _entries.Count;

        /// <summary>The entries in index order. Call <see cref="MarkChanged"/> after editing one from code.</summary>
        public IReadOnlyList<PaletteEntry> Entries => _entries;

        /// <summary>Entry at a material index.</summary>
        public PaletteEntry this[int index] => _entries[index];

        /// <summary>Increases on every change; <see cref="PaletteBinder"/> rebuilds when it differs from what it bound.</summary>
        public int Version => _version;

        /// <summary>Tells binders that entries changed (the inspector does this through <c>OnValidate</c>).</summary>
        public void MarkChanged() => _version++;

        /// <summary>Appends an entry. Returns its index.</summary>
        public int Add(PaletteEntry entry)
        {
            if (entry == null)
            {
                throw new ArgumentNullException(nameof(entry));
            }

            if (_entries.Count >= MaxEntries)
            {
                throw new InvalidOperationException("A palette holds at most " + MaxEntries + " entries.");
            }

            _entries.Add(entry);
            MarkChanged();
            return _entries.Count - 1;
        }

        /// <summary>Removes the last entry (removing from the middle would shift the indices worlds refer to).</summary>
        public void RemoveLast()
        {
            if (_entries.Count > 0)
            {
                _entries.RemoveAt(_entries.Count - 1);
                MarkChanged();
            }
        }

        /// <summary>Index of the first entry with this name, or -1.</summary>
        public int IndexOf(string entryName)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i] != null && _entries[i].Name == entryName)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>The surface type tag of a material index, or an empty string.</summary>
        public string SurfaceTagOf(int index) => index >= 0 && index < _entries.Count && _entries[index] != null ? _entries[index].SurfaceTag ?? "" : "";

        /// <summary>Problems that keep the palette from showing as authored (empty when valid).</summary>
        public List<string> Validate()
        {
            var issues = new List<string>();
            if (_entries.Count > MaxEntries)
            {
                issues.Add($"The palette has {_entries.Count} entries; only the first {MaxEntries} are used.");
            }

            for (int i = 0; i < _entries.Count; i++)
            {
                PaletteEntry e = _entries[i];
                if (e == null)
                {
                    issues.Add($"Entry {i} is empty.");
                    continue;
                }

                if (e.IsTextured && e.Side.Albedo == null)
                {
                    issues.Add($"Entry {i} ({e.Name}) is textured but has no albedo texture; it shows as its tint colour.");
                }

                if (e.IsTextured && e.UseTopSurface && e.Top.Albedo == null)
                {
                    issues.Add($"Entry {i} ({e.Name}) uses a top surface without an albedo texture; the top shows as its tint colour.");
                }
            }

            return issues;
        }

        /// <summary>Replaces all entries with a single plain one, as in a new asset.</summary>
        public void ResetToDefaults()
        {
            _entries.Clear();
            _entries.Add(PaletteEntry.CreateSolid("Default", new Color32(150, 150, 150, 255), "Default"));
            MarkChanged();
        }

        /// <summary>
        /// The built-in palette of worlds without a palette asset, with the entries of <see cref="FillDefaults"/> (hidden, not
        /// saved; the caller destroys it).
        /// </summary>
        public static MaterialPalette CreateDefault()
        {
            var palette = CreateInstance<MaterialPalette>();
            palette.name = "LPW Default Palette";
            palette.hideFlags = HideFlags.DontSave;
            palette._entries.Clear();
            FillDefaults(palette._entries);
            palette.MarkChanged();
            return palette;
        }

        /// <summary>
        /// The built-in entries: 0 default grey, 1 grass, 2 rock, 3 cave rock, 4 sand, 5 snow, 6 dirt, 7 moss (the
        /// indices the sculpt tools and samples rely on).
        /// </summary>
        public static void FillDefaults(List<PaletteEntry> entries)
        {
            entries.Add(PaletteEntry.CreateSolid("Default", new Color32(150, 150, 150, 255), "Default"));
            entries.Add(PaletteEntry.CreateSolid("Grass", new Color32(112, 160, 72, 255), "Grass"));
            entries.Add(PaletteEntry.CreateSolid("Rock", new Color32(128, 118, 106, 255), "Rock"));
            entries.Add(PaletteEntry.CreateSolid("Cave Rock", new Color32(82, 74, 70, 255), "Rock"));
            entries.Add(PaletteEntry.CreateSolid("Sand", new Color32(214, 196, 140, 255), "Sand"));
            entries.Add(PaletteEntry.CreateSolid("Snow", new Color32(238, 242, 246, 255), "Snow"));
            entries.Add(PaletteEntry.CreateSolid("Dirt", new Color32(122, 92, 62, 255), "Dirt"));
            entries.Add(PaletteEntry.CreateSolid("Moss", new Color32(76, 120, 60, 255), "Grass"));
        }

        private void Reset() => ResetToDefaults();

        private void OnValidate()
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                _entries[i] ??= new PaletteEntry();
                _entries[i].Side ??= new PaletteSurface();
                _entries[i].Top ??= new PaletteSurface();
            }

            MarkChanged();
        }
    }
}
