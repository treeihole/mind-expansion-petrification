using Verse;

namespace MindExpansion.ASFR
{
    public class CompProperties_AsfrPetrifyingFlora : CompProperties
    {
        public float radius = AsfrSolidificationRules.FloraRadius;
        public int cooldownTicks = AsfrSolidificationRules.FloraCooldownTicks;
        public int provokeSafeWindowTicks = AsfrSolidificationRules.FloraProvokeSafeWindowTicks;
        public float minSeverity = AsfrSolidificationRules.FloraMinSeverity;
        public float maxSeverity = AsfrSolidificationRules.FloraMaxSeverity;
        public float minGrowth = 0.5f;
        public int maxHarvests = 1;

        public CompProperties_AsfrPetrifyingFlora()
        {
            compClass = typeof(Comp_AsfrPetrifyingFlora);
        }
    }
}
