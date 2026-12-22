using System;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// One player-clicked request, frozen at the moment the person accepted it. A later
    /// change to the building's material picker only changes the next request; it never
    /// edits this object. The Job carries the integer sequence in job.count so an old job
    /// cannot work on a newer request after a withdrawal/retry.
    /// </summary>
    public sealed class AsfrRingRequest : IExposable
    {
        public string requestId = string.Empty;
        public int sequence = -1;
        public int requesterPawnId = -1;
        public string requesterNameSnapshot = string.Empty;
        public int ringThingId = -1;
        public int mapUniqueId = -1;
        public string materialDefName = string.Empty;
        public int createdTick = -1;
        public int workTicksDone;
        // R7 v2: one concrete footprint cell selected at request acceptance, then
        // reserved, walked to, saved, validated and used as the exact statue origin.
        public IntVec3 workCell = IntVec3.Invalid;
        public float consentJoyLevel;
        public string consentReasonKey = string.Empty;

        public float Progress01
        {
            get
            {
                if (workTicksDone <= 0)
                {
                    return 0f;
                }

                return Math.Min(1f, workTicksDone / (float)AsfrRingRules.OperationTicks);
            }
        }

        public bool MatchesJob(int carriedSequence, int jobRingThingId, Pawn requester)
        {
            return requester != null
                && sequence == carriedSequence
                && ringThingId == jobRingThingId
                && requester.thingIDNumber == requesterPawnId
                && AsfrRingRules.IsSupportedMaterial(materialDefName);
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref requestId, "MEASFR_RingRequest_Id", string.Empty);
            Scribe_Values.Look(ref sequence, "MEASFR_RingRequest_Sequence", -1);
            Scribe_Values.Look(ref requesterPawnId, "MEASFR_RingRequest_PawnId", -1);
            Scribe_Values.Look(ref requesterNameSnapshot, "MEASFR_RingRequest_PawnName", string.Empty);
            Scribe_Values.Look(ref ringThingId, "MEASFR_RingRequest_RingId", -1);
            Scribe_Values.Look(ref mapUniqueId, "MEASFR_RingRequest_MapId", -1);
            Scribe_Values.Look(ref materialDefName, "MEASFR_RingRequest_Material", string.Empty);
            Scribe_Values.Look(ref createdTick, "MEASFR_RingRequest_CreatedTick", -1);
            Scribe_Values.Look(ref workTicksDone, "MEASFR_RingRequest_WorkDone", 0);
            Scribe_Values.Look(ref workCell, "MEASFR_RingRequest_WorkCell", IntVec3.Invalid);
            Scribe_Values.Look(ref consentJoyLevel, "MEASFR_RingRequest_ConsentJoy", 0f);
            Scribe_Values.Look(ref consentReasonKey, "MEASFR_RingRequest_ConsentReason", string.Empty);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (string.IsNullOrEmpty(requestId))
                {
                    requestId = string.Empty;
                }

                if (string.IsNullOrEmpty(materialDefName))
                {
                    materialDefName = string.Empty;
                }

                workTicksDone = Math.Max(0, Math.Min(AsfrRingRules.OperationTicks, workTicksDone));
            }
        }
    }

    /// <summary>
    /// Persisted metadata for exactly one successful ring materialization. It is an
    /// external side table keyed by original Pawn ID + Statue UID + statue Thing ID,
    /// so it survives transport, caravans, world custody, minification and cold loads
    /// without putting a clock on the internal Pawn or the building.
    /// </summary>
    public sealed class AsfrTimedRecoveryRecord : IExposable
    {
        public string sourceRequestId = string.Empty;
        public int sourceThingId = -1;
        public int originalPawnId = -1;
        public string statueUid = string.Empty;
        public int statueThingId = -1;
        public string materialDefName = string.Empty;
        public int sealedTick = -1;
        public int dueTick = -1;
        public bool releaseStarted;
        public bool joyGranted;
        public int joyGrantedTick = -1;
        public string lastOutcome = string.Empty;

        public bool IsDue(int now)
        {
            return dueTick >= 0 && now >= dueTick;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref sourceRequestId, "MEASFR_Timed_SourceRequestId", string.Empty);
            Scribe_Values.Look(ref sourceThingId, "MEASFR_Timed_SourceThingId", -1);
            Scribe_Values.Look(ref originalPawnId, "MEASFR_Timed_OriginalPawnId", -1);
            Scribe_Values.Look(ref statueUid, "MEASFR_Timed_StatueUid", string.Empty);
            Scribe_Values.Look(ref statueThingId, "MEASFR_Timed_StatueThingId", -1);
            Scribe_Values.Look(ref materialDefName, "MEASFR_Timed_Material", string.Empty);
            Scribe_Values.Look(ref sealedTick, "MEASFR_Timed_SealedTick", -1);
            Scribe_Values.Look(ref dueTick, "MEASFR_Timed_DueTick", -1);
            Scribe_Values.Look(ref releaseStarted, "MEASFR_Timed_ReleaseStarted", false);
            Scribe_Values.Look(ref joyGranted, "MEASFR_Timed_JoyGranted", false);
            Scribe_Values.Look(ref joyGrantedTick, "MEASFR_Timed_JoyGrantedTick", -1);
            Scribe_Values.Look(ref lastOutcome, "MEASFR_Timed_LastOutcome", string.Empty);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (string.IsNullOrEmpty(sourceRequestId)) sourceRequestId = string.Empty;
                if (string.IsNullOrEmpty(statueUid)) statueUid = string.Empty;
                if (string.IsNullOrEmpty(materialDefName)) materialDefName = string.Empty;
                if (string.IsNullOrEmpty(lastOutcome)) lastOutcome = string.Empty;
            }
        }
    }

    public enum AsfrTimedRecoveryDecision
    {
        NotDue = 0,
        NoLongerValid = 1,
        WaitForSafeLanding = 2,
        RecoverNow = 3
    }

    public enum AsfrReclamationExpiryGate
    {
        Allow = 0,
        RefuseDueBeforeCommit = 1,
        AllowAlreadyCommitted = 2
    }

    /// <summary>
    /// Clock and priority rules share one implementation between production and offline
    /// checks. Never use the building, power or display stand as a clock.
    /// </summary>
    public static class AsfrTimedRecoveryRules
    {
        public static int ComputeDueTick(int sealedTick)
        {
            long due = (long)sealedTick + AsfrRingRules.RecoveryDurationTicks;
            if (sealedTick < 0 || due > int.MaxValue)
            {
                return -1;
            }

            return (int)due;
        }

        public static bool IsWellFormed(AsfrTimedRecoveryRecord record)
        {
            if (record == null)
            {
                return false;
            }

            return !string.IsNullOrEmpty(record.sourceRequestId)
                && record.sourceThingId > 0
                && record.originalPawnId >= 0
                && !string.IsNullOrEmpty(record.statueUid)
                && record.statueThingId > 0
                && AsfrRingRules.IsSupportedMaterial(record.materialDefName)
                && record.sealedTick >= 0
                && record.dueTick > record.sealedTick;
        }

        public static bool Identifies(
            AsfrTimedRecoveryRecord record,
            Thing_AsfrLivingStatue statue)
        {
            if (!IsWellFormed(record) || statue == null || statue.Destroyed || !statue.HasInnerPawn)
            {
                return false;
            }

            Pawn inner = statue.InnerPawn;
            return inner != null
                && !inner.Destroyed
                && inner.thingIDNumber == record.originalPawnId
                && statue.OriginalPawnId == record.originalPawnId
                && statue.thingIDNumber == record.statueThingId
                && string.Equals(statue.StatueUid, record.statueUid, StringComparison.Ordinal)
                && string.Equals(statue.StoredMaterialDefName, record.materialDefName, StringComparison.Ordinal);
        }

        public static AsfrTimedRecoveryDecision DecideDueAction(
            int nowTick,
            AsfrTimedRecoveryRecord record,
            bool statuePresent,
            bool innerSourceAlive,
            bool statueSpawnedOnMap,
            bool hasSafeLandingCell)
        {
            if (!IsWellFormed(record) || !statuePresent || !innerSourceAlive)
            {
                return AsfrTimedRecoveryDecision.NoLongerValid;
            }

            if (!record.IsDue(nowTick))
            {
                return AsfrTimedRecoveryDecision.NotDue;
            }

            if (!statueSpawnedOnMap || !hasSafeLandingCell)
            {
                return AsfrTimedRecoveryDecision.WaitForSafeLanding;
            }

            return AsfrTimedRecoveryDecision.RecoverNow;
        }

        /// <summary>
        /// A live DeathCommitting/reclamation attempt must stop at the absolute due
        /// tick even when the reclamation GameComponent is scheduled before the timed
        /// recovery component on that same tick. Proven death/DeathCommitted is never
        /// undone by this gate: only missing output may still be delivered.
        /// </summary>
        public static AsfrReclamationExpiryGate EvaluateReclamationGate(
            int nowTick,
            AsfrTimedRecoveryRecord activeTimer,
            bool alreadyDeadOrDeathCommitted)
        {
            if (alreadyDeadOrDeathCommitted)
            {
                return AsfrReclamationExpiryGate.AllowAlreadyCommitted;
            }

            if (activeTimer == null || !IsWellFormed(activeTimer) || !activeTimer.IsDue(nowTick))
            {
                return AsfrReclamationExpiryGate.Allow;
            }

            return AsfrReclamationExpiryGate.RefuseDueBeforeCommit;
        }

        /// <summary>
        /// R7 38-1R: the successful timed recovery promises a NET +0.50 to the
        /// original pawn's actual joy value (capped at the need's maximum), not a
        /// base gain that vanilla meditation boredom can shrink to +0.01. This
        /// helper is pure so 0.11->0.61 and 0.85->1.00 can be checked offline.
        /// Production writes the returned value to Need_Joy.CurLevel directly; it
        /// never calls GainJoy, never adds Meditative tolerance and never clears
        /// any other joy-kind boredom. Non-finite inputs fail safe without a gain.
        /// </summary>
        public static float ComputeNetJoyAfterRecovery(float currentLevel, float maximumLevel)
        {
            if (float.IsNaN(currentLevel) || float.IsNaN(maximumLevel))
            {
                return currentLevel;
            }

            float cap = maximumLevel;
            if (float.IsPositiveInfinity(cap) || cap > 1f)
            {
                cap = 1f;
            }

            if (cap <= 0f || float.IsNegativeInfinity(cap))
            {
                return float.IsNaN(currentLevel) ? currentLevel : 0f;
            }

            if (float.IsPositiveInfinity(currentLevel) || currentLevel >= cap)
            {
                return cap;
            }

            if (float.IsNegativeInfinity(currentLevel))
            {
                currentLevel = 0f;
            }

            double raised = (double)Math.Max(0f, currentLevel) + AsfrRingRules.RecoveryJoyAmount;
            return (float)Math.Min((double)cap, raised);
        }
    }
}
