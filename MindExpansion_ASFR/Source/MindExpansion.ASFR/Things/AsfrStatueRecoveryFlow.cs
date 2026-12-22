using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    internal enum AsfrRecoveryLeaseFailure
    {
        None = 0,
        BadArguments = 1,
        SnapshotFailed = 2,
        PrepareRejected = 3,
        ReleaseFailed = 4,
        IdentityMismatch = 5
    }

    /// <summary>
    /// Minimal transactional bundle shared by ordinary antidote unsealing and timed
    /// automatic recovery. It performs the B11 snapshot/prepare and the 34 TryReleasePawn
    /// (including display-stand unbind only after a verified drop). The caller decides
    /// whether an antidote course starts or the timed completion path is used, and can
    /// roll back to the exact same statue/stand before recovery is committed.
    /// </summary>
    internal sealed class AsfrRecoveryLease
    {
        public Thing_AsfrLivingStatue statue;
        public Pawn originalPawn;
        public string statueUid = string.Empty;
        public Comp_AsfrSocialExperience social;
        public AsfrStatuePendingExperienceSummary snapshot;
        public bool handoffPrepared;
        public Pawn releasedPawn;
        public Building_AsfrDisplayStand previousStand;
        public Pawn rescuer;
    }

    internal static class AsfrStatueRecoveryFlow
    {
        internal static bool TryFindLandingCell(IntVec3 origin, Map map, out IntVec3 result)
        {
            result = IntVec3.Invalid;
            if (map == null || !origin.InBounds(map))
            {
                return false;
            }

            if (origin.Standable(map) && !origin.Fogged(map))
            {
                result = origin;
                return true;
            }

            int radial = GenRadial.NumCellsInRadius(2.9f);
            for (int i = 1; i < radial; i++)
            {
                IntVec3 c = origin + GenRadial.RadialPattern[i];
                if (c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && c.GetEdifice(map) == null)
                {
                    result = c;
                    return true;
                }
            }

            return false;
        }

        internal static bool TryAcquireLease(
            Thing_AsfrLivingStatue statue,
            Pawn rescuer,
            IntVec3 dropCell,
            Map map,
            out AsfrRecoveryLease lease,
            out AsfrRecoveryLeaseFailure failure,
            out string detail)
        {
            lease = null;
            failure = AsfrRecoveryLeaseFailure.None;
            detail = null;
            if (statue == null
                || map == null
                || !dropCell.InBounds(map)
                || !statue.Spawned
                || statue.Map != map
                || !statue.HasInnerPawn)
            {
                failure = AsfrRecoveryLeaseFailure.BadArguments;
                return false;
            }

            Pawn originalPawn = statue.InnerPawn;
            string uid = statue.StatueUid;
            int originalPawnId = statue.OriginalPawnId;
            Comp_AsfrSocialExperience social = originalPawn != null
                ? originalPawn.GetComp<Comp_AsfrSocialExperience>()
                : null;

            AsfrStatuePendingExperienceSummary handoffSnapshot;
            try
            {
                handoffSnapshot = statue.SnapshotPendingExperience();
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR] Statue pending experience snapshot failed before release; recovery refused: "
                    + ex.GetType().Name + ": " + ex.Message);
                failure = AsfrRecoveryLeaseFailure.SnapshotFailed;
                detail = ex.GetType().Name;
                return false;
            }

            bool handoffPrepared = false;
            if (handoffSnapshot != null && handoffSnapshot.HasAny)
            {
                if (social == null
                    || originalPawn == null
                    || originalPawn.thingIDNumber != originalPawnId
                    || string.IsNullOrEmpty(uid))
                {
                    Log.Warning("[ASFR] Statue pending experience has no safe receiver; recovery refused with zero consumption: uid="
                        + uid + " pawn=" + originalPawnId);
                    failure = AsfrRecoveryLeaseFailure.PrepareRejected;
                    detail = "noSafeReceiver";
                    return false;
                }

                AsfrHandoffPrepareResult prepareResult;
                string rejectReason;
                bool prepared;
                try
                {
                    prepared = social.TryPrepareStatuePendingHandoff(
                        uid,
                        originalPawnId,
                        handoffSnapshot,
                        rescuer,
                        out prepareResult,
                        out rejectReason);
                }
                catch (Exception ex)
                {
                    prepareResult = AsfrHandoffPrepareResult.Rejected;
                    rejectReason = "prepareException:" + ex.GetType().Name;
                    prepared = false;
                }

                if (!prepared && prepareResult != AsfrHandoffPrepareResult.AlreadySettled)
                {
                    // Prepare refused (or threw before reserving). A possible pre-existing
                    // Prepared same-key record belongs to an earlier attempt and stays intact.
                    Log.Warning("[ASFR] Statue pending experience cannot be stored safely (" + rejectReason
                        + "); recovery refused with zero consumption: uid=" + uid + " pawn=" + originalPawnId);
                    failure = AsfrRecoveryLeaseFailure.PrepareRejected;
                    detail = rejectReason;
                    return false;
                }

                handoffPrepared = prepared;
            }

            Pawn released = null;
            Building_AsfrDisplayStand previousStand = null;
            bool releasedOk;
            try
            {
                releasedOk = statue.TryReleasePawn(dropCell, map, out released, out previousStand);
            }
            catch (Exception ex)
            {
                if (handoffPrepared)
                {
                    try
                    {
                        social.CancelPreparedStatuePendingHandoff(uid, originalPawnId);
                    }
                    catch (Exception cancelError)
                    {
                        Log.Error("[ASFR] Failed to cancel prepared statue handoff after release exception: "
                            + cancelError.GetType().Name + ": " + cancelError.Message);
                    }
                }

                Log.Error("[ASFR] Statue release threw; recovery refused: "
                    + ex.GetType().Name + ": " + ex.Message);
                failure = AsfrRecoveryLeaseFailure.ReleaseFailed;
                detail = ex.GetType().Name;
                return false;
            }

            if (!releasedOk || released == null || !released.Spawned)
            {
                if (handoffPrepared)
                {
                    try
                    {
                        social.CancelPreparedStatuePendingHandoff(uid, originalPawnId);
                    }
                    catch (Exception cancelError)
                    {
                        Log.Error("[ASFR] Failed to cancel prepared statue handoff after release refusal: "
                            + cancelError.GetType().Name + ": " + cancelError.Message);
                    }
                }

                failure = AsfrRecoveryLeaseFailure.ReleaseFailed;
                return false;
            }

            if (released.Map != map
                || released.thingIDNumber != originalPawnId
                || !ReferenceEquals(released, originalPawn))
            {
                failure = AsfrRecoveryLeaseFailure.IdentityMismatch;
                return false;
            }

            lease = new AsfrRecoveryLease
            {
                statue = statue,
                originalPawn = originalPawn,
                statueUid = uid,
                social = social,
                snapshot = handoffSnapshot,
                handoffPrepared = handoffPrepared,
                releasedPawn = released,
                previousStand = previousStand,
                rescuer = rescuer
            };
            return true;
        }

        /// <summary>
        /// Reversible rollback used only when recovery did not start. Cancels only this
        /// attempt's Prepared handoff reservation and puts the exact released Pawn back
        /// into the same statue, restoring a previous display-stand link when applicable.
        /// </summary>
        internal static void RollbackAfterFailedRecoveryStart(AsfrRecoveryLease lease)
        {
            if (lease == null || lease.statue == null || lease.releasedPawn == null)
            {
                return;
            }

            if (lease.handoffPrepared && lease.social != null)
            {
                try
                {
                    lease.social.CancelPreparedStatuePendingHandoff(
                        lease.statueUid,
                        lease.originalPawn.thingIDNumber);
                }
                catch (Exception cancelError)
                {
                    Log.Error("[ASFR] Failed to cancel prepared statue handoff after recovery refusal: "
                        + cancelError.GetType().Name + ": " + cancelError.Message);
                }
            }

            lease.statue.TryReabsorbAfterFailedUnseal(lease.releasedPawn, lease.previousStand);
        }

        /// <summary>
        /// Called only after physical success was already achieved. Confirms/repairs the
        /// independent snapshot on the released Pawn and advances the existing B11
        /// staged settlement; a failure here never rolls back or repeats the physical
        /// release. The prepared handoff's own tick self-heal continues if needed.
        /// </summary>
        internal static void CompleteHandoffAfterPhysicalSuccess(AsfrRecoveryLease lease)
        {
            if (lease == null
                || !lease.handoffPrepared
                || lease.social == null
                || lease.releasedPawn == null
                || lease.originalPawn == null)
            {
                return;
            }

            int pawnId = lease.originalPawn.thingIDNumber;
            bool confirmed = false;
            try
            {
                confirmed = lease.social.ConfirmStatuePendingHandoff(lease.statueUid, pawnId);
            }
            catch (Exception confirmError)
            {
                Log.Error("[ASFR] Statue pending handoff confirm failed (record kept on Pawn): "
                    + confirmError.GetType().Name + ": " + confirmError.Message);
            }

            string ensureReason = "none";
            if (!confirmed)
            {
                try
                {
                    confirmed = lease.social.EnsureStatuePendingHandoffAfterPhysicalSuccess(
                        lease.statueUid,
                        pawnId,
                        lease.snapshot,
                        lease.rescuer,
                        out ensureReason);
                }
                catch (Exception recoverError)
                {
                    ensureReason = "exception:" + recoverError.GetType().Name;
                    Log.Error("[ASFR] Statue pending handoff confirm recovery failed: "
                        + recoverError.GetType().Name + ": " + recoverError.Message);
                }
            }

            if (confirmed)
            {
                try
                {
                    lease.social.AdvanceStatuePendingHandoff(lease.statueUid, pawnId);
                }
                catch (Exception handoffError)
                {
                    Log.Error("[ASFR] Statue pending experience handoff failed and is deferred on the released Pawn: "
                        + handoffError.GetType().Name + ": " + handoffError.Message);
                }
            }
            else
            {
                Log.Error("[ASFR] Statue pending handoff could not be confirmed after physical success (reason="
                    + ensureReason + "); released Pawn tick self-heal will continue: uid="
                    + lease.statueUid + " pawn=" + pawnId);
            }
        }
    }
}
