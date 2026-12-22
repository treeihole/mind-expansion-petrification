using System;
using MindExpansion;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Small, side-effect-free decisions for M3.4 38-0R. Kept public so the host logic check
    /// can exercise the complete truth table without starting RimWorld.
    /// </summary>
    public static class AsfrM380RPolicy
    {
        public static bool IsConfirmedHostileTheft(
            bool carrierActuallyHoldsStatue,
            bool carrierHostileToPlayer,
            bool persistedOrActiveCarryEvidence,
            bool currentStealJobTargetsStatue)
        {
            return carrierActuallyHoldsStatue
                && carrierHostileToPlayer
                && (persistedOrActiveCarryEvidence || currentStealJobTargetsStatue);
        }

        public static bool ShouldDivertExitToCustody(
            bool wouldTakeCaravanBranch,
            bool carriedNonPawnWouldVanish,
            bool confirmedHostileTheft)
        {
            return !wouldTakeCaravanBranch
                && carriedNonPawnWouldVanish
                && confirmedHostileTheft;
        }

        /// <summary>
        /// A deferred materialization may only be queued when the current owner chain can
        /// actually yield a map cell. World pawns, caravans, transport holders and old
        /// shell-less stragglers are deliberately not materializable in place.
        /// </summary>
        public static bool HasViableMaterializationSite(
            bool spawnedOnMap,
            bool carriedBySpawnedPawn,
            bool onSpawnedDisplayStand)
        {
            return spawnedOnMap || carriedBySpawnedPawn || onSpawnedDisplayStand;
        }

        public static bool ShouldContinueExitAfterFailedTransfer(
            bool alreadySafeInCustody,
            bool restoredOnOriginMap)
        {
            return alreadySafeInCustody || restoredOnOriginMap;
        }
    }

    /// <summary>
    /// M3.4 38-0R: before vanilla Pawn.ExitMap destroys a stolen living statue with
    /// Destroy(Vanish), move that exact shell (and its sole inner Pawn) into the existing
    /// WorldComponent_AsfrCustody. This is deliberately a terminal-state guard, not a general
    /// carrying or Destroy interceptor. Friendly pawns, real caravan exits and ordinary
    /// temporary pickups keep their vanilla behavior.
    /// </summary>
    internal static class AsfrM380RExitCustodyGuard
    {
        internal const string DestinationTag = "M38-0R:VanillaExitMap";

        /// <summary>Test-only failure injection; always null in normal play.</summary>
        internal static Func<Thing_AsfrLivingStatue, Pawn, bool> FallbackDropGateHook { get; set; }

        // Read-only diagnostics for the isolated runner. They are not persistence or gameplay state.
        internal static int DivertedToCustodyCount { get; private set; }
        internal static int FallbackRestoredCount { get; private set; }
        internal static int ExitCanceledCount { get; private set; }

        internal static void ResetTransientState()
        {
            FallbackDropGateHook = null;
            DivertedToCustodyCount = 0;
            FallbackRestoredCount = 0;
            ExitCanceledCount = 0;
        }

        internal static bool IsHostileCarrier(Pawn carrier)
        {
            if (carrier == null || carrier.Faction == null)
            {
                return false;
            }

            Faction player = Faction.OfPlayerSilentFail;
            return player != null
                && carrier.Faction != player
                && carrier.Faction.HostileTo(player);
        }

        /// <summary>
        /// Called after a real ownership hook established that this exact Pawn is the direct
        /// carrier. A hostile carrier marker survives later job changes and save/reload; a
        /// drop or a different holder clears it before any new pickup is classified.
        /// </summary>
        internal static void ObserveCarryOwnership(
            Thing_AsfrLivingStatue statue,
            AsfrStatueCarryLedger ledger,
            Pawn holder,
            int now)
        {
            if (statue == null || statue.Destroyed || ledger == null)
            {
                return;
            }

            bool sameConfirmed = holder != null
                && ledger.confirmedTheftCarrierThingId == holder.thingIDNumber
                && !string.IsNullOrEmpty(ledger.confirmedTheftBasis);
            if (sameConfirmed)
            {
                return;
            }

            ledger.ClearConfirmedTheftCarryEvidence();
            if (holder == null || !IsHostileCarrier(holder))
            {
                return;
            }

            ledger.confirmedTheftCarrierThingId = holder.thingIDNumber;
            ledger.confirmedTheftBasis = "HostileCarrierActuallyHolding";
            ledger.confirmedTheftTick = now;
        }

        /// <summary>
        /// Existing carrier-exit observation runs before the original method as well. Record
        /// the hostile actual-carrier fact here so patch ordering cannot erase the evidence.
        /// </summary>
        internal static void ObserveCarrierLeavingMap(
            Pawn carrier,
            Thing_AsfrLivingStatue statue,
            int now)
        {
            if (carrier == null
                || statue == null
                || statue.Destroyed
                || carrier.carryTracker == null
                || !ReferenceEquals(carrier.carryTracker.CarriedThing, statue)
                || !IsHostileCarrier(carrier))
            {
                return;
            }

            AsfrStatueCarryLedger ledger = statue.CarryLedger;
            ledger.confirmedTheftCarrierThingId = carrier.thingIDNumber;
            ledger.confirmedTheftBasis = "HostileCarrierLeavingMapWithStatue";
            ledger.confirmedTheftTick = now;
        }

        private static bool IsConfirmedHostileTheftAtExit(
            Pawn carrier,
            Thing_AsfrLivingStatue statue)
        {
            if (carrier == null || statue == null || statue.Destroyed)
            {
                return false;
            }

            bool actualCarry = carrier.carryTracker != null
                && ReferenceEquals(carrier.carryTracker.CarriedThing, statue);
            AsfrStatueCarryLedger ledger = statue.CarryLedger;
            bool persisted = ledger.confirmedTheftCarrierThingId == carrier.thingIDNumber
                && !string.IsNullOrEmpty(ledger.confirmedTheftBasis);
            bool activeEpisode = ledger.ongoing != null
                && ledger.ongoing.active
                && ledger.ongoing.holderThingId == carrier.thingIDNumber;
            Job job = carrier.CurJob;
            bool currentSteal = job != null
                && job.def == JobDefOf.Steal
                && job.targetA.Thing == statue;

            return AsfrM380RPolicy.IsConfirmedHostileTheft(
                actualCarry,
                IsHostileCarrier(carrier),
                persisted || activeEpisode,
                currentSteal);
        }

        /// <summary>
        /// Returns true when the original Pawn.ExitMap should continue unchanged. The only
        /// false result is the last-resort no-safe-drop case, where running vanilla would
        /// destroy an artifact whose custody transfer never completed.
        /// </summary>
        internal static bool BeforeExitMap(Pawn carrier, bool allowedToJoinOrCreateCaravan)
        {
            if (carrier == null || Scribe.mode != LoadSaveMode.Inactive)
            {
                return true;
            }

            Thing_AsfrLivingStatue statue = carrier.carryTracker != null
                ? carrier.carryTracker.CarriedThing as Thing_AsfrLivingStatue
                : null;
            if (statue == null || statue.Destroyed)
            {
                return true;
            }

            bool caravanBranch = allowedToJoinOrCreateCaravan
                && CaravanExitMapUtility.CanExitMapAndJoinOrCreateCaravanNow(carrier);
            bool confirmedTheft = IsConfirmedHostileTheftAtExit(carrier, statue);
            if (!AsfrM380RPolicy.ShouldDivertExitToCustody(caravanBranch, true, confirmedTheft))
            {
                return true;
            }

            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            string uid = statue.StatueUid ?? string.Empty;
            if (custody != null && custody.IsInOffMapCustody(uid))
            {
                return true;
            }

            string failReason = "CustodyUnavailable";
            if (custody != null)
            {
                try
                {
                    if (custody.TryDepartToOffMapCustody(statue, DestinationTag, out failReason))
                    {
                        DivertedToCustodyCount++;
                        Log.Message("[ASFR] 38-0R: moved stolen statue " + uid
                            + " (ThingID=" + statue.thingIDNumber + ", PawnID=" + statue.OriginalPawnId
                            + ") into off-map custody before Pawn.ExitMap Vanish.");
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    if (custody.IsInOffMapCustody(uid))
                    {
                        DivertedToCustodyCount++;
                        Log.Warning("[ASFR] 38-0R: custody transfer reported " + ex.GetType().Name
                            + " after the statue was already safe in custody for " + uid + ".");
                        return true;
                    }

                    failReason = ex.GetType().Name;
                }
            }

            if (custody != null && custody.IsInOffMapCustody(uid))
            {
                return true;
            }

            return RestoreOrCancelExit(carrier, statue, failReason);
        }

        private static bool RestoreOrCancelExit(
            Pawn carrier,
            Thing_AsfrLivingStatue statue,
            string transferFailure)
        {
            string restoreReason;
            bool restored = TryRestoreCarriedStatueToOriginMap(carrier, statue, out restoreReason);
            if (AsfrM380RPolicy.ShouldContinueExitAfterFailedTransfer(false, restored))
            {
                FallbackRestoredCount++;
                Log.Warning("[ASFR] 38-0R: custody transfer failed for " + statue.StatueUid
                    + " (" + transferFailure + "); restored the exact statue to its origin map"
                    + " (" + restoreReason + ") before ExitMap continued.");
                return true;
            }

            ExitCanceledCount++;
            Log.Error("[ASFR] 38-0R: custody transfer failed for " + statue.StatueUid
                + " (" + transferFailure + ") and no safe origin-map drop was possible ("
                + restoreReason + "). Pawn.ExitMap was canceled to avoid Destroy(Vanish).");
            return false;
        }

        internal static bool TryRestoreCarriedStatueToOriginMap(
            Pawn carrier,
            Thing_AsfrLivingStatue statue,
            out string failReason)
        {
            failReason = string.Empty;
            if (carrier == null || statue == null)
            {
                failReason = "MissingCarrierOrStatue";
                return false;
            }

            Map originMap = carrier.Map;
            IntVec3 originCell = carrier.Position;
            if (originMap == null || !originCell.InBounds(originMap))
            {
                failReason = "NoOriginMapCell";
                return false;
            }

            if (statue.Destroyed)
            {
                failReason = "StatueAlreadyDestroyed";
                return false;
            }

            if (carrier.carryTracker == null
                || !ReferenceEquals(carrier.carryTracker.CarriedThing, statue))
            {
                if (statue.Spawned && statue.Map == originMap && statue.HasInnerPawn)
                {
                    return true;
                }

                failReason = "StatueNotDirectlyCarried";
                return false;
            }

            if (FallbackDropGateHook != null && !FallbackDropGateHook(statue, carrier))
            {
                failReason = "FallbackDropGateBlocked";
                return false;
            }

            Thing dropped = null;
            carrier.carryTracker.TryDropCarriedThing(originCell, ThingPlaceMode.Near, out dropped);
            if (IsSafeOriginMapDrop(dropped, statue, originMap))
            {
                return true;
            }

            if (ReferenceEquals(carrier.carryTracker.CarriedThing, statue))
            {
                int count = GenRadial.NumCellsInRadius(12f);
                for (int i = 0; i < count; i++)
                {
                    IntVec3 cell = originCell + GenRadial.RadialPattern[i];
                    if (!cell.InBounds(originMap)
                        || !cell.Walkable(originMap)
                        || cell.Fogged(originMap)
                        || cell.GetEdifice(originMap) != null)
                    {
                        continue;
                    }

                    Thing directDropped;
                    if (carrier.carryTracker.TryDropCarriedThing(
                            cell, ThingPlaceMode.Direct, out directDropped)
                        && IsSafeOriginMapDrop(directDropped, statue, originMap))
                    {
                        return true;
                    }
                }
            }

            failReason = "NoSafeDropOnOriginMap";
            return false;
        }

        private static bool IsSafeOriginMapDrop(
            Thing dropped,
            Thing_AsfrLivingStatue statue,
            Map originMap)
        {
            return ReferenceEquals(dropped, statue)
                && statue != null
                && !statue.Destroyed
                && statue.Spawned
                && statue.Map == originMap
                && statue.HasInnerPawn;
        }
    }
}
