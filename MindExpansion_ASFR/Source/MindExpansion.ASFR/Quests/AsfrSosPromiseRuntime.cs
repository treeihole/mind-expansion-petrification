using System;
using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Settlement bridge called by the single ordinary-injector success hook.
    /// All game-state checks are repeated here; this type never attempts release,
    /// rollback, consumption, healing or materialization.
    /// </summary>
    internal static class AsfrSosPromiseRuntime
    {
        internal static void NotifyOrdinaryUnsealSucceeded(
            Pawn releasedPawn,
            Pawn rescuer,
            string statueUid,
            int originalPawnId)
        {
            try
            {
                TrySettleAfterOrdinaryUnseal(releasedPawn, rescuer, statueUid, originalPawnId);
            }
            catch (Exception ex)
            {
                // Notification bookkeeping must never turn an already committed unseal
                // into a failed job, a second consumption or a rollback attempt.
                Log.Error(AsfrSosRules.LogPrefix + "settlement threw after ordinary unseal for pawn="
                    + originalPawnId + " statue=" + statueUid + ": "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }

        internal static bool TrySettleAfterOrdinaryUnseal(
            Pawn releasedPawn,
            Pawn rescuer,
            string statueUid,
            int originalPawnId)
        {
            if (releasedPawn == null || rescuer == null || originalPawnId < 0 || string.IsNullOrEmpty(statueUid))
            {
                return false;
            }

            bool releasedAliveSpawnedIdentityMatched = !releasedPawn.Destroyed
                && !releasedPawn.Dead
                && releasedPawn.thingIDNumber == originalPawnId
                && releasedPawn.Spawned
                && releasedPawn.Map != null;
            Hediff_AsfrSolidification recovery = null;
            bool recoveringFromSosSource = releasedAliveSpawnedIdentityMatched
                && AsfrApi.TryGet(releasedPawn, out recovery)
                && recovery != null
                && recovery.IsRecovering
                && string.Equals(recovery.SourceKey, AsfrSosRules.SourceKey, StringComparison.Ordinal);
            // Only a player-controlled colonist performing the already-committed ordinary
            // injector handoff counts. The ordinary recovery course must be the live
            // state on the exact released Pawn; a consumed vial alone is never evidence.
            bool playerRescuerOnSameMap = !rescuer.Destroyed
                && !rescuer.Dead
                && rescuer.IsColonistPlayerControlled
                && releasedPawn.Map != null
                && rescuer.Map == releasedPawn.Map;
            if (!AsfrSosRules.CanSettleAfterOrdinaryUnseal(
                    releasedAliveSpawnedIdentityMatched,
                    recoveringFromSosSource,
                    playerRescuerOnSameMap))
            {
                return false;
            }

            WorldComponent_AsfrSosPromise promises = WorldComponent_AsfrSosPromise.Current;
            if (promises == null)
            {
                Log.Error(AsfrSosRules.LogPrefix + "settlement ignored: promise world component missing.");
                return false;
            }

            AsfrSosPromiseRecord rec = promises.FindByOriginalPawnId(originalPawnId);
            if (rec == null)
            {
                // Ordinary ASFR statues/refugees have no record and are completely untouched.
                return false;
            }

            if (rec.state == AsfrSosPromiseState.Fulfilled)
            {
                Log.Message(AsfrSosRules.LogPrefix + "duplicate settlement ignored: quest=" + rec.questId
                    + " pawn=" + originalPawnId + " statue=" + statueUid + " alreadyFulfilledTick="
                    + rec.fulfilledTick);
                return false;
            }

            if (rec.state == AsfrSosPromiseState.SealFailed
                || rec.state == AsfrSosPromiseState.JoinFailed)
            {
                return false;
            }

            if (!rec.MatchesUnsealSettlement(originalPawnId, statueUid))
            {
                Log.Warning(AsfrSosRules.LogPrefix + "settlement ignored: identity mismatch quest="
                    + rec.questId + " recordedPawn=" + rec.originalPawnId + " releasedPawn=" + originalPawnId
                    + " recordedStatue=" + rec.statueUid + " releasedStatue=" + statueUid
                    + " state=" + rec.state);
                return false;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            // The lease only exists after TryReleasePawn succeeded and was not rolled back.
            // Normally the world component bound this earlier; this also covers a save/load
            // between successful materialization and the next reconciliation tick.
            if (rec.state == AsfrSosPromiseState.SealQueued)
            {
                if (!rec.TryBindStatue(originalPawnId, statueUid, now))
                {
                    return false;
                }
            }

            if (releasedPawn.Faction == Faction.OfPlayer
                && releasedPawn.IsColonist)
            {
                // A prior invocation already performed the irreversible native recruit but
                // was interrupted before persisting the terminal state. Confirm, do not
                // recruit a second time, and emit the notice at most once.
                rec.MarkFulfilled(rescuer.thingIDNumber, now);
                NotifyJoinedOnce(rec, releasedPawn);
                Log.Message(AsfrSosRules.LogPrefix + "already colonist confirmed: quest=" + rec.questId
                    + " pawn=" + originalPawnId + " rescuer=" + rescuer.thingIDNumber + " tick=" + now);
                return true;
            }

            rec.joinAttempts++;
            try
            {
                // Vanilla rescue/recruit helper: unlocks apparel, clears guest status,
                // sets the player faction and ownership, and applies title/mood effects.
                // sendLetter=false suppresses its generic prisoner-recruit letter; this
                // variant emits exactly one accurate promise notice after verification.
                InteractionWorker_RecruitAttempt.DoRecruit(rescuer, releasedPawn, false);
            }
            catch (Exception ex)
            {
                rec.MarkJoinFailed("RecruitException:" + ex.GetType().Name);
                Log.Error(AsfrSosRules.LogPrefix + "vanilla recruitment threw after successful unseal: quest="
                    + rec.questId + " pawn=" + originalPawnId + " statue=" + statueUid + ": "
                    + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            if (releasedPawn.Faction != Faction.OfPlayer
                || !releasedPawn.IsColonist)
            {
                rec.MarkJoinFailed("RecruitDidNotJoinPlayerFaction");
                Log.Error(AsfrSosRules.LogPrefix + "vanilla recruitment did not join the player: quest="
                    + rec.questId + " pawn=" + originalPawnId + " statue=" + statueUid
                    + " faction=" + (releasedPawn.Faction != null ? releasedPawn.Faction.Name : "null"));
                return false;
            }

            rec.MarkFulfilled(rescuer.thingIDNumber, now);
            NotifyJoinedOnce(rec, releasedPawn);
            Log.Message(AsfrSosRules.LogPrefix + "fulfilled quest=" + rec.questId
                + " pawn=" + originalPawnId + " statue=" + statueUid
                + " rescuer=" + rescuer.thingIDNumber + " tick=" + now
                + " notifications=" + rec.joinNotificationCount);
            return true;
        }

        private static void NotifyJoinedOnce(AsfrSosPromiseRecord rec, Pawn releasedPawn)
        {
            if (rec == null
                || releasedPawn == null
                || !AsfrSosRules.ShouldSendJoinLetter(rec.state, rec.joinNotificationCount))
            {
                return;
            }

            try
            {
                if (Find.LetterStack == null)
                {
                    return;
                }

                string label = MindExpansionText.T(
                    "MEASFR_Sos_JoinLetterLabel",
                    releasedPawn.LabelShort);
                string text = MindExpansionText.T(
                    "MEASFR_Sos_JoinLetterText",
                    releasedPawn.LabelShort);
                Find.LetterStack.ReceiveLetter(
                    label,
                    text,
                    LetterDefOf.PositiveEvent,
                    releasedPawn,
                    null,
                    null,
                    null,
                    null,
                    0,
                    false);
                rec.joinNotificationCount = 1;
            }
            catch (Exception ex)
            {
                // The record is already terminal; never retry the irreversible recruit.
                Log.Error(AsfrSosRules.LogPrefix + "join notice failed after fulfilled promise quest="
                    + rec.questId + " pawn=" + rec.originalPawnId + ": "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
