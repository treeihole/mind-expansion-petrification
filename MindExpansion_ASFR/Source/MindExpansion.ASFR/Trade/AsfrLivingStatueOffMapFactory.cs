using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Alpha.3 Phase 2 (Task F): Off-map living statue factory for trader stock generation.
    /// Does not require a Map or drop cell; reuses Thing_AsfrLivingStatue.TryAcceptPawn and
    /// existing solidification/metadata initialization without duplicating sealing state.
    /// Any failure cleans up the generated Pawn and empty shell cleanly so zero WorldPawns,
    /// empty statues, or stale ActiveByPawnId entries are ever left behind.
    /// </summary>
    public static class AsfrLivingStatueOffMapFactory
    {
        private const int MaxGenerationAttempts = 8;

        /// <summary>Optional test-only hook to override material selection (always null in play).</summary>
        internal static Func<string> MaterialOverrideHook { get; set; }

        /// <summary>Optional test-only hook to force a failure after Pawn generation for cleanup tests.</summary>
        internal static Func<Pawn, bool> InjectPostPawnGenerationFailureHook { get; set; }

        internal static void ResetHooks()
        {
            MaterialOverrideHook = null;
            InjectPostPawnGenerationFailureHook = null;
        }

        public static bool TryCreateTraderStatue(
            TraderKindDef traderKind,
            PlanetTile forTile,
            Faction traderFaction,
            out Thing_AsfrLivingStatue createdStatue,
            out string failReason)
        {
            createdStatue = null;
            failReason = null;

            ThingDef statueDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSolidificationRules.LivingStatueDefName);
            if (statueDef == null)
            {
                failReason = "MissingLivingStatueDef";
                return false;
            }

            if (AsfrTradeRules.IsAntiSlaveryFaction(traderFaction))
            {
                failReason = "TraderAntiSlavery";
                return false;
            }

            Faction originFaction = PickPawnOriginFaction(traderFaction);
            Pawn generatedPawn = null;
            string lastReject = "PawnGenerationFailed";
            for (int attempt = 0; attempt < MaxGenerationAttempts; attempt++)
            {
                Pawn candidate = TryGenerateCandidatePawn(forTile, originFaction);
                if (candidate == null)
                {
                    lastReject = "PawnGeneratorReturnedNull";
                    continue;
                }

                string validateReason;
                if (IsValidTraderStatuePawn(candidate, out validateReason))
                {
                    generatedPawn = candidate;
                    break;
                }

                lastReject = validateReason;
                CleanupRejectedPawn(candidate);
            }

            if (generatedPawn == null)
            {
                failReason = lastReject;
                return false;
            }

            // Ensure sole ownership: Pawn must not sit in WorldPawns while sealed in statue.
            if (Find.WorldPawns != null && Find.WorldPawns.Contains(generatedPawn))
            {
                Find.WorldPawns.RemovePawn(generatedPawn);
            }

            if (InjectPostPawnGenerationFailureHook != null && InjectPostPawnGenerationFailureHook(generatedPawn))
            {
                CleanupRejectedPawn(generatedPawn);
                failReason = "InjectedFailure";
                return false;
            }

            // Strip any external apparel, equipment, inventory, and carried items cleanly.
            StripAllExternalGear(generatedPawn);

            string materialDefName = MaterialOverrideHook != null
                ? MaterialOverrideHook()
                : AsfrTradeRules.PickRandomTraderMaterial();
            if (string.IsNullOrEmpty(materialDefName)
                || DefDatabase<AsfrMaterialDef>.GetNamedSilentFail(materialDefName) == null)
            {
                materialDefName = AsfrSolidificationRules.DefaultMaterialDefName;
            }

            // Apply full sealed solidification state off-map without triggering map downing/letters.
            Hediff_AsfrSolidification solid = null;
            int priorGuard = AsfrRingStagingGuard.Enter(generatedPawn.thingIDNumber);
            bool applied = false;
            try
            {
                applied = AsfrApi.Apply(
                    generatedPawn,
                    materialDefName,
                    AsfrSolidificationRules.SealedSeverity,
                    AsfrTradeRules.SourceTraderStockKey,
                    false,
                    null,
                    deferSealCommit: true);
            }
            catch (Exception ex)
            {
                applied = false;
                failReason = "ApplyThrew:" + ex.GetType().Name;
                Log.Warning("[ASFR][TraderFactory] AsfrApi.Apply threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                AsfrRingStagingGuard.Exit(priorGuard);
            }

            if (!applied || !AsfrApi.TryGet(generatedPawn, out solid) || solid == null || !solid.IsFullySealed)
            {
                CleanupRejectedPawn(generatedPawn);
                failReason = failReason ?? "SolidificationNotSealed";
                return false;
            }

            solid.MarkTraderStockSealedSilent();

            string traderHistoryLabel = BuildTraderHistoryLabel(traderKind, traderFaction);
            Thing_AsfrLivingStatue statue = ThingMaker.MakeThing(statueDef) as Thing_AsfrLivingStatue;
            if (statue == null)
            {
                CleanupRejectedPawn(generatedPawn);
                failReason = "MakeThingFailed";
                return false;
            }

            statue.Rotation = Rot4.South;

            bool accepted = false;
            try
            {
                accepted = statue.TryAcceptPawn(
                    generatedPawn,
                    materialDefName,
                    AsfrTradeRules.SourceTraderStockKey,
                    traderHistoryLabel);
            }
            catch (Exception ex)
            {
                accepted = false;
                failReason = "TryAcceptPawnThrew:" + ex.GetType().Name;
                Log.Warning("[ASFR][TraderFactory] TryAcceptPawn threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }

            if (!accepted
                || !statue.HasInnerPawn
                || !ReferenceEquals(statue.InnerPawn, generatedPawn)
                || string.IsNullOrEmpty(statue.StatueUid)
                || !statue.HasValidBodySizeSnapshot)
            {
                CleanupFailedStatueAndPawn(statue, generatedPawn);
                failReason = failReason ?? "AcceptOrMetadataInvalid";
                return false;
            }

            statue.InitializeTraderStockMetadata(
                traderKind,
                traderFaction,
                generatedPawn.Faction ?? originFaction,
                traderHistoryLabel);

            // Final sole-ownership invariant check.
            if (Find.WorldPawns != null && Find.WorldPawns.Contains(generatedPawn))
            {
                Find.WorldPawns.RemovePawn(generatedPawn);
            }

            createdStatue = statue;
            return true;
        }

        private static Faction PickPawnOriginFaction(Faction traderFaction)
        {
            Faction player = Faction.OfPlayerSilentFail;
            List<Faction> visibleCandidates = new List<Faction>();
            if (Find.FactionManager != null)
            {
                foreach (Faction f in Find.FactionManager.AllFactionsVisible)
                {
                    if (f != null
                        && f != player
                        && !f.IsPlayer
                        && f.def != null
                        && f.def.humanlikeFaction
                        && !f.def.hidden)
                    {
                        visibleCandidates.Add(f);
                    }
                }
            }

            bool traderFactionUsable = traderFaction != null
                && traderFaction != player
                && !traderFaction.IsPlayer
                && traderFaction.def != null
                && traderFaction.def.humanlikeFaction
                && !traderFaction.def.hidden;

            // Section 8.3: Source faction is the trader faction or a random visible faction.
            if (traderFactionUsable && (visibleCandidates.Count == 0 || Rand.Chance(0.5f)))
            {
                return traderFaction;
            }

            if (visibleCandidates.Count > 0)
            {
                return visibleCandidates.RandomElement();
            }

            return traderFactionUsable ? traderFaction : null;
        }

        private static Pawn TryGenerateCandidatePawn(PlanetTile forTile, Faction originFaction)
        {
            try
            {
                PawnKindDef kind = PawnKindDefOf.Slave ?? PawnKindDefOf.Villager;
                PawnGenerationRequest request = new PawnGenerationRequest(
                    kind: kind,
                    faction: originFaction,
                    context: PawnGenerationContext.NonPlayer,
                    tile: forTile,
                    forceGenerateNewPawn: true,
                    allowDead: false,
                    allowDowned: false,
                    canGeneratePawnRelations: true,
                    mustBeCapableOfViolence: false,
                    colonistRelationChanceFactor: 0f,
                    forceAddFreeWarmLayerIfNeeded: false,
                    allowGay: true,
                    allowPregnant: false,
                    allowFood: false,
                    allowAddictions: true);
                request.ForbidAnyTitle = true;
                request.AllowedDevelopmentalStages = DevelopmentalStage.Adult;
                request.BiologicalAgeRange = new FloatRange(18f, 55f);
                request.ForceRecruitable = false;
                request.ForceNoGear = true;
                request.ForceNoIdeoGear = true;
                request.DontGiveWeapon = true;

                return PawnGenerator.GeneratePawn(request);
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR][TraderFactory] PawnGenerator threw: "
                    + ex.GetType().Name + ": " + ex.Message);
                return null;
            }
        }

        internal static bool IsValidTraderStatuePawn(Pawn pawn, out string rejectReason)
        {
            rejectReason = null;
            if (pawn == null || pawn.Dead || pawn.Destroyed)
            {
                rejectReason = "DeadOrNull";
                return false;
            }

            if (pawn.RaceProps == null || !pawn.RaceProps.Humanlike || pawn.RaceProps.IsMechanoid || pawn.IsMutant)
            {
                rejectReason = "NotHumanlike";
                return false;
            }

            if (pawn.ageTracker == null
                || !pawn.ageTracker.Adult
                || pawn.DevelopmentalStage != DevelopmentalStage.Adult)
            {
                rejectReason = "NotAdult";
                return false;
            }

            int age = pawn.ageTracker.AgeBiologicalYears;
            if (age < 18 || age > 55)
            {
                rejectReason = "AgeOutOfRange";
                return false;
            }

            if (pawn.health == null || pawn.health.hediffSet == null)
            {
                rejectReason = "MissingHealth";
                return false;
            }

            if (IsPregnant(pawn))
            {
                rejectReason = "Pregnant";
                return false;
            }

            if (IsSeverelyInjuredOrMissingVitalOrgan(pawn, out rejectReason))
            {
                return false;
            }

            if (HasRelationWithPlayerColonist(pawn))
            {
                rejectReason = "HasPlayerColonistRelation";
                return false;
            }

            return true;
        }

        private static bool IsPregnant(Pawn pawn)
        {
            if (pawn == null || pawn.health == null || pawn.health.hediffSet == null)
            {
                return false;
            }

            if (HediffDefOf.PregnantHuman != null && pawn.health.hediffSet.HasHediff(HediffDefOf.PregnantHuman))
            {
                return true;
            }

            if (HediffDefOf.Pregnant != null && pawn.health.hediffSet.HasHediff(HediffDefOf.Pregnant))
            {
                return true;
            }

            return false;
        }

        private static bool IsSeverelyInjuredOrMissingVitalOrgan(Pawn pawn, out string reason)
        {
            reason = null;
            HediffSet set = pawn.health.hediffSet;
            if (set.BleedRateTotal > 0.001f)
            {
                reason = "Bleeding";
                return true;
            }

            if (pawn.health.summaryHealth != null && pawn.health.summaryHealth.SummaryHealthPercent < 0.85f)
            {
                reason = "LowSummaryHealth";
                return true;
            }

            if (pawn.Downed || pawn.health.InPainShock)
            {
                reason = "DownedOrPainShock";
                return true;
            }

            List<Hediff> hediffs = set.hediffs;
            for (int i = 0; i < hediffs.Count; i++)
            {
                Hediff h = hediffs[i];
                if (h == null || h.def == null)
                {
                    continue;
                }

                if (h.def.lethalSeverity > 0f && h.Severity >= h.def.lethalSeverity * 0.5f)
                {
                    reason = "LifeThreateningHediff";
                    return true;
                }

                if (h is Hediff_MissingPart && h.Part != null && h.Part.def != null)
                {
                    string partDefName = h.Part.def.defName;
                    if (IsCriticalBodyPart(partDefName))
                    {
                        reason = "MissingCriticalPart:" + partDefName;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsCriticalBodyPart(string partDefName)
        {
            switch (partDefName)
            {
                case "Heart":
                case "Lung":
                case "Kidney":
                case "Liver":
                case "Stomach":
                case "Brain":
                case "Spine":
                case "Head":
                case "Neck":
                case "Torso":
                case "Arm":
                case "Shoulder":
                case "Leg":
                case "Hand":
                case "Foot":
                case "Eye":
                    return true;
                default:
                    return false;
            }
        }

        private static bool HasRelationWithPlayerColonist(Pawn pawn)
        {
            if (pawn == null || pawn.relations == null)
            {
                return false;
            }

            List<Pawn> playerPawns = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_OfPlayerFaction;
            if (playerPawns == null || playerPawns.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < playerPawns.Count; i++)
            {
                Pawn colonist = playerPawns[i];
                if (colonist == null || colonist == pawn || !colonist.RaceProps.Humanlike)
                {
                    continue;
                }

                if (pawn.GetMostImportantRelation(colonist) != null)
                {
                    return true;
                }
            }

            return false;
        }

        private static void StripAllExternalGear(Pawn pawn)
        {
            if (pawn == null)
            {
                return;
            }

            if (pawn.apparel != null)
            {
                pawn.apparel.DestroyAll(DestroyMode.Vanish);
            }

            if (pawn.equipment != null)
            {
                pawn.equipment.DestroyAllEquipment(DestroyMode.Vanish);
            }

            if (pawn.inventory != null)
            {
                pawn.inventory.DestroyAll(DestroyMode.Vanish);
            }

            if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null)
            {
                Thing carried = pawn.carryTracker.CarriedThing;
                pawn.carryTracker.innerContainer.Remove(carried);
                if (!carried.Destroyed)
                {
                    carried.Destroy(DestroyMode.Vanish);
                }
            }
        }

        private static string BuildTraderHistoryLabel(TraderKindDef traderKind, Faction traderFaction)
        {
            string kindLabel = traderKind != null && !string.IsNullOrEmpty(traderKind.label)
                ? traderKind.LabelCap.ToString()
                : MindExpansionText.T("MEASFR_Source_TraderStock");
            if (traderFaction != null && !string.IsNullOrEmpty(traderFaction.Name))
            {
                return MindExpansionText.T("MEASFR_Statue_SoldByTraderWithFaction", kindLabel, traderFaction.Name);
            }

            return MindExpansionText.T("MEASFR_Statue_SoldByTrader", kindLabel);
        }

        private static void CleanupRejectedPawn(Pawn pawn)
        {
            if (pawn == null)
            {
                return;
            }

            try
            {
                if (Find.WorldPawns != null && Find.WorldPawns.Contains(pawn))
                {
                    Find.WorldPawns.RemovePawn(pawn);
                }

                if (!pawn.Destroyed)
                {
                    pawn.Destroy(DestroyMode.Vanish);
                }

                if (Find.WorldPawns != null && Find.WorldPawns.Contains(pawn))
                {
                    Find.WorldPawns.RemovePawn(pawn);
                }

                if (!pawn.Discarded)
                {
                    pawn.Discard(true);
                }

                if (Find.WorldPawns != null && Find.WorldPawns.Contains(pawn))
                {
                    Find.WorldPawns.RemovePawn(pawn);
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[ASFR][TraderFactory] CleanupRejectedPawn warning: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void CleanupFailedStatueAndPawn(Thing_AsfrLivingStatue statue, Pawn pawn)
        {
            try
            {
                if (statue != null)
                {
                    ThingOwner held = statue.GetDirectlyHeldThings();
                    if (held != null && pawn != null && held.Contains(pawn))
                    {
                        held.Remove(pawn);
                    }

                    if (!statue.Destroyed)
                    {
                        statue.Destroy(DestroyMode.Vanish);
                    }
                }
            }
            catch (Exception)
            {
            }

            CleanupRejectedPawn(pawn);
        }
    }
}
