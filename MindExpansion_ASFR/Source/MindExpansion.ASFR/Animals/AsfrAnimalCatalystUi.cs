using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Player-facing target menu for animal catalyst administration. Options list each
    /// reachable real vial by its resolved material and the target species' counterattack
    /// risk; the selected action starts the ordinary reserved job and never applies
    /// anything directly from the menu.
    /// </summary>
    internal static class AsfrAnimalCatalystUi
    {
        public static IEnumerable<FloatMenuOption> GetFloatMenuOptions(Pawn actor, Pawn animal)
        {
            if (actor == null
                || animal == null
                || actor == animal
                || !actor.IsColonistPlayerControlled
                || !AsfrAnimalRules.IsOpenedAnimalDef(animal.def))
            {
                yield break;
            }

            string riskLabel = MindExpansionText.T(AsfrAnimalRules.RiskLabelKey(animal));
            if (!AsfrAnimalRules.IsActorReady(actor))
            {
                yield return Blocked(animal, riskLabel, "MEASFR_Animal_Apply_ActorIncapable");
                yield break;
            }

            if (!AsfrAnimalRules.IsEligibleOpenAnimal(animal))
            {
                yield return Blocked(animal, riskLabel, "MEASFR_Animal_Apply_TargetIneligible");
                yield break;
            }

            Hediff_AsfrSolidification existing;
            if (AsfrApi.TryGet(animal, out existing))
            {
                yield return Blocked(animal, riskLabel, "MEASFR_Animal_Apply_AlreadyAffected");
                yield break;
            }

            if (animal.Map != actor.Map)
            {
                yield return Blocked(animal, riskLabel, "MEASFR_Animal_Apply_TargetIneligible");
                yield break;
            }

            string[] materials = AsfrSolidificationRules.MaterialDefNames;
            string blockedReason = "MEASFR_Animal_Apply_NeedVial";
            bool yieldedAvailable = false;
            for (int i = 0; i < materials.Length; i++)
            {
                string material = materials[i];
                string vialDefName = AsfrSolidificationRules.GetCatalystVialDefName(material);
                ThingDef vialDef = DefDatabase<ThingDef>.GetNamedSilentFail(vialDefName);
                if (vialDef == null)
                {
                    continue;
                }

                Thing vial = FindBestVial(actor, animal.Position, animal.Map, vialDef);
                if (vial == null)
                {
                    continue;
                }

                string failureKey;
                if (!JobDriver_AdministerAnimalCatalyst.CanCreateJob(actor, animal, vial, out failureKey))
                {
                    blockedReason = failureKey ?? "MEASFR_Animal_Apply_TargetIneligible";
                    continue;
                }

                Thing chosenVial = vial;
                string materialLabel = MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(material));
                string label = MindExpansionText.T(
                    "MEASFR_Float_AdministerAnimalCatalyst",
                    animal.LabelShort,
                    materialLabel,
                    riskLabel);
                yieldedAvailable = true;
                yield return new FloatMenuOption(
                    label,
                    delegate
                    {
                        if (chosenVial == null
                            || chosenVial.Destroyed
                            || !AsfrAnimalRules.IsActorReady(actor))
                        {
                            return;
                        }

                        string reason;
                        Job job = JobDriver_AdministerAnimalCatalyst.CreateJob(
                            actor,
                            animal,
                            chosenVial,
                            out reason);
                        if (job == null)
                        {
                            if (!string.IsNullOrEmpty(reason))
                            {
                                Messages.Message(
                                    MindExpansionText.T(reason),
                                    MessageTypeDefOf.RejectInput,
                                    false);
                            }
                            return;
                        }

                        actor.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                    });
            }

            if (!yieldedAvailable)
            {
                yield return Blocked(animal, riskLabel, blockedReason);
            }
        }

        private static FloatMenuOption Blocked(Pawn animal, string riskLabel, string failureKey)
        {
            return new FloatMenuOption(
                MindExpansionText.T(
                    "MEASFR_Float_AdministerAnimalCatalyst_Blocked",
                    animal.LabelShort,
                    MindExpansionText.T(failureKey),
                    riskLabel),
                null);
        }

        private static Thing FindBestVial(Pawn actor, IntVec3 origin, Map map, ThingDef vialDef)
        {
            if (actor == null || map == null || vialDef == null)
            {
                return null;
            }

            return GenClosest.ClosestThingReachable(
                origin,
                map,
                ThingRequest.ForDef(vialDef),
                PathEndMode.ClosestTouch,
                TraverseParms.For(actor),
                9999f,
                t => t != null
                    && t.stackCount > 0
                    && !t.IsForbidden(actor)
                    && actor.CanReserve(t, 1, 1));
        }
    }
}
