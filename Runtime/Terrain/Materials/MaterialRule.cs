using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using UnityEngine;

namespace LowPolyWorldbuilder.Terrain.Materials
{
    /// <summary>
    /// One material rule (T-40, MP-13): paints a palette material where the surface matches its conditions on slope,
    /// altitude, curvature, enclosure (caves), a noise mask and a world-position mask. Rules are combined in a
    /// <see cref="MaterialRuleSet"/>.
    /// </summary>
    [CreateAssetMenu(menuName = "Geoshift/Material Rule", fileName = "MaterialRule", order = 30)]
    public sealed class MaterialRule : ScriptableObject
    {
        /// <summary>Rule settings as the paint job reads them.</summary>
        public MaterialRuleData Data = MaterialRuleData.Everywhere(0);

        /// <summary>The rule's runtime data.</summary>
        public MaterialRuleData ToData() => Data;
    }

    /// <summary>One entry of a <see cref="MaterialRuleSet"/>: a rule asset or inline settings, switchable.</summary>
    [Serializable]
    public sealed class MaterialRuleEntry
    {
        /// <summary>Display name.</summary>
        public string Name = "Rule";

        /// <summary>False skips the entry.</summary>
        public bool Enabled = true;

        /// <summary>Shared rule asset; when set it overrides <see cref="Inline"/>.</summary>
        public MaterialRule Asset;

        /// <summary>Settings used when no asset is assigned.</summary>
        public MaterialRuleData Inline = MaterialRuleData.Everywhere(0);

        /// <summary>The effective rule data.</summary>
        public MaterialRuleData Data => Asset != null ? Asset.ToData() : Inline;
    }
}
