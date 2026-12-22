using System;
using System.Collections.Generic;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Per-item progress of the ASFR psychological handoff of one statue pending ledger.
    /// Every item is explicitly either pending, done, not needed for this handoff, or
    /// superseded by a newer unrelated impression. "Not needed" and "not written yet" are
    /// deliberately different values.
    /// </summary>
    public static class AsfrHandoffItemState
    {
        public const int Pending = 0;
        public const int Done = 1;
        public const int NotNeeded = 2;
        public const int Superseded = 3;
        /// <summary>Dependency (actor) did not become available within the bounded wait.
        /// The item can never be written; the record is kept as a terminal diagnostic and
        /// the other independent items (e.g. rescuer impression) are still written.</summary>
        public const int Unavailable = 4;
    }

    public static class AsfrHandoffPhase
    {
        /// <summary>Snapshot reserved before physical release; cancelled on any rollback.</summary>
        public const int Prepared = 0;
        /// <summary>Physical release + recovery start confirmed; psychological steps may run.</summary>
        public const int Active = 1;
        /// <summary>Every needed item is Done / NotNeeded / Superseded.</summary>
        public const int Completed = 2;
        /// <summary>Permanent refusal or retry budget exhausted; record kept diagnostically.</summary>
        public const int Failed = 3;
    }

    public static class AsfrHandoffCoreState
    {
        public const int Pending = 0;
        public const int Applied = 1;
        /// <summary>Core already held this exact dedupe key (committed earlier); not replayed.</summary>
        public const int AlreadySettled = 2;
        /// <summary>Core permanently rejected (eligibility / request validation).</summary>
        public const int Rejected = 3;
        /// <summary>No perceptible evidence exists, so no Core request is owed.
        /// Distinct from Rejected: independent items (e.g. rescuer) still run.</summary>
        public const int NotNeeded = 4;
    }

    public static class AsfrHandoffFeedbackState
    {
        public const int Pending = 0;
        public const int Queued = 1;
        public const int NotNeeded = 2;
    }

    /// <summary>Inputs and progress of one ASFR social impression derived from the handoff.</summary>
    public sealed class AsfrStatueHandoffImpression : IExposable
    {
        public int state = AsfrHandoffItemState.NotNeeded;
        public int role = (int)AsfrImpressionRole.Unknown;
        public int sourceKind = (int)AsfrVisitKind.Admire;
        public int locationRisk = (int)AsfrEvidenceState.Unknown;
        public int exposureKnowledge = (int)AsfrExposureKnowledge.Unknown;
        public int actualThirdPartyWitness = (int)AsfrEvidenceState.Unknown;
        public string locationRoleDefName = string.Empty;
        public int actorThingId = -1;
        public string actorLabel = string.Empty;
        public int attitude;
        public float weightFactor = 1f;
        public string reasonKey = string.Empty;
        public bool evaluated;
        public int appliedTick = -1;

        public void ExposeData()
        {
            Scribe_Values.Look(ref state, "state", AsfrHandoffItemState.NotNeeded);
            Scribe_Values.Look(ref role, "role", (int)AsfrImpressionRole.Unknown);
            Scribe_Values.Look(ref sourceKind, "sourceKind", (int)AsfrVisitKind.Admire);
            Scribe_Values.Look(ref locationRisk, "locationRisk", (int)AsfrEvidenceState.Unknown);
            Scribe_Values.Look(ref exposureKnowledge, "exposureKnowledge", (int)AsfrExposureKnowledge.Unknown);
            Scribe_Values.Look(ref actualThirdPartyWitness, "actualThirdPartyWitness", (int)AsfrEvidenceState.Unknown);
            Scribe_Values.Look(ref locationRoleDefName, "locationRoleDefName", string.Empty);
            Scribe_Values.Look(ref actorThingId, "actorThingId", -1);
            Scribe_Values.Look(ref actorLabel, "actorLabel", string.Empty);
            Scribe_Values.Look(ref attitude, "attitude", 0);
            Scribe_Values.Look(ref weightFactor, "weightFactor", 1f);
            Scribe_Values.Look(ref reasonKey, "reasonKey", string.Empty);
            Scribe_Values.Look(ref evaluated, "evaluated", false);
            Scribe_Values.Look(ref appliedTick, "appliedTick", -1);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (role < (int)AsfrImpressionRole.Unknown || role > (int)AsfrImpressionRole.Carrier)
                    role = (int)AsfrImpressionRole.Unknown;
                if (locationRisk < (int)AsfrEvidenceState.Unknown || locationRisk > (int)AsfrEvidenceState.Yes)
                    locationRisk = (int)AsfrEvidenceState.Unknown;
                if (exposureKnowledge < (int)AsfrExposureKnowledge.Unknown
                    || exposureKnowledge > (int)AsfrExposureKnowledge.LearnedLater)
                    exposureKnowledge = (int)AsfrExposureKnowledge.Unknown;
                if (actualThirdPartyWitness < (int)AsfrEvidenceState.Unknown
                    || actualThirdPartyWitness > (int)AsfrEvidenceState.Yes)
                    actualThirdPartyWitness = (int)AsfrEvidenceState.Unknown;
                if (locationRoleDefName == null) locationRoleDefName = string.Empty;
            }
        }

        public bool IsSettled
        {
            get
            {
                return state == AsfrHandoffItemState.Done
                    || state == AsfrHandoffItemState.NotNeeded
                    || state == AsfrHandoffItemState.Superseded
                    || state == AsfrHandoffItemState.Unavailable;
            }
        }
    }

    /// <summary>
    /// Serializable, bounded record that carries one real statue pending ledger across
    /// physical unseal, psychological handoff failure and cold reloads. It lives on the
    /// original Pawn (Comp_AsfrSocialExperience) and is keyed by the same statueUid|pawnId
    /// pair as the legacy settled key. It holds only stable identifiers and pure data
    /// (no Pawn references); the original statue ledger itself is never modified here.
    /// </summary>
    public sealed class AsfrStatuePendingHandoff : IExposable
    {
        public const int MaxPendingRecordsPerPawn = 8;
        public const int MaxDiagnosticRecordsPerPawn = 16;
        public const int RetryDelayTicks = 250;
        public const int MaxFailures = 6;
        public const int PreparedStaleTicks = 1200;
        /// <summary>Bounded dependency wait: after this many ticks waiting for an off-map
        /// actor the record becomes a terminal diagnostic instead of polling forever.</summary>
        public const int MaxActorWaitTicks = 1500;
        /// <summary>Dependency checks happen at most once per this many ticks.</summary>
        public const int ActorPollTicks = 250;

        public string statueUid = string.Empty;
        public int pawnId = -1;
        public int phase = AsfrHandoffPhase.Prepared;
        public int createdTick;
        public int eventTick;
        public string roomRoleDefName = string.Empty;
        public bool roomIsPublic;
        public bool roomIsPrivate;

        public AsfrStatuePendingExperienceSummary snapshot = new AsfrStatuePendingExperienceSummary();

        public int coreState = AsfrHandoffCoreState.Pending;
        public int feedbackState = AsfrHandoffFeedbackState.Pending;
        public AsfrStatueHandoffImpression primary = new AsfrStatueHandoffImpression();
        public AsfrStatueHandoffImpression witness = new AsfrStatueHandoffImpression();
        /// <summary>B2-2: a recognized voice from a completed notice (separate from touching).</summary>
        public AsfrStatueHandoffImpression speaker = new AsfrStatueHandoffImpression();
        /// <summary>B2-2: a carrier attributed only through a valid recognized notice at pickup.</summary>
        public AsfrStatueHandoffImpression carrier = new AsfrStatueHandoffImpression();
        public AsfrStatueHandoffImpression rescuer = new AsfrStatueHandoffImpression();

        // B2-0 contract diagnostics (persisted): the two shares the frozen Core request cannot
        // express separately. mixedExposureGap=1 means this record was settled with the old
        // single-kind approximation; the gap is reported, never silently declared solved.
        public float publicShareIntensity;
        public float privateShareIntensity;
        public int mixedExposureGap;

        public int failureCount;
        public int attemptCount;
        public string lastError = string.Empty;
        public int lastFailureTick = -1;
        public int completedTick = -1;
        public int waitingSinceTick = -1;
        public int nextAttemptTick = -1;
        public int dependencyPolls;

        public string Key
        {
            get { return statueUid + "|" + pawnId; }
        }

        public bool AllItemsSettled
        {
            get
            {
                bool coreSettled = coreState == AsfrHandoffCoreState.Applied
                    || coreState == AsfrHandoffCoreState.AlreadySettled
                    || coreState == AsfrHandoffCoreState.NotNeeded;
                if (!coreSettled || !primary.IsSettled || !witness.IsSettled || !rescuer.IsSettled
                    || !speaker.IsSettled || !carrier.IsSettled)
                {
                    return false;
                }

                return feedbackState == AsfrHandoffFeedbackState.Queued
                    || feedbackState == AsfrHandoffFeedbackState.NotNeeded;
            }
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref statueUid, "statueUid", string.Empty);
            Scribe_Values.Look(ref pawnId, "pawnId", -1);
            Scribe_Values.Look(ref phase, "phase", AsfrHandoffPhase.Prepared);
            Scribe_Values.Look(ref createdTick, "createdTick", 0);
            Scribe_Values.Look(ref eventTick, "eventTick", 0);
            Scribe_Values.Look(ref roomRoleDefName, "roomRoleDefName", string.Empty);
            Scribe_Values.Look(ref roomIsPublic, "roomIsPublic", false);
            Scribe_Values.Look(ref roomIsPrivate, "roomIsPrivate", false);
            Scribe_Deep.Look(ref snapshot, "snapshot");
            Scribe_Values.Look(ref coreState, "coreState", AsfrHandoffCoreState.Pending);
            Scribe_Values.Look(ref feedbackState, "feedbackState", AsfrHandoffFeedbackState.Pending);
            Scribe_Deep.Look(ref primary, "primary");
            Scribe_Deep.Look(ref witness, "witness");
            Scribe_Deep.Look(ref speaker, "speaker");
            Scribe_Deep.Look(ref carrier, "carrier");
            Scribe_Deep.Look(ref rescuer, "rescuer");
            Scribe_Values.Look(ref publicShareIntensity, "publicShareIntensity", 0f);
            Scribe_Values.Look(ref privateShareIntensity, "privateShareIntensity", 0f);
            Scribe_Values.Look(ref mixedExposureGap, "mixedExposureGap", 0);
            Scribe_Values.Look(ref failureCount, "failureCount", 0);
            Scribe_Values.Look(ref attemptCount, "attemptCount", 0);
            Scribe_Values.Look(ref lastError, "lastError", string.Empty);
            Scribe_Values.Look(ref lastFailureTick, "lastFailureTick", -1);
            Scribe_Values.Look(ref completedTick, "completedTick", -1);
            Scribe_Values.Look(ref waitingSinceTick, "waitingSinceTick", -1);
            Scribe_Values.Look(ref nextAttemptTick, "nextAttemptTick", -1);
            Scribe_Values.Look(ref dependencyPolls, "dependencyPolls", 0);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                NormalizeAfterLoad();
            }
        }

        private void NormalizeAfterLoad()
        {
            // Data hygiene only: never runs gameplay steps during deserialization.
            if (statueUid == null)
            {
                statueUid = string.Empty;
            }

            if (roomRoleDefName == null)
            {
                roomRoleDefName = string.Empty;
            }

            if (lastError == null)
            {
                lastError = string.Empty;
            }

            if (snapshot == null)
            {
                snapshot = new AsfrStatuePendingExperienceSummary();
            }

            if (primary == null)
            {
                primary = new AsfrStatueHandoffImpression();
            }

            if (witness == null)
            {
                witness = new AsfrStatueHandoffImpression();
            }

            if (rescuer == null)
            {
                rescuer = new AsfrStatueHandoffImpression();
            }

            if (speaker == null)
            {
                speaker = new AsfrStatueHandoffImpression();
            }

            if (carrier == null)
            {
                carrier = new AsfrStatueHandoffImpression();
            }

            if (failureCount < 0)
            {
                failureCount = 0;
            }

            if (attemptCount < 0)
            {
                attemptCount = 0;
            }

            if (phase < AsfrHandoffPhase.Prepared || phase > AsfrHandoffPhase.Failed)
            {
                phase = AsfrHandoffPhase.Failed;
                lastError = "unknownPhaseOnLoad";
            }

            if (coreState < AsfrHandoffCoreState.Pending || coreState > AsfrHandoffCoreState.NotNeeded)
            {
                coreState = AsfrHandoffCoreState.Pending;
            }

            if (feedbackState < AsfrHandoffFeedbackState.Pending
                || feedbackState > AsfrHandoffFeedbackState.NotNeeded)
            {
                feedbackState = AsfrHandoffFeedbackState.Pending;
            }

            if (publicShareIntensity < 0f || float.IsNaN(publicShareIntensity) || float.IsInfinity(publicShareIntensity))
                publicShareIntensity = 0f;
            if (privateShareIntensity < 0f || float.IsNaN(privateShareIntensity) || float.IsInfinity(privateShareIntensity))
                privateShareIntensity = 0f;
            if (mixedExposureGap != 0 && mixedExposureGap != 1) mixedExposureGap = 0;
        }

        public AsfrStatuePendingHandoff Clone()
        {
            return new AsfrStatuePendingHandoff
            {
                statueUid = statueUid,
                pawnId = pawnId,
                phase = phase,
                createdTick = createdTick,
                eventTick = eventTick,
                roomRoleDefName = roomRoleDefName,
                roomIsPublic = roomIsPublic,
                roomIsPrivate = roomIsPrivate,
                snapshot = snapshot != null ? snapshot.Clone() : new AsfrStatuePendingExperienceSummary(),
                coreState = coreState,
                feedbackState = feedbackState,
                primary = CloneImpression(primary),
                witness = CloneImpression(witness),
                speaker = CloneImpression(speaker),
                carrier = CloneImpression(carrier),
                rescuer = CloneImpression(rescuer),
                publicShareIntensity = publicShareIntensity,
                privateShareIntensity = privateShareIntensity,
                mixedExposureGap = mixedExposureGap,
                failureCount = failureCount,
                attemptCount = attemptCount,
                lastError = lastError,
                lastFailureTick = lastFailureTick,
                completedTick = completedTick,
                waitingSinceTick = waitingSinceTick,
                nextAttemptTick = nextAttemptTick,
                dependencyPolls = dependencyPolls
            };
        }

        private static AsfrStatueHandoffImpression CloneImpression(AsfrStatueHandoffImpression source)
        {
            if (source == null)
            {
                return new AsfrStatueHandoffImpression();
            }

            return new AsfrStatueHandoffImpression
            {
                state = source.state,
                role = source.role,
                sourceKind = source.sourceKind,
                locationRisk = source.locationRisk,
                exposureKnowledge = source.exposureKnowledge,
                actualThirdPartyWitness = source.actualThirdPartyWitness,
                locationRoleDefName = source.locationRoleDefName,
                actorThingId = source.actorThingId,
                actorLabel = source.actorLabel,
                attitude = source.attitude,
                weightFactor = source.weightFactor,
                reasonKey = source.reasonKey,
                evaluated = source.evaluated,
                appliedTick = source.appliedTick
            };
        }
    }

    public enum AsfrHandoffPrepareResult
    {
        Prepared = 0,
        AlreadySettled = 1,
        Rejected = 2
    }

    /// <summary>One queued first-lucid feedback line. The queue is FIFO and keyed by the
    /// same statue UID so one pending handoff never overwrites another's feedback.</summary>
    public sealed class AsfrStatueFeedbackEntry : IExposable
    {
        public string statueUid = string.Empty;
        public int count;
        public int queuedTick;
        /// <summary>Bit mask of perceived behaviours: Touch=1, Wipe=2. 0 for old/unknown entries.</summary>
        public int kindMask;
        /// <summary>B2 aggregated truthful-fact mask (AsfrStatueFeedbackFacts). 0 = legacy wording.</summary>
        public int factMask;
        public string recognizedLabel = string.Empty;
        public int carryFeel;
        public string contactLabel = string.Empty;
        public string voiceLabel = string.Empty;
        public string carryLabel = string.Empty;
        public int anonymousCarryFeel;
        public int recognizedCarryFeel;

        public void ExposeData()
        {
            Scribe_Values.Look(ref statueUid, "statueUid", string.Empty);
            Scribe_Values.Look(ref count, "count", 0);
            Scribe_Values.Look(ref queuedTick, "queuedTick", 0);
            Scribe_Values.Look(ref kindMask, "kindMask", 0);
            Scribe_Values.Look(ref factMask, "factMask", 0);
            Scribe_Values.Look(ref recognizedLabel, "recognizedLabel", string.Empty);
            Scribe_Values.Look(ref carryFeel, "carryFeel", 0);
            Scribe_Values.Look(ref contactLabel, "contactLabel", string.Empty);
            Scribe_Values.Look(ref voiceLabel, "voiceLabel", string.Empty);
            Scribe_Values.Look(ref carryLabel, "carryLabel", string.Empty);
            Scribe_Values.Look(ref anonymousCarryFeel, "anonymousCarryFeel", 0);
            Scribe_Values.Look(ref recognizedCarryFeel, "recognizedCarryFeel", 0);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (kindMask < 0 || (kindMask & ~3) != 0) kindMask = 0;
                if (recognizedLabel == null) recognizedLabel = string.Empty;
                if (carryFeel < 0 || carryFeel > (int)AsfrSubjectiveTimeFeel.Lingering) carryFeel = 0;
                if (contactLabel == null) contactLabel = recognizedLabel;
                if (voiceLabel == null) voiceLabel = recognizedLabel;
                if (carryLabel == null) carryLabel = recognizedLabel;
                if (anonymousCarryFeel < 0 || anonymousCarryFeel > (int)AsfrSubjectiveTimeFeel.Lingering) anonymousCarryFeel = carryFeel;
                if (recognizedCarryFeel < 0 || recognizedCarryFeel > (int)AsfrSubjectiveTimeFeel.Lingering) recognizedCarryFeel = carryFeel;
            }
        }
    }

    /// <summary>Read-only diagnostic snapshot used by QA and in-game inspection.</summary>
    public sealed class AsfrStatueHandoffDiagnostics
    {
        public string key = string.Empty;
        public int phase;
        public int coreState;
        public int feedbackState;
        public int primaryState;
        public int witnessState;
        public int speakerState;
        public int carrierState;
        public int rescuerState;
        public int primaryActorId = -1;
        public int witnessActorId = -1;
        public int speakerActorId = -1;
        public int carrierActorId = -1;
        public int rescuerActorId = -1;
        public int failureCount;
        public int attemptCount;
        public int createdTick;
        public int eventTick;
        public string roomRoleDefName = string.Empty;
        public string lastError = string.Empty;
        public int snapshotTotalCount;
        public float snapshotIntensity;
        public int snapshotBuckets;
        public float publicShareIntensity;
        public float privateShareIntensity;
        public int mixedExposureGap;
    }
}
