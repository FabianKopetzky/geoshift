using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Wind;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>Collider a foliage type creates near interest sources (FO-12, runtime colliders from T-29).</summary>
    public enum FoliageCollisionMode
    {
        /// <summary>No collider (grass and small plants).</summary>
        None = 0,

        /// <summary>A capsule around the trunk.</summary>
        Capsule = 1,

        /// <summary>A box around the bounds.</summary>
        Box = 2,

        /// <summary>The prefab's own colliders.</summary>
        Mesh = 3,
    }

    /// <summary>One weighted prefab of a foliage type, with optional overrides (FO-03).</summary>
    [Serializable]
    public sealed class FoliageVariant
    {
        /// <summary>The prefab the meshes come from.</summary>
        public GameObject Prefab;

        /// <summary>Relative chance of this variant.</summary>
        [Min(0f)] public float Weight = 1f;

        /// <summary>True to use <see cref="ScaleRange"/> instead of the type's scale range.</summary>
        public bool OverrideScale;

        /// <summary>Uniform scale range of this variant (when <see cref="OverrideScale"/> is on).</summary>
        public Vector2 ScaleRange = new Vector2(1f, 1f);

        /// <summary>True to use <see cref="MaxTilt"/> and <see cref="RandomYaw"/> instead of the type's.</summary>
        public bool OverrideRotation;

        /// <summary>Maximum tilt in degrees (when <see cref="OverrideRotation"/> is on).</summary>
        [Range(0f, 90f)] public float MaxTilt;

        /// <summary>Random yaw (when <see cref="OverrideRotation"/> is on).</summary>
        public bool RandomYaw = true;

        /// <summary>True to use <see cref="Tint"/> instead of the type's tint.</summary>
        public bool OverrideTint;

        /// <summary>Tint of this variant (when <see cref="OverrideTint"/> is on).</summary>
        public Color Tint = Color.white;

        /// <summary>Meshes, materials and LODs extracted from <see cref="Prefab"/> (refreshed by <see cref="FoliageType.RefreshMeshes"/>).</summary>
        public FoliageMeshSet Meshes = new FoliageMeshSet();
    }

    /// <summary>
    /// A foliage type (FO-01, FO-02): one or more weighted prefab variants plus every placement and rendering setting.
    /// Create one from a prefab with <i>Assets &gt; Create &gt; Low Poly Worldbuilder &gt; Foliage Type from Prefab</i>.
    /// Instances refer to a type through the world's type table, keyed by <see cref="Guid"/>.
    /// </summary>
    [CreateAssetMenu(menuName = "Low Poly Worldbuilder/Foliage Type", fileName = "NewFoliageType", order = 20)]
    public sealed class FoliageType : ScriptableObject
    {
        [SerializeField, HideInInspector] private string _guid = "";

        /// <summary>Weighted prefab variants (at most <see cref="FoliageInstance.MaxVariants"/>).</summary>
        public List<FoliageVariant> Variants = new List<FoliageVariant>();

                /// <summary>Target density in instances per square metre.</summary>
        [Header("Density"), Min(0f)] public float Density = 1f;

        /// <summary>Minimum distance between instances of this type, in metres.</summary>
        [Min(0f)] public float MinSpacing = 0.5f;

                /// <summary>Scale, yaw, tilt, surface alignment, jitter and vertical offset.</summary>
        [Header("Transform")] public TransformVariation Variation = TransformVariation.Default;

                /// <summary>Allowed surface slope in degrees (min, max).</summary>
        [Header("Placement filters")] public Vector2 SlopeRange = new Vector2(0f, 45f);

        /// <summary>Allowed altitude in metres (min, max).</summary>
        public Vector2 AltitudeRange = new Vector2(-10000f, 10000f);

        /// <summary>Palette materials the type may grow on (bit i = palette entry i); all bits set allows every material.</summary>
        public uint AllowedMaterials = uint.MaxValue;

                /// <summary>Shadow casting mode.</summary>
        [Header("Rendering")] public ShadowCastingMode CastShadows = ShadowCastingMode.On;

        /// <summary>True to receive shadows.</summary>
        public bool ReceiveShadows = true;

        /// <summary>Render layer.</summary>
        [LayerField] public int Layer;

        /// <summary>Distance in metres beyond which instances are not drawn.</summary>
        [Min(1f)] public float DrawDistance = 200f;

        /// <summary>Distances in metres at which LOD1, LOD2, … take over; empty uses the prefab's LODGroup heights.</summary>
        public List<float> LodDistances = new List<float>();

        /// <summary>True to cross-fade between LODs.</summary>
        public bool CrossFade = true;

        /// <summary>Random tint per instance: a colour between white and this one.</summary>
        public Color TintColor = Color.white;

        /// <summary>How far toward <see cref="TintColor"/> instances may be tinted (0 = none).</summary>
        [Range(0f, 1f)] public float TintVariation;

        /// <summary>
        /// Ground colour blending (FO-35, T-28): how strongly the base of each instance takes the palette colour of the
        /// ground it stands on (0 = off). Repainting the ground re-tints the plants after the stroke.
        /// </summary>
        [Header("Ground colour"), Range(0f, 1f)] public float GroundBlend;

        /// <summary>Share of the mesh height (from the pivot up) over which the ground colour fades out.</summary>
        [Range(0.05f, 1f)] public float GroundBlendHeight = 0.5f;

        /// <summary>
        /// Wind mode (WI-03, T-27): how the foliage shader animates the type. None never moves; Custom draws the prefab's own
        /// material unchanged (its shader adds wind with the LPW Wind subgraph and must support DOTS instancing).
        /// </summary>
        [Header("Wind")] public WindMode WindMode = WindMode.Grass;

        /// <summary>
        /// Where the wind mask comes from (WI-04): height above the pivot (default, works for every mesh) or painted vertex
        /// colours (R = flexibility, G = phase).
        /// </summary>
        public WindMaskSource WindMask = WindMaskSource.HeightAbovePivot;

        /// <summary>Scales how far the type moves in the wind (1 = as the wind mode defines).</summary>
        [Range(0f, 2f)] public float WindResponse = 1f;

        /// <summary>
        /// Terrain following (FO-13, T-26): after a sculpt stroke, instances of this type are moved back onto the changed
        /// surface, or removed when no surface is near. Off keeps them where they are.
        /// </summary>
        [Header("Terrain following")] public bool FollowTerrain = true;

        /// <summary>How far an instance is moved along its attachment direction to find the surface again (metres).</summary>
        [Min(0f)] public float SnapDistance = 2f;

        /// <summary>
        /// If the attachment direction finds no surface within <see cref="SnapDistance"/>: how far around the instance the
        /// nearest suitable surface is searched (metres) before the instance is removed.
        /// </summary>
        [Min(0f)] public float SearchRadius = 4f;

        /// <summary>
        /// Collision mode (FO-12): pooled collider proxies near interest sources at runtime (T-29). Capsule and Box use the
        /// prefab's own capsule or box collider if it has one, otherwise a trunk capsule or a box around the bounds. Types
        /// with Grass wind never collide.
        /// </summary>
        [Header("Collision")] public FoliageCollisionMode Collision = FoliageCollisionMode.None;

        /// <summary>Incremented whenever the asset is edited in the editor or its meshes are re-extracted (views rebuild on change).</summary>
        public int Revision { get; private set; }

        /// <summary>Stable identifier used by tile files and the world's type table.</summary>
        public string Guid
        {
            get
            {
                EnsureGuid();
                return _guid;
            }
        }

        /// <summary>Re-extracts the meshes of every variant from its prefab.</summary>
        public void RefreshMeshes()
        {
            foreach (FoliageVariant v in Variants)
            {
                if (v != null)
                {
                    v.Meshes = FoliageMeshExtractor.Extract(v.Prefab);
                }
            }

            Revision++;
        }

        /// <summary>Adds a variant for a prefab and extracts its meshes.</summary>
        public FoliageVariant AddVariant(GameObject prefab, float weight = 1f)
        {
            if (Variants.Count >= FoliageInstance.MaxVariants)
            {
                throw new InvalidOperationException($"A foliage type holds at most {FoliageInstance.MaxVariants} variants.");
            }

            var v = new FoliageVariant { Prefab = prefab, Weight = weight, Meshes = FoliageMeshExtractor.Extract(prefab) };
            Variants.Add(v);
            Revision++;
            return v;
        }

        /// <summary>Picks a variant index by weight for <paramref name="u"/> in [0, 1); -1 if there is none.</summary>
        public int PickVariant(float u)
        {
            int count = Math.Min(Variants.Count, FoliageInstance.MaxVariants);
            float total = 0f;
            for (int i = 0; i < count; i++)
            {
                total += Variants[i] != null ? math.max(0f, Variants[i].Weight) : 0f;
            }

            if (total <= 0f)
            {
                return count > 0 ? 0 : -1;
            }

            float target = u * total;
            int last = -1;
            for (int i = 0; i < count; i++)
            {
                float w = Variants[i] != null ? math.max(0f, Variants[i].Weight) : 0f;
                if (w <= 0f)
                {
                    continue;
                }

                last = i;
                if (target < w)
                {
                    return i;
                }

                target -= w;
            }

            return last;
        }

        /// <summary>The transform variation of a variant, with its overrides applied.</summary>
        public TransformVariation VariationFor(int variant)
        {
            TransformVariation v = Variation;
            if ((uint)variant < (uint)Variants.Count && Variants[variant] != null)
            {
                FoliageVariant fv = Variants[variant];
                if (fv.OverrideScale)
                {
                    v.ScaleRange = fv.ScaleRange;
                }

                if (fv.OverrideRotation)
                {
                    v.MaxTilt = fv.MaxTilt;
                    v.RandomYaw = fv.RandomYaw;
                }
            }

            return v;
        }

        private void EnsureGuid()
        {
            if (string.IsNullOrEmpty(_guid))
            {
                _guid = System.Guid.NewGuid().ToString("N");
#if UNITY_EDITOR
                UnityEditor.EditorUtility.SetDirty(this);
#endif
            }
        }

        private void OnEnable() => EnsureGuid();

#if UNITY_EDITOR
        private void OnValidate()
        {
            // Keep the extracted meshes in step with the prefabs while editing the asset.
            foreach (FoliageVariant v in Variants)
            {
                if (v != null)
                {
                    v.Meshes = FoliageMeshExtractor.Extract(v.Prefab);
                }
            }

            Revision++;
        }
#endif
    }
}
