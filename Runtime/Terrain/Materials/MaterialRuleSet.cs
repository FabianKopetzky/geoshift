using System.Collections.Generic;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using UnityEngine;

namespace LowPolyWorldbuilder.Terrain.Materials
{
    /// <summary>
    /// Ordered list of material rules (T-40, MP-13). Applied top to bottom: each rule blends its material over the result
    /// of the rules above it, like layers.
    /// </summary>
    [CreateAssetMenu(menuName = "Geoshift/Material Rule Set", fileName = "MaterialRuleSet", order = 31)]
    public sealed class MaterialRuleSet : ScriptableObject
    {
        /// <summary>The rules in order.</summary>
        public List<MaterialRuleEntry> Rules = new List<MaterialRuleEntry>();

        /// <summary>Length of the enclosure rays in metres.</summary>
        [Min(1f)] public float EnclosureDistance = 40f;

        /// <summary>Enclosure rays per voxel.</summary>
        [Range(4, RulePaintRunner.MaxEnclosureRays)] public int EnclosureRays = 16;

        /// <summary>The enabled rules as runtime data, in order.</summary>
        public MaterialRuleData[] ToData()
        {
            var list = new List<MaterialRuleData>(Rules.Count);
            foreach (MaterialRuleEntry entry in Rules)
            {
                if (entry != null && entry.Enabled)
                {
                    list.Add(entry.Data);
                }
            }

            return list.ToArray();
        }

        /// <summary>Paint settings of the set.</summary>
        public RulePaintSettings Settings
        {
            get
            {
                RulePaintSettings s = RulePaintSettings.Default;
                s.EnclosureDistance = EnclosureDistance;
                s.EnclosureRays = EnclosureRays;
                return s;
            }
        }

        /// <summary>Replaces all rules with a single one that paints material 0 everywhere, as in a new asset.</summary>
        public void ResetToDefaults()
        {
            Rules.Clear();
            Rules.Add(new MaterialRuleEntry());
        }

        private void Reset() => ResetToDefaults();

        /// <summary>
        /// Fills the set with a mountain preset: grass on gentle slopes, rock on steep slopes, snow above
        /// <paramref name="snowLine"/>, and a cave-floor material where enclosure is high.
        /// </summary>
        public void ResetToMountainPreset(byte grass, byte rock, byte snow, byte cave, float snowLine)
        {
            Rules.Clear();
            Rules.Add(new MaterialRuleEntry { Name = "Grass", Inline = MaterialRuleData.Everywhere(grass) });
            MaterialRuleData steep = MaterialRuleData.Everywhere(rock);
            steep.Slope = RuleRange.Between(40f, 180f, 8f);
            Rules.Add(new MaterialRuleEntry { Name = "Rock on steep slopes", Inline = steep });
            MaterialRuleData high = MaterialRuleData.Everywhere(snow);
            high.Altitude = RuleRange.Between(snowLine, 100000f, 10f);
            high.Slope = RuleRange.Between(0f, 45f, 5f);
            Rules.Add(new MaterialRuleEntry { Name = "Snow above the snow line", Inline = high });
            MaterialRuleData inside = MaterialRuleData.Everywhere(cave);
            inside.Enclosure = RuleRange.Between(0.8f, 1f, 0f);
            Rules.Add(new MaterialRuleEntry { Name = "Cave interior", Inline = inside });
        }
    }
}
