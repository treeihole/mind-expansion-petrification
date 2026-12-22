using System;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Durable stages of the 39-1 rescue promise. This is deliberately separate from
    /// quest state, statue materialization and solidification recovery: the site/quest
    /// may end while the promise is still owed.
    /// </summary>
    public enum AsfrSosPromiseState
    {
        Registered = 0,
        SealQueued = 1,
        Entrusted = 2,
        Fulfilled = 3,
        SealFailed = 4,
        JoinFailed = 5
    }

    /// <summary>
    /// Identifiers and thresholds shared by the independent 39-1 quest variant.
    /// No vanilla DefName or vanilla Pawn candidate tag is reused for the new root part.
    /// </summary>
    public static class AsfrSosRules
    {
        public const string QuestScriptDefName = "MEASFR_OpportunitySite_SosRefugee";
        public const string SitePartDefName = "MEASFR_SosRefugee";
        public const string GenStepDefName = "MEASFR_SosRefugee";
        public const string SitePartTag = "MEASFR_SosRefugee";
        public const string SourceKey = "MEASFR_Source_SosRefugee";
        public const string MaterialDefName = "MEASFR_Marble";
        public const string RecordsSaveKey = "MEASFR_SosPromiseRecords";
        public const string LogPrefix = "[ASFR][SOS] ";

        public static bool IsTerminal(AsfrSosPromiseState state)
        {
            return state == AsfrSosPromiseState.Fulfilled
                || state == AsfrSosPromiseState.SealFailed
                || state == AsfrSosPromiseState.JoinFailed;
        }

        public static bool IsSealedStage(AsfrSosPromiseState state)
        {
            return state == AsfrSosPromiseState.SealQueued
                || state == AsfrSosPromiseState.Entrusted;
        }

        /// <summary>
        /// Pure truth table for the post-commit success gate. Only an alive, spawned,
        /// identity-exact released Pawn already in the ordinary injector recovery course,
        /// freed by a player-controlled colonist on the same map, may reach recruitment.
        /// A consumed vial, a preview reward or a rolled-back TryReleasePawn never
        /// satisfies all three inputs.
        /// </summary>
        public static bool CanSettleAfterOrdinaryUnseal(
            bool releasedAliveSpawnedIdentityMatched,
            bool recoveringFromSosSource,
            bool playerRescuerOnSameMap)
        {
            return releasedAliveSpawnedIdentityMatched
                && recoveringFromSosSource
                && playerRescuerOnSameMap;
        }

        public static bool ShouldSendJoinLetter(AsfrSosPromiseState state, int existingNoticeCount)
        {
            return state == AsfrSosPromiseState.Fulfilled && existingNoticeCount == 0;
        }
    }

    /// <summary>
    /// Metadata-only promise record. It stores the original Pawn ID and, once the
    /// original Pawn has been materialized, the existing statue UID. It never owns or
    /// deep-saves a Pawn, a statue, a copy of a relation, or an ASFR recovery timer.
    /// </summary>
    public sealed class AsfrSosPromiseRecord : IExposable
    {
        public int questId = -1;
        public int originalPawnId = -1;
        public string originalPawnNameSnapshot = string.Empty;
        public int originTile = -1;
        public int originMapUniqueId = -1;
        public string statueUid = string.Empty;
        public AsfrSosPromiseState state = AsfrSosPromiseState.Registered;
        public int registeredTick = -1;
        public int sealedTick = -1;
        public int materializedTick = -1;
        public int fulfilledTick = -1;
        public int fulfilledByPawnId = -1;
        public int sealAttempts;
        public int joinAttempts;
        public int joinNotificationCount;
        public string lastError = string.Empty;

        /// <summary>
        /// Binds the exactly materialized statue to a queued seal. Repeating the same
        /// binding is harmless; a different Pawn/UID or a terminal record is refused.
        /// </summary>
        public bool TryBindStatue(int originalPawnId, string materializedStatueUid, int tick)
        {
            if (originalPawnId < 0
                || materializedStatueUid == null
                || materializedStatueUid.Length == 0
                || this.originalPawnId != originalPawnId
                || !AsfrSosRules.IsSealedStage(state))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(statueUid)
                && !string.Equals(statueUid, materializedStatueUid, StringComparison.Ordinal))
            {
                return false;
            }

            if (state == AsfrSosPromiseState.Entrusted
                && string.Equals(statueUid, materializedStatueUid, StringComparison.Ordinal))
            {
                return true;
            }

            statueUid = materializedStatueUid;
            materializedTick = tick;
            state = AsfrSosPromiseState.Entrusted;
            return true;
        }

        /// <summary>
        /// The caller has already proved that the ordinary injector handoff committed
        /// (never on a rolled-back TryReleasePawn attempt). Matching is by original
        /// Pawn ID and existing statue UID; the display-name snapshot is never used.
        /// </summary>
        public bool MatchesUnsealSettlement(int releasedPawnId, string releasedStatueUid)
        {
            if (releasedPawnId < 0
                || releasedPawnId != originalPawnId
                || string.IsNullOrEmpty(releasedStatueUid))
            {
                return false;
            }

            if (state == AsfrSosPromiseState.Entrusted)
            {
                return string.Equals(statueUid, releasedStatueUid, StringComparison.Ordinal);
            }

            return state == AsfrSosPromiseState.SealQueued
                && (string.IsNullOrEmpty(statueUid)
                    || string.Equals(statueUid, releasedStatueUid, StringComparison.Ordinal));
        }

        public void MarkSealQueued(int tick, int mapUniqueId, int tile)
        {
            if (state != AsfrSosPromiseState.Registered)
            {
                return;
            }

            sealedTick = tick;
            originMapUniqueId = mapUniqueId;
            if (tile >= 0)
            {
                originTile = tile;
            }

            state = AsfrSosPromiseState.SealQueued;
            lastError = string.Empty;
        }

        public void MarkSealFailed(string error)
        {
            if (state != AsfrSosPromiseState.Registered
                && state != AsfrSosPromiseState.SealQueued)
            {
                return;
            }

            state = AsfrSosPromiseState.SealFailed;
            lastError = Short(error);
        }

        public void MarkJoinFailed(string error)
        {
            if (state != AsfrSosPromiseState.Entrusted)
            {
                return;
            }

            state = AsfrSosPromiseState.JoinFailed;
            lastError = Short(error);
        }

        public void MarkFulfilled(int rescuerPawnId, int tick)
        {
            if (state != AsfrSosPromiseState.Entrusted)
            {
                return;
            }

            state = AsfrSosPromiseState.Fulfilled;
            fulfilledTick = tick;
            fulfilledByPawnId = rescuerPawnId;
            lastError = string.Empty;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref questId, "questId", -1);
            Scribe_Values.Look(ref originalPawnId, "originalPawnId", -1);
            Scribe_Values.Look(ref originalPawnNameSnapshot, "originalPawnNameSnapshot", string.Empty);
            Scribe_Values.Look(ref originTile, "originTile", -1);
            Scribe_Values.Look(ref originMapUniqueId, "originMapUniqueId", -1);
            Scribe_Values.Look(ref statueUid, "statueUid", string.Empty);
            Scribe_Values.Look(ref state, "state", AsfrSosPromiseState.Registered);
            Scribe_Values.Look(ref registeredTick, "registeredTick", -1);
            Scribe_Values.Look(ref sealedTick, "sealedTick", -1);
            Scribe_Values.Look(ref materializedTick, "materializedTick", -1);
            Scribe_Values.Look(ref fulfilledTick, "fulfilledTick", -1);
            Scribe_Values.Look(ref fulfilledByPawnId, "fulfilledByPawnId", -1);
            Scribe_Values.Look(ref sealAttempts, "sealAttempts", 0);
            Scribe_Values.Look(ref joinAttempts, "joinAttempts", 0);
            Scribe_Values.Look(ref joinNotificationCount, "joinNotificationCount", 0);
            Scribe_Values.Look(ref lastError, "lastError", string.Empty);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (originalPawnNameSnapshot == null) originalPawnNameSnapshot = string.Empty;
                if (statueUid == null) statueUid = string.Empty;
                if (lastError == null) lastError = string.Empty;
                if (sealAttempts < 0) sealAttempts = 0;
                if (joinAttempts < 0) joinAttempts = 0;
                if (joinNotificationCount < 0) joinNotificationCount = 0;
            }
        }

        private static string Short(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Length <= 240 ? value : value.Substring(0, 240);
        }
    }
}
