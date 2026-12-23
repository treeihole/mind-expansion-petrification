using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Alpha.3 Fix2-B: Centralized course-freeze, immunity-freeze, and notification-relevance
    /// rules for MEASFR_Solidification.
    ///
    /// Context matrix:
    ///   - On map & unsealed              -> active progression, active immunity, relevant notifications
    ///   - In player caravan & unsealed   -> active progression, active immunity, named notifications
    ///   - Off-map & NOT in player caravan-> FROZEN severity, FROZEN immunity, NO UI notifications
    ///   - Fully sealed (any context)     -> FROZEN severity, FROZEN immunity (no natural immune cure)
    ///   - Inside Thing_AsfrLivingStatue  -> FROZEN severity, FROZEN immunity, NO UI notifications
    ///   - Antidote recovery              -> active on map/player caravan; frozen off-map non-caravan
    /// </summary>
    public static class AsfrCourseFreezeRules
    {
        private static HediffDef cachedSolidificationDef;

        private static HediffDef SolidificationDef
        {
            get
            {
                if (cachedSolidificationDef == null)
                {
                    cachedSolidificationDef = DefDatabase<HediffDef>.GetNamedSilentFail(
                        AsfrSolidificationRules.HediffDefName);
                }

                return cachedSolidificationDef;
            }
        }

        public static bool IsInLivingStatue(Pawn pawn)
        {
            return pawn != null
                && (Thing_AsfrLivingStatue.IsPawnMaterialized(pawn)
                    || pawn.ParentHolder is Thing_AsfrLivingStatue);
        }

        public static bool IsInPlayerCaravan(Pawn pawn)
        {
            if (pawn == null || pawn.Spawned)
            {
                return false;
            }

            Caravan caravan = pawn.GetCaravan();
            return caravan != null
                && (caravan.IsPlayerControlled || caravan.Faction == Faction.OfPlayerSilentFail);
        }

        public static bool IsOnActiveMap(Pawn pawn)
        {
            return pawn != null && pawn.Spawned && pawn.Map != null;
        }

        /// <summary>
        /// True when the pawn is off-map AND NOT traveling inside a player-controlled caravan
        /// (e.g. WorldPawn, former visitor/trader caravan who left the map, non-player caravan).
        /// </summary>
        public static bool ShouldFreezeCourseOffMap(Pawn pawn)
        {
            if (pawn == null)
            {
                return true;
            }

            if (IsOnActiveMap(pawn))
            {
                return false;
            }

            if (IsInPlayerCaravan(pawn))
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// True when Hediff_AsfrSolidification must freeze all background progression
        /// (severity, tend decay, recovery timer, stage transitions, notifications).
        /// </summary>
        public static bool ShouldFreezeHediffProgression(Pawn pawn, Hediff_AsfrSolidification solid)
        {
            if (pawn == null || solid == null)
            {
                return true;
            }

            if (IsInLivingStatue(pawn))
            {
                return true;
            }

            if (ShouldFreezeCourseOffMap(pawn))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// True when vanilla ImmunityRecord.ImmunityTickInterval must be frozen for this record.
        /// Strictly scoped to MEASFR_Solidification via O(1) HediffDef reference check so other
        /// vanilla and modded diseases are completely unaffected.
        /// </summary>
        public static bool ShouldFreezeImmunityRecord(
            Pawn pawn,
            HediffDef hediffDef,
            Hediff diseaseInstance)
        {
            HediffDef targetDef = SolidificationDef;
            if (targetDef == null || hediffDef != targetDef)
            {
                return false;
            }

            if (pawn == null)
            {
                return true;
            }

            if (IsInLivingStatue(pawn))
            {
                return true;
            }

            Hediff_AsfrSolidification solid = diseaseInstance as Hediff_AsfrSolidification;
            if (solid == null)
            {
                AsfrApi.TryGet(pawn, out solid);
            }

            if (solid == null)
            {
                // Hediff already removed; allow vanilla cleanup of stale immunity records.
                return false;
            }

            if (ShouldFreezeCourseOffMap(pawn))
            {
                return true;
            }

            // Once full seal has been committed (materialized or unmaterialized), immunity
            // must NEVER keep climbing to 100% and overturn sealing into natural fade-out.
            if (solid.IsFullySealed)
            {
                return true;
            }

            // Antidote recovery uses its own timed flow; freeze immunity so it never fights it.
            if (solid.IsAntidoteRecovering)
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// Determines whether top-bar UI notifications (solidification progress, immunity,
        /// natural subsidence, recovery completion, catalyst surgery) are relevant to the player.
        /// Strictly excludes off-map former visitors/caravan members with no ongoing relationship
        /// to the colony, even if they were once tended or briefly present on a player map.
        /// </summary>
        public static bool ShouldEmitCourseNotification(Pawn pawn)
        {
            if (pawn == null || pawn.Destroyed)
            {
                return false;
            }

            if (IsInLivingStatue(pawn))
            {
                return false;
            }

            if (ShouldFreezeCourseOffMap(pawn))
            {
                return false;
            }

            if (pawn.IsColonist
                || pawn.IsSlaveOfColony
                || pawn.IsPrisonerOfColony
                || IsInPlayerCaravan(pawn)
                || QuestUtility.IsQuestLodger(pawn))
            {
                return true;
            }

            if (IsOnActiveMap(pawn))
            {
                Faction player = Faction.OfPlayerSilentFail;
                if (player != null && pawn.Faction == player)
                {
                    return true;
                }

                if (pawn.Map.IsPlayerHome)
                {
                    Building_Bed bed = pawn.CurrentBed();
                    if (bed != null && player != null && bed.Faction == player)
                    {
                        return true;
                    }

                    if (pawn.BillStack != null && pawn.BillStack.Count > 0)
                    {
                        return true;
                    }

                    Hediff_AsfrSolidification solid;
                    if (AsfrApi.TryGet(pawn, out solid)
                        && (solid.LastTendTick >= 0 || solid.SourceActorPawnId > 0))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Synchronizes vanilla ImmunityHandler / ImmunityRecord with ASFR freeze rules.
    /// Affects ONLY MEASFR_Solidification via single reference equality check; all other
    /// diseases tick identically to vanilla with zero per-tick logging or overhead.
    /// Signature matches both RimWorld 1.6.4871 and RimWorld 1.7.5041.
    /// </summary>
    [HarmonyPatch(typeof(ImmunityRecord), nameof(ImmunityRecord.ImmunityTickInterval))]
    internal static class Patch_AsfrFreezeSolidificationImmunity
    {
        [HarmonyPrefix]
        private static bool Prefix(ImmunityRecord __instance, Pawn pawn, Hediff diseaseInstance)
        {
            if (__instance == null)
            {
                return true;
            }

            return !AsfrCourseFreezeRules.ShouldFreezeImmunityRecord(
                pawn,
                __instance.hediffDef,
                diseaseInstance);
        }
    }
}
