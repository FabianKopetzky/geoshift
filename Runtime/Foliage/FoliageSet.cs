using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>One type of a <see cref="FoliageSet"/> with its share.</summary>
    [Serializable]
    public sealed class FoliageSetEntry
    {
        /// <summary>The type.</summary>
        public FoliageType Type;

        /// <summary>Relative share of the type in the mix.</summary>
        [Min(0f)] public float Ratio = 1f;
    }

    /// <summary>
    /// A group of foliage types with ratios (FO-03), for example <i>Forest Floor</i>: grass, ferns, flowers and
    /// mushrooms, so one stroke paints a natural mix.
    /// </summary>
    [CreateAssetMenu(menuName = "Low Poly Worldbuilder/Foliage Set", fileName = "NewFoliageSet", order = 21)]
    public sealed class FoliageSet : ScriptableObject
    {
        /// <summary>The types and their ratios.</summary>
        public List<FoliageSetEntry> Entries = new List<FoliageSetEntry>();

        /// <summary>Sum of the ratios of entries with a type.</summary>
        public float TotalRatio
        {
            get
            {
                float total = 0f;
                foreach (FoliageSetEntry e in Entries)
                {
                    total += e != null && e.Type != null ? math.max(0f, e.Ratio) : 0f;
                }

                return total;
            }
        }

        /// <summary>Adds a type with a ratio.</summary>
        public void Add(FoliageType type, float ratio)
        {
            Entries.Add(new FoliageSetEntry { Type = type, Ratio = ratio });
        }

        /// <summary>Share of a type in the mix (0 to 1).</summary>
        public float ShareOf(FoliageType type)
        {
            float total = TotalRatio;
            float share = 0f;
            foreach (FoliageSetEntry e in Entries)
            {
                if (e != null && e.Type == type)
                {
                    share += math.max(0f, e.Ratio);
                }
            }

            return total > 0f ? share / total : 0f;
        }

        /// <summary>Picks a type by ratio for <paramref name="u"/> in [0, 1); null if the set is empty.</summary>
        public FoliageType Pick(float u)
        {
            float target = u * TotalRatio;
            FoliageType last = null;
            foreach (FoliageSetEntry e in Entries)
            {
                if (e == null || e.Type == null || e.Ratio <= 0f)
                {
                    continue;
                }

                last = e.Type;
                if (target < e.Ratio)
                {
                    return e.Type;
                }

                target -= e.Ratio;
            }

            return last;
        }
    }
}
