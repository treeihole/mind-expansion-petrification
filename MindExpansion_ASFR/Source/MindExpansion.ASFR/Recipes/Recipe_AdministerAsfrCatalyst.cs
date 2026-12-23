using System;
using System.Collections.Generic;
using System.Globalization;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Alpha.3 Fix2-A: Pure and runtime eligibility/ingredient helpers for Lucifeium-style
    /// dual-path human solidification catalyst administration (self-drink + health-tab surgery).
    /// Physical eligibility uses ASFR's ordinary living humanlike gate (17-year-old colonists,
    /// raiders, prisoners, slaves, and downed humans are eligible); Core adult mental feedback,
    /// RJW, and adult-only interactions remain gated strictly by MindExpansionEligibility.IsEligibleAdult.
    /// </summary>
    public static class AsfrCatalystSurgeryRules
    {
        public const string SurgeryRecipePrefix = "MEASFR_AdministerCatalyst_";

        public static string GetSurgeryRecipeDefName(string materialDefName)
        {
            return SurgeryRecipePrefix + AsfrSolidificationRules.GetMaterialShortSuffix(materialDefName);
        }

        /// <summary>
        /// Ordinary humanlike self-drink eligibility: living, non-mechanoid humanlike,
        /// not already solidified/sealed/recovering, and not materialized inside a statue.
        /// Does NOT require Core adult mental eligibility.
        /// </summary>
        public static bool CanHumanSelfDrinkCatalyst(Pawn pawn)
        {
            return CanTargetHumanForCatalystSurgery(pawn);
        }

        /// <summary>
        /// Ordinary humanlike surgery target eligibility: excludes animals, mechanoids,
        /// dead/destroyed pawns, pawns inside a living statue, and any pawn that already
        /// has MEASFR_Solidification (active, sealed, or recovering).
        /// </summary>
        public static bool CanTargetHumanForCatalystSurgery(Pawn pawn)
        {
            if (pawn == null
                || !AsfrAnimalRules.IsOrdinaryHumanSolidificationSubject(pawn)
                || Thing_AsfrLivingStatue.IsPawnMaterialized(pawn)
                || pawn.ParentHolder is Thing_AsfrLivingStatue)
            {
                return false;
            }

            Hediff_AsfrSolidification existing;
            if (AsfrApi.TryGet(pawn, out existing))
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// Resolves the exact fixed catalyst vial ThingDef and corresponding ASFR material
        /// from a catalyst administration surgery RecipeDef. Never falls back to random material.
        /// </summary>
        public static bool TryGetRecipeMaterial(
            RecipeDef recipe,
            out string materialDefName,
            out ThingDef vialDef)
        {
            materialDefName = null;
            vialDef = null;
            if (recipe == null || recipe.ingredients == null || recipe.ingredients.Count == 0)
            {
                return false;
            }

            IngredientCount first = recipe.ingredients[0];
            if (first == null || first.filter == null)
            {
                return false;
            }

            ThingDef fixedDef = first.FixedIngredient;
            if (fixedDef == null || !AsfrSolidificationRules.IsCatalystVialDef(fixedDef))
            {
                return false;
            }

            if (fixedDef.ingestible == null || fixedDef.ingestible.outcomeDoers == null)
            {
                return false;
            }

            for (int i = 0; i < fixedDef.ingestible.outcomeDoers.Count; i++)
            {
                IngestionOutcomeDoer_AsfrCatalyst doer =
                    fixedDef.ingestible.outcomeDoers[i] as IngestionOutcomeDoer_AsfrCatalyst;
                if (doer == null)
                {
                    continue;
                }

                string resolved = !string.IsNullOrEmpty(doer.materialDefName)
                    ? doer.materialDefName
                    : AsfrSolidificationRules.DefaultMaterialDefName;
                if (DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(resolved) == null)
                {
                    continue;
                }

                materialDefName = resolved;
                vialDef = fixedDef;
                return true;
            }

            return false;
        }

        public static bool HasQueuedBillForRecipe(Pawn pawn, RecipeDef recipe)
        {
            if (pawn == null || recipe == null || pawn.BillStack == null || pawn.BillStack.Bills == null)
            {
                return false;
            }

            List<Bill> bills = pawn.BillStack.Bills;
            for (int i = 0; i < bills.Count; i++)
            {
                Bill bill = bills[i];
                if (bill != null && bill.recipe == recipe)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Checks whether at least one unforbidden, unreserved, reachable vial of the exact
        /// requested material exists on the patient's map for a capable player doctor to fetch.
        /// Mirrors vanilla bionic-surgery unlocking without showing unusable/forbidden/unreachable vials.
        /// </summary>
        public static bool HasUsableCatalystVialForSurgery(Pawn patient, ThingDef vialDef)
        {
            if (patient == null || vialDef == null)
            {
                return false;
            }

            Map map = patient.MapHeld;
            if (map == null || map.listerThings == null || map.reachability == null)
            {
                return false;
            }

            List<Thing> vials = map.listerThings.ThingsOfDef(vialDef);
            if (vials == null || vials.Count == 0)
            {
                return false;
            }

            Faction playerFaction = Faction.OfPlayerSilentFail;
            List<Pawn> capableDoctors = CollectCapableDoctorsOnMap(map);

            for (int i = 0; i < vials.Count; i++)
            {
                Thing vial = vials[i];
                if (vial == null
                    || vial.Destroyed
                    || !vial.Spawned
                    || vial.Map != map
                    || vial.stackCount < 1)
                {
                    continue;
                }

                if (playerFaction != null && vial.IsForbidden(playerFaction))
                {
                    continue;
                }

                // Do not treat a vial already reserved for another job (e.g. hauling/crafting)
                // as an available ingredient when displaying the Operations dropdown.
                if (map.reservationManager != null
                    && playerFaction != null
                    && map.reservationManager.IsReservedByAnyoneOf(vial, playerFaction))
                {
                    continue;
                }

                if (capableDoctors.Count > 0)
                {
                    for (int d = 0; d < capableDoctors.Count; d++)
                    {
                        Pawn doctor = capableDoctors[d];
                        if (doctor == null || doctor == patient)
                        {
                            continue;
                        }

                        if (!doctor.CanReserveAndReach(vial, PathEndMode.ClosestTouch, Danger.Deadly))
                        {
                            continue;
                        }

                        if (patient.Spawned && !doctor.CanReach(patient, PathEndMode.Touch, Danger.Deadly))
                        {
                            continue;
                        }

                        return true;
                    }
                }
                else
                {
                    // Fallback if no doctor is currently on the map (e.g. doctor away on caravan):
                    // require unreserved and mutually reachable with the patient.
                    if (map.reservationManager != null
                        && playerFaction != null
                        && map.reservationManager.IsReservedByAnyoneOf(vial, playerFaction))
                    {
                        continue;
                    }

                    if (patient.Spawned
                        && !map.reachability.CanReach(
                            vial.Position,
                            patient,
                            PathEndMode.Touch,
                            TraverseParms.For(TraverseMode.ByPawn, Danger.Deadly)))
                    {
                        continue;
                    }

                    return true;
                }
            }

            return false;
        }

        private static List<Pawn> CollectCapableDoctorsOnMap(Map map)
        {
            List<Pawn> result = new List<Pawn>();
            if (map == null || map.mapPawns == null)
            {
                return result;
            }

            List<Pawn> pawns = map.mapPawns.FreeColonistsAndPrisonersSpawned;
            if (pawns == null)
            {
                return result;
            }

            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p == null
                    || p.Dead
                    || p.Destroyed
                    || p.Downed
                    || !p.Spawned
                    || p.IsPrisoner
                    || !p.IsColonistPlayerControlled
                    || p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor))
                {
                    continue;
                }

                result.Add(p);
            }

            return result;
        }
    }

    /// <summary>
    /// Alpha.3 Fix2-A: Health-tab surgery worker for administering a material-specific
    /// solidification catalyst vial to an eligible living humanlike (colonist, prisoner,
    /// slave, downed raider, including 17-year-old targets).
    ///
    /// Aligns with vanilla Recipe_AdministerIngestible:
    /// - Overrides ConsumeIngredient so vanilla Toils_Recipe.ConsumeIngredients never
    ///   destroys the vial before ApplyOnPawn validates & commits;
    /// - Never invokes CheckSurgeryFail (no organ cuts or surgery death on drug administration);
    /// - Consumes exactly 1 vial of the matching material ONLY after AsfrApi.Apply succeeds.
    /// </summary>
    public class Recipe_AdministerAsfrCatalyst : Recipe_Surgery
    {
        public override bool AvailableOnNow(Thing thing, BodyPartRecord part)
        {
            Pawn pawn = thing as Pawn;
            if (!AsfrCatalystSurgeryRules.CanTargetHumanForCatalystSurgery(pawn))
            {
                return false;
            }

            string materialDefName;
            ThingDef vialDef;
            if (!AsfrCatalystSurgeryRules.TryGetRecipeMaterial(recipe, out materialDefName, out vialDef))
            {
                return false;
            }

            if (!AsfrCatalystSurgeryRules.HasQueuedBillForRecipe(pawn, recipe)
                && !AsfrCatalystSurgeryRules.HasUsableCatalystVialForSurgery(pawn, vialDef))
            {
                return false;
            }

            return base.AvailableOnNow(thing, part);
        }

        public override bool IsViolationOnPawn(Pawn pawn, BodyPartRecord part, Faction billDoerFaction)
        {
            if (pawn == null || billDoerFaction == null)
            {
                return false;
            }

            if (pawn.Faction == billDoerFaction
                || pawn.Faction == null
                || pawn.Faction.HostileTo(billDoerFaction)
                || pawn.IsPrisonerOfColony
                || pawn.IsSlaveOfColony)
            {
                return false;
            }

            return true;
        }

        public override void ConsumeIngredient(Thing ingredient, RecipeDef recipe, Map map)
        {
            // Intentionally deferred to ApplyOnPawn (matches vanilla Recipe_AdministerIngestible)
            // so failed/aborted/ineligible surgeries never destroy or double-deduct the catalyst vial.
        }

        public override void ApplyOnPawn(
            Pawn pawn,
            BodyPartRecord part,
            Pawn billDoer,
            List<Thing> ingredients,
            Bill bill)
        {
            string expectedMaterial;
            ThingDef expectedVialDef;
            if (!AsfrCatalystSurgeryRules.TryGetRecipeMaterial(recipe, out expectedMaterial, out expectedVialDef))
            {
                PreserveUnconsumedIngredients(ingredients, billDoer, pawn);
                return;
            }

            Thing matchingVial = FindMatchingLiveVial(ingredients, expectedVialDef, expectedMaterial);
            if (matchingVial == null
                || pawn == null
                || pawn.MapHeld == null
                || !AsfrCatalystSurgeryRules.CanTargetHumanForCatalystSurgery(pawn))
            {
                PreserveUnconsumedIngredients(ingredients, billDoer, pawn);
                if (billDoer != null && billDoer.IsColonistPlayerControlled)
                {
                    Messages.Message(
                        MindExpansionText.T(
                            "MEASFR_Message_HumanCatalystFailed",
                            pawn != null ? pawn.LabelShort : "?"),
                        pawn != null ? new LookTargets(pawn) : LookTargets.Invalid,
                        MessageTypeDefOf.RejectInput,
                        false);
                }

                return;
            }

            bool applied = AsfrApi.Apply(
                pawn,
                expectedMaterial,
                AsfrSolidificationRules.CatalystSeverity,
                AsfrSolidificationRules.SourceCatalystKey,
                false,
                billDoer);

            if (!applied)
            {
                PreserveUnconsumedIngredients(ingredients, billDoer, pawn);
                if (billDoer != null && billDoer.IsColonistPlayerControlled)
                {
                    Messages.Message(
                        MindExpansionText.T(
                            "MEASFR_Message_HumanCatalystFailed",
                            pawn.LabelShort),
                        new LookTargets(pawn),
                        MessageTypeDefOf.RejectInput,
                        false);
                }

                return;
            }

            // Consume exactly 1 dose strictly after Apply succeeded.
            int countBefore = matchingVial.stackCount;
            Thing consumed = matchingVial.SplitOff(1);
            if (consumed != null)
            {
                consumed.Destroy(DestroyMode.Vanish);
            }

            // If any remainder was still held unspawned (rare), preserve it safely on map.
            PreserveUnconsumedIngredients(ingredients, billDoer, pawn);

            Log.Message(string.Format(
                CultureInfo.InvariantCulture,
                "[ASFR][HumanCatalystSurgery] outcome=applied tick={0} doctor={1}:{2} target={3}:{4} material={5} doseBefore={6}",
                AsfrSolidificationRules.CurrentTick,
                billDoer != null ? billDoer.LabelShort : "null",
                billDoer != null ? billDoer.thingIDNumber : -1,
                pawn.LabelShort,
                pawn.thingIDNumber,
                expectedMaterial,
                countBefore));

            OnSurgerySuccess(pawn, part, billDoer, ingredients, bill);

            if (AsfrCourseFreezeRules.ShouldEmitCourseNotification(pawn))
            {
                Messages.Message(
                    MindExpansionText.T(
                        "MEASFR_Message_HumanCatalystApplied",
                        pawn.LabelShort,
                        MindExpansionText.T(AsfrSolidificationRules.MaterialLabelKey(expectedMaterial)),
                        AsfrSolidificationRules.Percent(AsfrSolidificationRules.CatalystSeverity)),
                    new LookTargets(pawn),
                    MessageTypeDefOf.NeutralEvent,
                    false);
            }
        }

        private static Thing FindMatchingLiveVial(
            List<Thing> ingredients,
            ThingDef expectedVialDef,
            string expectedMaterial)
        {
            if (ingredients == null || expectedVialDef == null)
            {
                return null;
            }

            for (int i = 0; i < ingredients.Count; i++)
            {
                Thing t = ingredients[i];
                if (t == null || t.Destroyed || t.stackCount < 1 || t.def != expectedVialDef)
                {
                    continue;
                }

                string mat;
                if (AsfrAnimalRules.TryResolveCatalystMaterial(t, out mat)
                    && string.Equals(mat, expectedMaterial, StringComparison.Ordinal))
                {
                    return t;
                }
            }

            return null;
        }

        private static void PreserveUnconsumedIngredients(List<Thing> ingredients, Pawn billDoer, Pawn patient)
        {
            if (ingredients == null || ingredients.Count == 0)
            {
                return;
            }

            Map map = (billDoer != null ? billDoer.MapHeld : null)
                ?? (patient != null ? patient.MapHeld : null);
            IntVec3 dropPos = billDoer != null && billDoer.Spawned
                ? billDoer.Position
                : (patient != null && patient.Spawned ? patient.Position : IntVec3.Invalid);

            for (int i = 0; i < ingredients.Count; i++)
            {
                Thing t = ingredients[i];
                if (t == null || t.Destroyed || t.stackCount < 1 || t.Spawned)
                {
                    continue;
                }

                if (t.ParentHolder != null && !(t.ParentHolder is Map))
                {
                    // Still held cleanly inside a container/inventory; do not duplicate.
                    continue;
                }

                if (map != null && dropPos.IsValid)
                {
                    GenPlace.TryPlaceThing(t, dropPos, map, ThingPlaceMode.Near);
                }
            }
        }
    }
}
