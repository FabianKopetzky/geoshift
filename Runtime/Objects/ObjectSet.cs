using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Objects
{
    /// <summary>One prefab of an <see cref="ObjectSet"/> and its weight.</summary>
    [Serializable]
    public sealed class ObjectSetEntry
    {
        /// <summary>The prefab to place.</summary>
        public GameObject Prefab;

        /// <summary>Relative weight: an entry with weight 2 is placed twice as often as one with weight 1.</summary>
        [Min(0f)] public float Weight = 1f;
    }

    /// <summary>
    /// A weighted group of prefabs for the object placement tool (T-31, PO-04, decision T31-0), for example
    /// <i>Boulders</i>: three rock prefabs with their weights and the random rotation and scale to place them with.
    /// </summary>
    [CreateAssetMenu(menuName = "Low Poly Worldbuilder/Object Set", fileName = "NewObjectSet", order = 22)]
    public sealed class ObjectSet : ScriptableObject
    {
        /// <summary>The prefabs and their weights.</summary>
        public List<ObjectSetEntry> Entries = new List<ObjectSetEntry>();

        /// <summary>Random rotation, scale, alignment and sink depth of placed objects (the same controls as foliage).</summary>
        public TransformVariation Variation = TransformVariation.Default;

        /// <summary>Sum of the weights of entries with a prefab.</summary>
        public float TotalWeight
        {
            get
            {
                float total = 0f;
                foreach (ObjectSetEntry e in Entries)
                {
                    total += e != null && e.Prefab != null ? math.max(0f, e.Weight) : 0f;
                }

                return total;
            }
        }

        /// <summary>Adds a prefab with a weight.</summary>
        public void Add(GameObject prefab, float weight = 1f) => Entries.Add(new ObjectSetEntry { Prefab = prefab, Weight = weight });

        /// <summary>Picks a prefab by weight for <paramref name="u"/> in [0, 1); null if the set is empty.</summary>
        public GameObject Pick(float u)
        {
            float target = u * TotalWeight;
            GameObject last = null;
            foreach (ObjectSetEntry e in Entries)
            {
                if (e == null || e.Prefab == null || e.Weight <= 0f)
                {
                    continue;
                }

                last = e.Prefab;
                target -= e.Weight;
                if (target < 0f)
                {
                    return e.Prefab;
                }
            }

            return last;
        }
    }
}
