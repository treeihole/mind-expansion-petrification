using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    public class IngestionOutcomeDoer_AsfrCatalyst : IngestionOutcomeDoer
    {
        public string materialDefName = AsfrSolidificationRules.DefaultMaterialDefName;

        protected override void DoIngestionOutcomeSpecial(Pawn pawn, Thing ingested, int ingestedCount)
        {
            if (!AsfrCatalystSurgeryRules.CanHumanSelfDrinkCatalyst(pawn))
            {
                return;
            }

            string resolved = !string.IsNullOrEmpty(materialDefName)
                && DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(materialDefName) != null
                ? materialDefName
                : AsfrSolidificationRules.DefaultMaterialDefName;

            AsfrApi.Apply(
                pawn,
                resolved,
                AsfrSolidificationRules.CatalystSeverity,
                AsfrSolidificationRules.SourceCatalystKey,
                false,
                pawn);
        }
    }
}
