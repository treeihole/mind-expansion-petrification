using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    public class ThoughtWorker_AsfrSolidification : ThoughtWorker
    {
        protected override ThoughtState CurrentStateInternal(Pawn p)
        {
            if (!MindExpansionEligibility.IsEligibleAdult(p))
            {
                return ThoughtState.Inactive;
            }

            Hediff_AsfrSolidification hediff;
            if (!AsfrApi.TryGet(p, out hediff))
            {
                return ThoughtState.Inactive;
            }

            float severity = hediff.Severity;
            if (severity < AsfrSolidificationRules.SpreadSeverity)
            {
                return ThoughtState.ActiveAtStage(0);
            }

            if (severity < AsfrSolidificationRules.RestrictedSeverity)
            {
                return ThoughtState.ActiveAtStage(1);
            }

            return ThoughtState.Inactive;
        }
    }
}
