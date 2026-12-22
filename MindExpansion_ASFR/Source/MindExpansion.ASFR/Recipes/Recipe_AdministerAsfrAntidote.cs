using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    public class Recipe_AdministerAsfrAntidote : Recipe_Surgery
    {
        public override bool AvailableOnNow(Thing thing, BodyPartRecord part)
        {
            Pawn pawn = thing as Pawn;
            if (pawn == null || !AsfrAnimalRules.IsOrdinaryHumanSolidificationSubject(pawn))
            {
                return false;
            }

            if (!AsfrApi.IsFullySealed(pawn))
            {
                return false;
            }

            return base.AvailableOnNow(thing, part);
        }

        public override void ApplyOnPawn(
            Pawn pawn,
            BodyPartRecord part,
            Pawn billDoer,
            List<Thing> ingredients,
            Bill bill)
        {
            if (!AsfrAnimalRules.IsOrdinaryHumanSolidificationSubject(pawn) || !AsfrApi.IsFullySealed(pawn))
            {
                return;
            }

            if (billDoer != null)
            {
                if (CheckSurgeryFail(billDoer, pawn, ingredients, part, bill))
                {
                    return;
                }

                TaleRecorder.RecordTale(TaleDefOf.DidSurgery, billDoer, pawn);
            }

            if (AsfrApi.BeginAntidoteRecovery(pawn))
            {
                Messages.Message(
                    MindExpansionText.T("MEASFR_Message_AntidoteStarted", pawn.LabelShort),
                    MessageTypeDefOf.PositiveEvent,
                    false);
                OnSurgerySuccess(pawn, part, billDoer, ingredients, bill);
            }
        }
    }
}
