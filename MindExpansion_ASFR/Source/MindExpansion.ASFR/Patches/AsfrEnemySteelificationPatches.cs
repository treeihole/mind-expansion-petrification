using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// One enemy raid incident (IncidentWorker_RaidEnemy.TryExecuteWorker) opens
    /// one thread-local session. Finalizer always balances unbalanced exceptions.
    /// The parms reference is the session's raid context: only the final list
    /// returned for that same raid may ever reach the grant ledger.
    /// </summary>
    // TryExecuteWorker is protected; Harmony resolves the override by name.
    [HarmonyPatch(typeof(IncidentWorker_RaidEnemy), "TryExecuteWorker")]
    internal static class Patch_AsfrEnemyLanceRaidScope
    {
        [HarmonyPrefix]
        private static bool Prefix(IncidentParms parms, out bool __state)
        {
            __state = false;
            try
            {
                IncidentParms raidParms = parms;
                AsfrEnemyLanceRaidScope.Enter(
                    () => raidParms != null ? raidParms.points : float.NaN,
                    raidParms);
                __state = true;
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Enemy lance raid scope entry threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }

            return true;
        }

        [HarmonyFinalizer]
        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (__state)
            {
                try
                {
                    AsfrEnemyLanceRaidScope.Exit();
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Enemy lance raid scope exit threw: "
                        + ex.GetType().Name + ": " + ex.Message);
                }
            }

            return __exception;
        }
    }

    /// <summary>
    /// REWORK R2: the old global PawnApparelGenerator.GenerateStartingApparelFor
    /// postfix caught recursive world-relative Pawns and could consume a pirate
    /// raid's only grant off-map. We now wait until vanilla TryGenerateRaidInfo has
    /// produced the FINAL spawned-participant List&lt;Pawn&gt;, after
    /// AdjustedRaidPoints and arrival, and grant only to that list. debugTest
    /// calls are not real raids and never draw.
    /// </summary>
    [HarmonyPatch(typeof(IncidentWorker_Raid), "TryGenerateRaidInfo")]
    internal static class Patch_AsfrEnemyLanceRaidParticipants
    {
        [HarmonyPostfix]
        private static void Postfix(
            bool __result,
            IncidentParms parms,
            ref List<Pawn> pawns,
            bool debugTest)
        {
            if (!__result || debugTest)
            {
                return;
            }

            try
            {
                AsfrEnemySteelificationRuntime.GrantToRaidParticipants(parms, pawns);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Enemy lance final-participant postfix threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Vanilla TryGetAttackVerb always returns an available primary weapon first.
    /// For hostile lance carriers with an explicit valid target, or with a valid
    /// visible castable target found by the bounded battlefield probe, return the
    /// exact worn charged lance Verb. Every other state falls through untouched.
    /// </summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.TryGetAttackVerb))]
    internal static class Patch_AsfrEnemyLanceAiChooseVerb
    {
        [HarmonyPrefix]
        private static bool Prefix(
            Pawn __instance,
            Thing target,
            bool allowManualCastWeapons,
            bool allowTurrets,
            ref Verb __result)
        {
            if (!allowManualCastWeapons || __instance == null)
            {
                return true;
            }

            try
            {
                Verb lance;
                if (AsfrEnemySteelificationRuntime.TryChooseAiLanceVerb(__instance, target, out lance))
                {
                    __result = lance;
                    return false;
                }
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Enemy lance AI verb choice threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }

            return true;
        }
    }

    /// <summary>
    /// REWORK R2: CurrentEffectiveVerb passes target==null. Vanilla then uses the
    /// bearer's current effective verb/range for target scoring, so an eligible
    /// human could be missed whenever mindState.enemyTarget was a Warg, child,
    /// turret or mechanoid. When the carrier really has at least one currently
    /// visible/castable eligible target, restrict the vanilla target scan to those
    /// targets. With none, this prefix does nothing and the primary weapon remains
    /// fully in charge. Original caller validators are preserved by AND.
    /// </summary>
    [HarmonyPatch(typeof(AttackTargetFinder), nameof(AttackTargetFinder.BestAttackTarget))]
    internal static class Patch_AsfrEnemyLanceAiTargetScan
    {
        [HarmonyPrefix]
        private static void Prefix(IAttackTargetSearcher searcher, ref Predicate<Thing> validator)
        {
            try
            {
                AsfrEnemySteelificationRuntime.RestrictAiTargetScan(searcher, ref validator);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Enemy lance AI target-scan filter threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    internal static class AsfrEnemySteelificationRuntime
    {
        /// <summary>
        /// Thread-local recursion guard for the bounded vanilla target probe.
        /// While probing for caster P, TryGetAttackVerb(null) returns P's worn
        /// lance (so AttackTargetFinder uses the lance's real range/rules) without
        /// re-entering the probe. BestAttackTarget's filter prefix is skipped only
        /// for this nested probe and re-engages for the actual outer search.
        /// </summary>
        [ThreadStatic]
        private static int lanceTargetProbeDepth;

        [ThreadStatic]
        private static Pawn lanceTargetProbeCaster;

        internal static bool IsInsideLanceTargetProbe()
        {
            return lanceTargetProbeDepth > 0;
        }

        internal static bool IsInsideLanceTargetProbe(Pawn caster)
        {
            return lanceTargetProbeDepth > 0
                && caster != null
                && ReferenceEquals(lanceTargetProbeCaster, caster);
        }

        /// <summary>
        /// Only the actual List&lt;Pawn&gt; produced by vanilla TryGenerateRaidInfo
        /// for this same IncidentParms can be considered. World relatives that
        /// vanilla generates recursively while building Pawn bio/relations never
        /// enter this list and therefore cannot increment QualifiedCandidateCount,
        /// RollAttempts or GrantedCount. Faction equality is explicit even on the
        /// actual list; nonmatching/nonparticipant facts are also rejected by the
        /// pure rule.
        /// </summary>
        internal static void GrantToRaidParticipants(IncidentParms parms, List<Pawn> pawns)
        {
            AsfrEnemyLanceRaidSession session = AsfrEnemyLanceRaidScope.Current;
            if (session == null
                || session.Ledger == null
                || parms == null
                || pawns == null
                || pawns.Count == 0
                || !ReferenceEquals(session.RaidContext, parms))
            {
                return;
            }

            AsfrEnemyLanceRaidLedger ledger = session.Ledger;
            if (ledger.HasSettled || ledger.HasReservation)
            {
                return;
            }

            Faction raidFaction = parms.faction;
            if (raidFaction == null)
            {
                return;
            }

            ThingDef lanceDef = DefDatabase<ThingDef>.GetNamedSilentFail(
                AsfrSteelificationLanceRules.DefName);
            if (lanceDef == null || lanceDef.apparel == null)
            {
                return;
            }

            HashSet<int> seenPawnIds = new HashSet<int>();
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn pawn = pawns[i];
                if (pawn == null
                    || pawn.Faction != raidFaction
                    || !seenPawnIds.Add(pawn.thingIDNumber))
                {
                    continue;
                }

                bool alreadyWears = WearsSteelificationLance(pawn, lanceDef);
                bool canWear = !alreadyWears && CanWearNewLance(pawn, lanceDef);
                AsfrEnemyLanceCandidateInput input = BuildCandidateInput(
                    pawn,
                    session.ReadRaidPoints(),
                    alreadyWears,
                    canWear,
                    raidFaction,
                    true);

                AsfrEnemyLanceGrantOutcome outcome = ledger.ConsiderCandidate(input, () => Rand.Value);
                if (outcome != AsfrEnemyLanceGrantOutcome.GrantedReserved)
                {
                    if (ledger.HasSettled)
                    {
                        return;
                    }

                    continue;
                }

                bool worn = false;
                try
                {
                    worn = TryCreateAndWearNewLance(pawn, lanceDef);
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Enemy lance creation/wear threw for "
                        + (pawn.LabelShort ?? "?") + ": "
                        + ex.GetType().Name + ": " + ex.Message);
                    worn = WearsSteelificationLance(pawn, lanceDef);
                }

                if (!worn)
                {
                    // This raid already spent its single draw and won the reservation.
                    // A failed insertion is settled as no delivery; never give it to
                    // another participant or drop a replacement item.
                    ledger.AbandonReservedGrant();
                    return;
                }

                if (!ledger.CommitReservedGrant())
                {
                    Log.Error("[ASFR] Enemy lance was worn but its raid grant could not be committed.");
                }

                return;
            }
        }

        internal static bool TryChooseAiLanceVerb(Pawn caster, Thing passedTarget, out Verb lance)
        {
            lance = null;
            AsfrEnemyLanceAiInput input;
            Verb usableLance;
            if (!TryBuildCarrierInput(caster, out input, out usableLance))
            {
                return false;
            }

            // AttackTargetFinder is asking for the searcher's current effective
            // verb during our own bounded probe. Use that exact worn lance so the
            // probe evaluates the same 41.9-cell range and rules as the real cast.
            if (IsInsideLanceTargetProbe(caster))
            {
                lance = usableLance;
                return true;
            }

            if (passedTarget == null)
            {
                // Never stay locked to mindState.enemyTarget here: the vanilla
                // auto-attack scan asks with target==null and may currently hold
                // an animal/child/turret/mechanoid as its preferred target.
                input.AnyVisibleCastableEligibleTargetExists = HasUsableLanceTargetNow(caster, usableLance);
                if (!AsfrEnemyLanceAiRules.ShouldUseLanceForCurrentBattlefield(input))
                {
                    return false;
                }

                lance = usableLance;
                return true;
            }

            Pawn targetPawn = passedTarget as Pawn;
            if (targetPawn == null)
            {
                return false;
            }

            string unusedReason;
            bool targetEligible = AsfrSteelificationLanceRules.TryEvaluateLiveTarget(
                caster,
                new LocalTargetInfo(targetPawn),
                out unusedReason);
            bool targetHostile = GenHostility.HostileTo(caster, targetPawn);
            bool targetVisible = caster.Spawned
                && caster.Map != null
                && targetPawn.Spawned
                && targetPawn.Map == caster.Map
                && !InvisibilityUtility.IsPsychologicallyInvisible(targetPawn)
                && GenSight.LineOfSight(caster.Position, targetPawn.Position, caster.Map, true);
            bool canStartCastNow = usableLance.CanHitTarget(new LocalTargetInfo(targetPawn));

            input.HasTarget = true;
            input.TargetIsEligibleBySharedRule = targetEligible;
            input.TargetIsHostileToCaster = targetHostile;
            input.TargetIsVisible = targetVisible;
            input.TargetCanStartCastNow = canStartCastNow;

            if (!AsfrEnemyLanceAiRules.ShouldUseLance(input))
            {
                return false;
            }

            lance = usableLance;
            return true;
        }

        /// <summary>
        /// A real, currently castable eligible target must satisfy all material
        /// target rules and exact worn lance range/LOS. No role, work type, skill,
        /// relation or unique-doctor information is inspected.
        /// </summary>
        private static bool IsAiLanceTargetNow(Pawn caster, Pawn target, Verb usableLance)
        {
            if (caster == null || target == null || usableLance == null)
            {
                return false;
            }

            if (!GenHostility.HostileTo(caster, target))
            {
                return false;
            }

            string unusedReason;
            if (!AsfrSteelificationLanceRules.TryEvaluateLiveTarget(
                caster,
                new LocalTargetInfo(target),
                out unusedReason))
            {
                return false;
            }

            if (!caster.Spawned
                || caster.Map == null
                || !target.Spawned
                || target.Map != caster.Map
                || InvisibilityUtility.IsPsychologicallyInvisible(target)
                || !GenSight.LineOfSight(caster.Position, target.Position, caster.Map, true))
            {
                return false;
            }

            return usableLance.CanHitTarget(new LocalTargetInfo(target));
        }

        /// <summary>
        /// Ask vanilla's own BestAttackTarget (with the exact scan flags and range
        /// used by Wait_Combat.CheckForAutoAttack) whether at least one currently
        /// visible/castable eligible adult exists. The recursion guard lets the
        /// finder see the lance as the current Verb without re-entering this probe.
        /// </summary>
        private static bool HasUsableLanceTargetNow(Pawn caster, Verb usableLance)
        {
            if (caster == null || usableLance == null || IsInsideLanceTargetProbe())
            {
                return false;
            }

            lanceTargetProbeDepth++;
            lanceTargetProbeCaster = caster;
            try
            {
                Predicate<Thing> validator = delegate(Thing thing)
                {
                    return IsAiLanceTargetNow(caster, thing as Pawn, usableLance);
                };

                IAttackTarget found = AttackTargetFinder.BestAttackTarget(
                    caster,
                    (TargetScanFlags)291,
                    validator,
                    0f,
                    usableLance.EffectiveRange,
                    default(IntVec3),
                    float.MaxValue,
                    false,
                    false,
                    false,
                    false);
                return found != null;
            }
            finally
            {
                lanceTargetProbeDepth--;
                if (lanceTargetProbeDepth <= 0)
                {
                    lanceTargetProbeDepth = 0;
                    lanceTargetProbeCaster = null;
                }
            }
        }

        internal static void RestrictAiTargetScan(
            IAttackTargetSearcher searcher,
            ref Predicate<Thing> validator)
        {
            if (IsInsideLanceTargetProbe())
            {
                return;
            }

            Pawn caster = searcher as Pawn;
            if (caster == null)
            {
                return;
            }

            AsfrEnemyLanceAiInput carrierInput;
            Verb usableLance;
            if (!TryBuildCarrierInput(caster, out carrierInput, out usableLance))
            {
                return;
            }

            if (!HasUsableLanceTargetNow(caster, usableLance))
            {
                return;
            }

            Predicate<Thing> originalValidator = validator;
            validator = delegate(Thing thing)
            {
                if (originalValidator != null && !originalValidator(thing))
                {
                    return false;
                }

                return IsAiLanceTargetNow(caster, thing as Pawn, usableLance);
            };
        }

        /// <summary>
        /// Build the caster-only snapshot. Pure IsCarrierReady owns every state
        /// decision; no weapon-range or target preference is mixed in here.
        /// </summary>
        private static bool TryBuildCarrierInput(
            Pawn caster,
            out AsfrEnemyLanceAiInput input,
            out Verb usableLance)
        {
            input = new AsfrEnemyLanceAiInput();
            usableLance = null;
            if (caster == null)
            {
                return false;
            }

            Faction player = Faction.OfPlayerSilentFail;
            bool hostile = player != null
                && caster.Faction != null
                && caster.Faction != player
                && caster.Faction.HostileTo(player);
            if (!hostile || caster.IsPlayerControlled)
            {
                return false;
            }

            Apparel worn;
            int remainingCharges;
            Verb foundLance;
            bool wearsLance = TryGetWornLance(caster, out worn, out remainingCharges, out foundLance);
            input = new AsfrEnemyLanceAiInput
            {
                IsHostileToPlayer = hostile,
                IsPlayerControlled = caster.IsPlayerControlled,
                SpawnedOnMap = caster.Spawned && caster.Map != null,
                IsAlive = !caster.Dead && !caster.Destroyed,
                Downed = caster.Downed,
                InMentalState = caster.InMentalState,
                HasWornSteelificationLance = wearsLance,
                LanceHasCharge = remainingCharges > 0,
                HasUsableLanceVerb = foundLance != null,
                HasPrimaryWeapon = caster.equipment != null && caster.equipment.Primary != null
            };

            if (!AsfrEnemyLanceAiRules.IsCarrierReady(input))
            {
                return false;
            }

            usableLance = foundLance;
            return true;
        }

        private static AsfrEnemyLanceCandidateInput BuildCandidateInput(
            Pawn pawn,
            float raidPoints,
            bool alreadyWears,
            bool canWear,
            Faction raidFaction,
            bool isRaidParticipant)
        {
            Faction player = Faction.OfPlayerSilentFail;
            Faction faction = pawn.Faction;
            RaceProperties race = pawn.RaceProps;
            bool hostile = player != null
                && faction != null
                && faction != player
                && faction.HostileTo(player);

            return new AsfrEnemyLanceCandidateInput
            {
                RaidIncidentActive = AsfrEnemyLanceRaidScope.IsActive,
                RaidPoints = raidPoints,
                FactionMatchesRaid = raidFaction != null && faction == raidFaction,
                IsRaidParticipant = isRaidParticipant,
                HostileToPlayer = hostile,
                PlayerControlled = pawn.IsPlayerControlled,
                Humanlike = race != null && race.Humanlike,
                ToolUser = race != null && race.ToolUser,
                IsFlesh = race != null && race.IsFlesh,
                IsMechanoid = race != null && race.IsMechanoid,
                IsAnomalyEntity = race != null && race.IsAnomalyEntity,
                KindIsFighter = pawn.kindDef != null && pawn.kindDef.isFighter,
                FactionTechLevel = faction != null && faction.def != null
                    ? faction.def.techLevel
                    : TechLevel.Undefined,
                AlreadyWearsSteelificationLance = alreadyWears,
                BeltSlotCompatibleWithoutReplacement = canWear
            };
        }

        private static bool WearsSteelificationLance(Pawn pawn, ThingDef lanceDef)
        {
            if (pawn == null || pawn.apparel == null || lanceDef == null)
            {
                return false;
            }

            List<Apparel> worn = pawn.apparel.WornApparel;
            for (int i = 0; i < worn.Count; i++)
            {
                Apparel apparel = worn[i];
                if (apparel != null && !apparel.Destroyed && apparel.def == lanceDef)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Vanilla Wear(dropReplacedApparel:false) REMOVES an incompatible worn
        /// item. Therefore this preflight is mandatory both before the raid roll
        /// and again immediately before Wear; an incompatible Pawn never gets a
        /// lance, loses a belt, or drops anything.
        /// </summary>
        private static bool CanWearNewLance(Pawn pawn, ThingDef lanceDef)
        {
            if (pawn == null
                || pawn.apparel == null
                || lanceDef == null
                || lanceDef.apparel == null
                || pawn.RaceProps == null
                || pawn.RaceProps.body == null)
            {
                return false;
            }

            return ApparelUtility.HasPartsToWear(pawn, lanceDef)
                && lanceDef.apparel.PawnCanWear(pawn, false)
                && pawn.apparel.CanWearWithoutDroppingAnything(lanceDef);
        }

        private static bool TryCreateAndWearNewLance(Pawn pawn, ThingDef lanceDef)
        {
            if (pawn == null
                || lanceDef == null
                || WearsSteelificationLance(pawn, lanceDef)
                || !CanWearNewLance(pawn, lanceDef))
            {
                return false;
            }

            Apparel newLance = null;
            try
            {
                newLance = ThingMaker.MakeThing(lanceDef, null) as Apparel;
                if (newLance == null)
                {
                    return false;
                }

                // MakeThing is not expected to touch pawn.apparel, but re-check
                // immediately before the call that can replace/remove clothing.
                if (WearsSteelificationLance(pawn, lanceDef)
                    || !CanWearNewLance(pawn, lanceDef))
                {
                    DestroyUndeliveredLance(newLance);
                    return false;
                }

                pawn.apparel.Wear(newLance, false, false);
                bool worn = pawn.apparel.Wearing(newLance);
                if (!worn)
                {
                    DestroyUndeliveredLance(newLance);
                }

                return worn;
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Enemy lance creation/wear threw for "
                    + (pawn != null ? pawn.LabelShort : "?") + ": "
                    + ex.GetType().Name + ": " + ex.Message);
                if (pawn != null && pawn.apparel != null && newLance != null
                    && pawn.apparel.Wearing(newLance))
                {
                    return true;
                }

                DestroyUndeliveredLance(newLance);
                return false;
            }
        }

        private static void DestroyUndeliveredLance(Apparel lance)
        {
            if (lance == null || lance.Destroyed)
            {
                return;
            }

            try
            {
                // Never spawned, never dropped. This only cleans up the newly-made
                // object when vanilla Wear refused or failed to place it.
                lance.Destroy(DestroyMode.Vanish);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Enemy lance cleanup threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>
        /// Finds the exact worn steelification lance and its existing single-use
        /// Verb. Does not use FirstApparelVerb (which may select unrelated gear).
        /// </summary>
        private static bool TryGetWornLance(
            Pawn pawn,
            out Apparel worn,
            out int remainingCharges,
            out Verb usableVerb)
        {
            worn = null;
            remainingCharges = 0;
            usableVerb = null;
            if (pawn == null || pawn.apparel == null)
            {
                return false;
            }

            bool foundWornLance = false;
            List<Apparel> wornApparel = pawn.apparel.WornApparel;
            for (int i = 0; i < wornApparel.Count; i++)
            {
                Apparel apparel = wornApparel[i];
                if (apparel == null
                    || apparel.Destroyed
                    || apparel.def == null
                    || apparel.def.defName != AsfrSteelificationLanceRules.DefName)
                {
                    continue;
                }

                foundWornLance = true;
                CompApparelReloadable reloadable = apparel.TryGetComp<CompApparelReloadable>();
                int charges = reloadable != null ? reloadable.RemainingCharges : 0;
                if (charges > remainingCharges)
                {
                    remainingCharges = charges;
                }

                if (usableVerb != null || charges <= 0)
                {
                    continue;
                }

                CompApparelVerbOwner owner = apparel.TryGetComp<CompApparelVerbOwner>();
                List<Verb> verbs = owner != null ? owner.AllVerbs : null;
                if (verbs == null)
                {
                    continue;
                }

                for (int v = 0; v < verbs.Count; v++)
                {
                    Verb candidate = verbs[v];
                    if (candidate is Verb_AsfrSteelificationLance && candidate.Available())
                    {
                        worn = apparel;
                        usableVerb = candidate;
                        break;
                    }
                }
            }

            return foundWornLance;
        }
    }
}
