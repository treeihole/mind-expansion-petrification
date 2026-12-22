using System;
using System.Collections.Generic;
using System.Text;
using MindExpansion;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    public enum AsfrVisitKind
    {
        DwellWitness = 0,
        Admire = 1,
        Wipe = 2,
        RescueCompleted = 3,
        /// <summary>B1-2: a real completed touch, kept distinct from silent Admire.</summary>
        Touch = 4,
        /// <summary>B2-2: a real completed spoken notice heard by the sealed person.</summary>
        Whisper = 5,
        /// <summary>B2-1: a real completed carry episode.</summary>
        Carry = 6
    }

    /// <summary>
    /// ASFR social roles are independent of Core's legacy Witness/Guide roles.
    /// One person may hold several roles for different facts; weighting never multiplies them.
    /// </summary>
    public enum AsfrImpressionRole
    {
        Unknown = 0,
        Contact = 1,
        Witness = 2,
        Rescuer = 3,
        /// <summary>B2-2: a recognised voice that spoke to her (not a touch, not a carrier).</summary>
        Speaker = 4,
        /// <summary>B2-1/2: a carrier she could attribute through a valid recognized notice.</summary>
        Carrier = 5
    }

    public enum AsfrSocialAttitude
    {
        Neutral = 0,
        Reassured = 1,
        Embarrassed = 2
    }

    public sealed class AsfrVisitRecord : IExposable
    {
        public Pawn visitor;
        public string visitorLabel = string.Empty;
        public AsfrVisitKind kind;
        public string roomRoleDefName = string.Empty;
        public int tick;
        public bool perceived;
        public AsfrSocialAttitude attitude;
        public string reactionKey = string.Empty;

        public void ExposeData()
        {
            Scribe_References.Look(ref visitor, "visitor", true);
            Scribe_Values.Look(ref visitorLabel, "visitorLabel", string.Empty);
            Scribe_Values.Look(ref kind, "kind", AsfrVisitKind.DwellWitness);
            Scribe_Values.Look(ref roomRoleDefName, "roomRoleDefName", string.Empty);
            Scribe_Values.Look(ref tick, "tick", 0);
            Scribe_Values.Look(ref perceived, "perceived", false);
            Scribe_Values.Look(ref attitude, "attitude", AsfrSocialAttitude.Neutral);
            Scribe_Values.Look(ref reactionKey, "reactionKey", string.Empty);
        }
    }

    public sealed class AsfrSocialImpression : IExposable
    {
        public Pawn otherPawn;
        public string otherLabel = string.Empty;
        public AsfrImpressionRole role = AsfrImpressionRole.Unknown;
        public AsfrSocialAttitude attitude;
        public float chitchatWeightFactor = 1f;
        public int lastEventTick;
        public int expiresTick;
        public string reasonKey = string.Empty;
        public string roomRoleDefName = string.Empty;

        public void ExposeData()
        {
            Scribe_References.Look(ref otherPawn, "otherPawn", true);
            Scribe_Values.Look(ref otherLabel, "otherLabel", string.Empty);
            Scribe_Values.Look(ref role, "role", AsfrImpressionRole.Unknown);
            Scribe_Values.Look(ref attitude, "attitude", AsfrSocialAttitude.Neutral);
            Scribe_Values.Look(ref chitchatWeightFactor, "chitchatWeightFactor", 1f);
            Scribe_Values.Look(ref lastEventTick, "lastEventTick", 0);
            Scribe_Values.Look(ref expiresTick, "expiresTick", 0);
            Scribe_Values.Look(ref reasonKey, "reasonKey", string.Empty);
            Scribe_Values.Look(ref roomRoleDefName, "roomRoleDefName", string.Empty);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (role < AsfrImpressionRole.Unknown || role > AsfrImpressionRole.Carrier)
                    role = AsfrImpressionRole.Unknown;
            }
        }
    }

    public class CompProperties_AsfrSocialExperience : CompProperties
    {
        public CompProperties_AsfrSocialExperience()
        {
            compClass = typeof(Comp_AsfrSocialExperience);
        }
    }

    /// <summary>
    /// Persists real observable sealed-state visits (up to 10 recent entries) and timed post-unseal
    /// social impressions on the real Pawn, surviving hediff removal after unsealing and reload.
    /// Never fabricates subjective experience when unconscious; settles each event at most once.
    /// </summary>
    public class Comp_AsfrSocialExperience : ThingComp
    {
        public const int MaxVisitRecords = 10;
        public const int DuplicateEventCooldownTicks = 6000;
        public const int ImpressionDurationTicks = 300000; // 5 game days
        public const int MaxSettledStatueKeys = 64;
        public const int MaxPendingStatueFeedbackEntries = 16;

        private List<AsfrVisitRecord> recentVisits = new List<AsfrVisitRecord>();
        private List<AsfrSocialImpression> impressions = new List<AsfrSocialImpression>();
        private List<string> settledStatueKeys = new List<string>();
        private bool pendingStatueFeedback;
        private int pendingStatueFeedbackCount;
        private string pendingStatueFeedbackUid = string.Empty;
        private int statueFeedbackShownCount;
        private string lastStatueFeedbackText = string.Empty;
        private int lastStatueFeedbackTick = -1;
        private List<AsfrStatuePendingHandoff> pendingStatueHandoffs =
            new List<AsfrStatuePendingHandoff>();
        private List<AsfrStatuePendingHandoff> statueHandoffDiagnostics =
            new List<AsfrStatuePendingHandoff>();
        private int statueHandoffDiagnosticsDropped;
        private List<AsfrStatueFeedbackEntry> pendingStatueFeedbackQueue =
            new List<AsfrStatueFeedbackEntry>();
        private int statueFeedbackCoalesced;
        // Transient (never scribed): shared by the four Advance stages and the tick
        // advance-entry catch so one Advance pass charges the failure budget at most once.
        private bool handoffFailureCountedThisPass;

        public IReadOnlyList<AsfrVisitRecord> RecentVisits
        {
            get { return recentVisits; }
        }

        public IReadOnlyList<AsfrSocialImpression> Impressions
        {
            get { return impressions; }
        }

        /// <summary>True while the one-shot first-lucid subjective feedback is waiting to be shown.</summary>
        public bool PendingStatueFeedback
        {
            get
            {
                return pendingStatueFeedback
                    || (pendingStatueFeedbackQueue != null && pendingStatueFeedbackQueue.Count > 0);
            }
        }

        public int PendingStatueFeedbackQueueCount
        {
            get { return pendingStatueFeedbackQueue != null ? pendingStatueFeedbackQueue.Count : 0; }
        }

        /// <summary>Number of feedback counts coalesced because the bounded queue was full.</summary>
        public int StatueFeedbackCoalescedCount
        {
            get { return statueFeedbackCoalesced; }
        }

        public int StatueFeedbackShownCount
        {
            get { return statueFeedbackShownCount; }
        }

        public string LastStatueFeedbackText
        {
            get { return lastStatueFeedbackText; }
        }

        public int LastStatueFeedbackTick
        {
            get { return lastStatueFeedbackTick; }
        }

        public int SettledStatueKeyCount
        {
            get { return settledStatueKeys != null ? settledStatueKeys.Count : 0; }
        }

        public IReadOnlyList<string> SettledStatueKeys
        {
            get
            {
                if (settledStatueKeys == null)
                {
                    settledStatueKeys = new List<string>();
                }

                return settledStatueKeys;
            }
        }

        /// <summary>Bounded, persisted psychological handoff records carried by this Pawn.</summary>
        public IReadOnlyList<AsfrStatuePendingHandoff> PendingStatueHandoffs
        {
            get
            {
                if (pendingStatueHandoffs == null)
                {
                    pendingStatueHandoffs = new List<AsfrStatuePendingHandoff>();
                }

                return pendingStatueHandoffs;
            }
        }

        public int PendingStatueHandoffCount
        {
            get
            {
                IReadOnlyList<AsfrStatuePendingHandoff> list = PendingStatueHandoffs;
                int count = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] != null && list[i].phase != AsfrHandoffPhase.Completed)
                    {
                        count++;
                    }
                }

                if (statueHandoffDiagnostics != null)
                {
                    for (int i = 0; i < statueHandoffDiagnostics.Count; i++)
                    {
                        if (statueHandoffDiagnostics[i] != null) count++;
                    }
                }

                return count;
            }
        }

        /// <summary>Records still eligible for automatic continuation (Prepared/Active).</summary>
        public int ActiveStatueHandoffCount
        {
            get { return pendingStatueHandoffs != null ? pendingStatueHandoffs.Count : 0; }
        }

        public int DiagnosticStatueHandoffCount
        {
            get { return statueHandoffDiagnostics != null ? statueHandoffDiagnostics.Count : 0; }
        }

        public int StatueHandoffDiagnosticsDroppedCount
        {
            get { return statueHandoffDiagnosticsDropped; }
        }

        public int FailedStatueHandoffCount
        {
            get
            {
                IReadOnlyList<AsfrStatuePendingHandoff> list = PendingStatueHandoffs;
                int count = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] != null && list[i].phase == AsfrHandoffPhase.Failed)
                    {
                        count++;
                    }
                }

                if (statueHandoffDiagnostics != null)
                {
                    for (int i = 0; i < statueHandoffDiagnostics.Count; i++)
                    {
                        if (statueHandoffDiagnostics[i] != null) count++;
                    }
                }

                return count;
            }
        }

        public bool HasSettledStatueExperience(string statueUid, int pawnId)
        {
            if (string.IsNullOrEmpty(statueUid) || settledStatueKeys == null)
            {
                return false;
            }

            return settledStatueKeys.Contains(statueUid + "|" + pawnId);
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Collections.Look(ref recentVisits, "MEASFR_SocialVisits", LookMode.Deep);
            Scribe_Collections.Look(ref impressions, "MEASFR_SocialImpressions", LookMode.Deep);
            Scribe_Collections.Look(ref settledStatueKeys, "MEASFR_SettledStatueKeys", LookMode.Value);
            Scribe_Values.Look(ref pendingStatueFeedback, "MEASFR_PendingStatueFeedback", false);
            Scribe_Values.Look(ref pendingStatueFeedbackCount, "MEASFR_PendingStatueFeedbackCount", 0);
            Scribe_Values.Look(ref pendingStatueFeedbackUid, "MEASFR_PendingStatueFeedbackUid", string.Empty);
            Scribe_Values.Look(ref statueFeedbackShownCount, "MEASFR_StatueFeedbackShownCount", 0);
            Scribe_Values.Look(ref lastStatueFeedbackText, "MEASFR_LastStatueFeedbackText", string.Empty);
            Scribe_Values.Look(ref lastStatueFeedbackTick, "MEASFR_LastStatueFeedbackTick", -1);
            Scribe_Collections.Look(ref pendingStatueHandoffs, "MEASFR_PendingStatueHandoffs", LookMode.Deep);
            Scribe_Collections.Look(ref statueHandoffDiagnostics, "MEASFR_StatueHandoffDiagnostics", LookMode.Deep);
            Scribe_Values.Look(ref statueHandoffDiagnosticsDropped, "MEASFR_StatueHandoffDiagnosticsDropped", 0);
            Scribe_Collections.Look(ref pendingStatueFeedbackQueue, "MEASFR_PendingStatueFeedbackQueue", LookMode.Deep);
            Scribe_Values.Look(ref statueFeedbackCoalesced, "MEASFR_StatueFeedbackCoalesced", 0);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (recentVisits == null)
                {
                    recentVisits = new List<AsfrVisitRecord>();
                }

                if (impressions == null)
                {
                    impressions = new List<AsfrSocialImpression>();
                }

                if (settledStatueKeys == null)
                {
                    settledStatueKeys = new List<string>();
                }

                if (pendingStatueHandoffs == null)
                {
                    pendingStatueHandoffs = new List<AsfrStatuePendingHandoff>();
                }

                if (statueHandoffDiagnostics == null)
                {
                    statueHandoffDiagnostics = new List<AsfrStatuePendingHandoff>();
                }

                for (int i = pendingStatueHandoffs.Count - 1; i >= 0; i--)
                {
                    AsfrStatuePendingHandoff handoff = pendingStatueHandoffs[i];
                    if (handoff == null || handoff.phase == AsfrHandoffPhase.Completed)
                    {
                        pendingStatueHandoffs.RemoveAt(i);
                        continue;
                    }

                    if (handoff.phase == AsfrHandoffPhase.Failed)
                    {
                        pendingStatueHandoffs.RemoveAt(i);
                        AddHandoffDiagnostic(handoff);
                    }
                }

                for (int i = statueHandoffDiagnostics.Count - 1; i >= 0; i--)
                {
                    if (statueHandoffDiagnostics[i] == null)
                    {
                        statueHandoffDiagnostics.RemoveAt(i);
                    }
                }

                TrimHandoffDiagnostics();
                if (statueHandoffDiagnosticsDropped < 0) statueHandoffDiagnosticsDropped = 0;

                if (pendingStatueFeedbackQueue == null)
                {
                    pendingStatueFeedbackQueue = new List<AsfrStatueFeedbackEntry>();
                }

                for (int i = pendingStatueFeedbackQueue.Count - 1; i >= 0; i--)
                {
                    AsfrStatueFeedbackEntry entry = pendingStatueFeedbackQueue[i];
                    if (entry == null || string.IsNullOrEmpty(entry.statueUid))
                    {
                        pendingStatueFeedbackQueue.RemoveAt(i);
                    }
                }

                if (pendingStatueFeedbackQueue.Count == 0 && pendingStatueFeedback)
                {
                    // Legacy single-slot pending feedback from an older save becomes one
                    // FIFO entry (pure data migration; no gameplay mutation on load).
                    pendingStatueFeedbackQueue.Add(new AsfrStatueFeedbackEntry
                    {
                        statueUid = pendingStatueFeedbackUid ?? string.Empty,
                        count = Mathf.Max(1, pendingStatueFeedbackCount),
                        queuedTick = 0
                    });
                }

                pendingStatueFeedback = pendingStatueFeedbackQueue.Count > 0;
                if (statueFeedbackCoalesced < 0) statueFeedbackCoalesced = 0;

                for (int i = settledStatueKeys.Count - 1; i >= 0; i--)
                {
                    if (string.IsNullOrEmpty(settledStatueKeys[i]))
                    {
                        settledStatueKeys.RemoveAt(i);
                    }
                }

                if (settledStatueKeys.Count > MaxSettledStatueKeys)
                {
                    settledStatueKeys.RemoveRange(0, settledStatueKeys.Count - MaxSettledStatueKeys);
                }

                pendingStatueFeedbackCount = Mathf.Max(0, pendingStatueFeedbackCount);
                statueFeedbackShownCount = Mathf.Max(0, statueFeedbackShownCount);
            }
        }

        /// <summary>
        /// Shows the queued first-lucid subjective feedback exactly once, as soon as the owner
        /// is conscious again. The queue lives on this Pawn comp, so it survives cold reloads
        /// and removal of the solidification hediff. It never changes Core or ASFR accounting.
        /// </summary>
        public override void CompTick()
        {
            base.CompTick();
            Pawn owner = parent as Pawn;
            if (owner == null || owner.Dead || owner.Destroyed)
            {
                return;
            }

            // Product-driven continuation of an unfinished psychological handoff. This runs
            // only on the tick path (never during deserialization) and only writes to the
            // owner's own comp: it never touches the (already destroyed) statue or antidote.
            if (pendingStatueHandoffs != null && pendingStatueHandoffs.Count > 0)
            {
                ProcessPendingStatueHandoffs(owner);
            }

            if (!PendingStatueFeedback)
            {
                return;
            }

            if (Thing_AsfrLivingStatue.IsPawnMaterialized(owner))
            {
                return;
            }

            if (owner.health == null
                || owner.health.capacities == null
                || !owner.health.capacities.CanBeAwake)
            {
                return;
            }

            try
            {
                ShowPendingStatueFeedback(owner);
            }
            catch (Exception feedbackError)
            {
                // Display failure must not lose the pending entry nor escape into the tick loop:
                // the queue entry was NOT consumed; retry on a later tick.
                Log.Warning("[ASFR] First-lucid feedback display failed; pending feedback kept for retry: "
                    + feedbackError.GetType().Name + ": " + feedbackError.Message);
            }
        }

        private void ShowPendingStatueFeedback(Pawn owner)
        {
            bool fromQueue = pendingStatueFeedbackQueue != null && pendingStatueFeedbackQueue.Count > 0;
            AsfrStatueFeedbackEntry head = fromQueue ? pendingStatueFeedbackQueue[0] : null;
            int count = fromQueue
                ? Mathf.Max(1, head.count)
                : Mathf.Max(1, pendingStatueFeedbackCount);
            string uid = fromQueue ? (head.statueUid ?? string.Empty) : pendingStatueFeedbackUid;
            int kindMask = fromQueue && head != null ? head.kindMask : 0;
            int factMask = fromQueue && head != null ? head.factMask : 0;

            // Translate + show FIRST; consume the queue entry / counters only AFTER the
            // message was actually emitted. If either throws, the pending entry stays intact
            // and is retried on a later tick (never lost by being popped before display).
            string text;
            if (factMask != 0)
            {
                text = BuildB2FeedbackText(factMask, head);
            }
            else if (kindMask == 0)
            {
                // Legacy queue entries from before B1-2 retain their old generic wording.
                text = MindExpansionText.T("MEASFR_StatueFeedback_FirstLucid", count);
            }
            else
            {
                text = MindExpansionText.T(StatueFeedbackKey(kindMask));
            }

            Messages.Message(text, owner, MessageTypeDefOf.NeutralEvent, false);

            if (fromQueue)
            {
                pendingStatueFeedbackQueue.RemoveAt(0);
                pendingStatueFeedbackUid = uid;
                pendingStatueFeedbackCount = count;
                pendingStatueFeedback = pendingStatueFeedbackQueue.Count > 0;
            }
            else
            {
                pendingStatueFeedback = false;
            }

            statueFeedbackShownCount++;
            lastStatueFeedbackText = text;
            lastStatueFeedbackTick = AsfrSolidificationRules.CurrentTick;
        }

        private static string StatueFeedbackKey(int kindMask)
        {
            bool touch = (kindMask & 1) != 0;
            bool wipe = (kindMask & 2) != 0;
            if (touch && wipe) return "MEASFR_StatueFeedback_TouchAndWipe";
            if (wipe) return "MEASFR_StatueFeedback_WipeOnly";
            if (touch) return "MEASFR_StatueFeedback_TouchOnly";
            return "MEASFR_StatueFeedback_TouchOnly";
        }

        private static string LabelOr(string label, string fallback)
        {
            return !string.IsNullOrEmpty(label) ? label : (fallback ?? string.Empty);
        }

        /// <summary>
        /// B2 truthful first-lucid feedback: one phrase per known fact; anonymous phrases never
        /// name anyone and recognised phrases name only the recognised person's own act.
        /// </summary>
        private static string BuildB2FeedbackText(int factMask, AsfrStatueFeedbackEntry head)
        {
            List<string> parts = new List<string>();
            if ((factMask & (AsfrStatueFeedbackFacts.AnonymousTouch | AsfrStatueFeedbackFacts.AnonymousWipe)) != 0)
            {
                parts.Add(MindExpansionText.T("MEASFR_StatueFeedback_B2_AnonymousContact"));
            }

            if ((factMask & (AsfrStatueFeedbackFacts.RecognizedTouch | AsfrStatueFeedbackFacts.RecognizedWipe)) != 0)
            {
                parts.Add(MindExpansionText.T("MEASFR_StatueFeedback_B2_RecognizedContact", LabelOr(head.contactLabel, head.recognizedLabel)));
            }

            if ((factMask & AsfrStatueFeedbackFacts.AnonymousCarry) != 0)
            {
                parts.Add(MindExpansionText.T("MEASFR_StatueFeedback_B2_AnonymousCarry",
                    MindExpansionText.T(SubjectiveTimeFeelKey(head.anonymousCarryFeel != 0 ? head.anonymousCarryFeel : head.carryFeel))));
            }

            if ((factMask & AsfrStatueFeedbackFacts.RecognizedCarry) != 0)
            {
                parts.Add(MindExpansionText.T("MEASFR_StatueFeedback_B2_RecognizedCarry",
                    LabelOr(head.carryLabel, head.recognizedLabel),
                    MindExpansionText.T(SubjectiveTimeFeelKey(head.recognizedCarryFeel != 0 ? head.recognizedCarryFeel : head.carryFeel))));
            }

            if ((factMask & AsfrStatueFeedbackFacts.HeardVoiceOnly) != 0)
            {
                parts.Add(MindExpansionText.T("MEASFR_StatueFeedback_B2_HeardVoice"));
            }

            if ((factMask & AsfrStatueFeedbackFacts.RecognizedVoice) != 0)
            {
                parts.Add(MindExpansionText.T("MEASFR_StatueFeedback_B2_RecognizedVoice", LabelOr(head.voiceLabel, head.recognizedLabel)));
            }

            if (parts.Count == 0)
            {
                return MindExpansionText.T("MEASFR_StatueFeedback_B2_AnonymousContact");
            }

            string joined = string.Empty;
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0) joined += " ";
                joined += parts[i];
            }

            return joined;
        }

        internal static string SubjectiveTimeFeelKey(int feel)
        {
            switch ((AsfrSubjectiveTimeFeel)feel)
            {
                case AsfrSubjectiveTimeFeel.Fragment: return "MEASFR_SubjectiveTime_Fragment";
                case AsfrSubjectiveTimeFeel.Brief: return "MEASFR_SubjectiveTime_Brief";
                case AsfrSubjectiveTimeFeel.Intermittent: return "MEASFR_SubjectiveTime_Intermittent";
                case AsfrSubjectiveTimeFeel.Lingering: return "MEASFR_SubjectiveTime_Lingering";
                default: return "MEASFR_SubjectiveTime_Unspecified";
            }
        }

        // ==================== PERSISTENT STATUE HANDOFF (F5 / F7) ====================

        /// <summary>
        /// Pre-release precheck: verifies the receiving component, the statue UID, the
        /// original Pawn ID and the bounded storage capacity, then stores an independent
        /// snapshot as a Prepared record. This is called BEFORE the original Pawn is
        /// released from the statue and BEFORE recovery starts, so any refusal here leaves
        /// the pawn, display stand, statue ledger and antidote untouched.
        /// </summary>
        public bool TryPrepareStatuePendingHandoff(
            string statueUid,
            int originalPawnId,
            AsfrStatuePendingExperienceSummary pendingSnapshot,
            Pawn rescuer,
            out AsfrHandoffPrepareResult prepareResult,
            out string rejectReason)
        {
            prepareResult = AsfrHandoffPrepareResult.Rejected;
            rejectReason = "unknown";
            Pawn owner = parent as Pawn;
            if (owner == null)
            {
                rejectReason = "ownerMissing";
                return false;
            }

            if (string.IsNullOrEmpty(statueUid))
            {
                rejectReason = "statueUidMissing";
                return false;
            }

            if (originalPawnId != owner.thingIDNumber)
            {
                rejectReason = "originalPawnIdMismatch";
                return false;
            }

            if (pendingSnapshot == null)
            {
                rejectReason = "snapshotMissing";
                return false;
            }

            if (!pendingSnapshot.HasAny)
            {
                rejectReason = "emptyLedger";
                return false;
            }

            if (owner.Dead || owner.Destroyed)
            {
                rejectReason = "ownerDeadOrDestroyed";
                return false;
            }

            if (!MindExpansionEligibility.IsEligibleAdult(owner))
            {
                rejectReason = "ineligibleAdult";
                return false;
            }

            string key = statueUid + "|" + originalPawnId;
            if (settledStatueKeys != null && settledStatueKeys.Contains(key))
            {
                prepareResult = AsfrHandoffPrepareResult.AlreadySettled;
                rejectReason = "alreadySettled";
                return false;
            }

            if (pendingStatueHandoffs == null)
            {
                pendingStatueHandoffs = new List<AsfrStatuePendingHandoff>();
            }

            for (int i = 0; i < pendingStatueHandoffs.Count; i++)
            {
                AsfrStatuePendingHandoff existing = pendingStatueHandoffs[i];
                if (existing != null && string.Equals(existing.Key, key, StringComparison.Ordinal))
                {
                    rejectReason = "pendingRecordAlreadyExists:" + existing.phase;
                    return false;
                }
            }

            // The Prepare phase is REVERSIBLE: it never evicts or demotes an existing record.
            // If the store is at MaxPendingRecordsPerPawn, this one physical attempt may
            // temporarily reserve ONE soft-overflow slot (hard bound Max+1); at Max+1 a new
            // Prepare is refused BEFORE any existing record (including a same-key terminal
            // diagnostic) is touched, so the caller can refuse the unseal with the statue
            // ledger intact and retry after Advance/tick capacity enforcement. A Cancel
            // removes only the newly Prepared record and restores the exact previous state;
            // capacity is enforced only AFTER a physical/Advance attempt (see
            // EnforceActiveHandoffCapacity), never by Prepare itself.
            if (pendingStatueHandoffs.Count
                >= AsfrStatuePendingHandoff.MaxPendingRecordsPerPawn + 1)
            {
                rejectReason = "pendingCapacityFull:" + pendingStatueHandoffs.Count;
                return false;
            }

            // Build the new record fully BEFORE superseding any same-key diagnostic below:
            // if snapshot cloning / actor labelling throws, the old diagnostic and every
            // existing record remain exactly as they were (no delete-then-fail double loss).

            int now = AsfrSolidificationRules.CurrentTick;
            AsfrStatuePendingHandoff record = new AsfrStatuePendingHandoff
            {
                statueUid = statueUid,
                pawnId = originalPawnId,
                phase = AsfrHandoffPhase.Prepared,
                createdTick = now,
                eventTick = now,
                snapshot = pendingSnapshot.Clone(),
                coreState = AsfrHandoffCoreState.Pending,
                feedbackState = AsfrHandoffFeedbackState.Pending,
                roomRoleDefName = "None"
            };
            record.publicShareIntensity = record.snapshot.GetPublicExposureShareIntensity();
            record.privateShareIntensity = record.snapshot.GetPrivateExposureShareIntensity();
            // Mixed public+private evidence cannot be sent losslessly through the frozen
            // B1-2 Core request (single kind + one aggregate intensity). Persist the gap so
            // QA/Astra can see that the old single-kind approximation was used.
            record.mixedExposureGap = record.snapshot.HasMixedPublicPrivateExposure ? 1 : 0;

            // A named Contact impression is allowed only when the subject has an explicit
            // recognition basis for the person and that person actually did this contact.
            // The inert actorThingId in an anonymous bucket is never enough.
            AsfrStatuePendingActorBucket primaryBucket = record.snapshot.GetPrimaryRecognizedContactBucket();
            if (primaryBucket == null
                || primaryBucket.actorThingId < 0
                || primaryBucket.actorThingId == originalPawnId)
            {
                record.primary.state = AsfrHandoffItemState.NotNeeded;
            }
            else
            {
                record.primary.state = AsfrHandoffItemState.Pending;
                record.primary.role = (int)AsfrImpressionRole.Contact;
                record.primary.sourceKind = (int)VisitKindForPerception(primaryBucket.kind);
                record.primary.locationRisk = (int)primaryBucket.locationRisk;
                record.primary.exposureKnowledge = (int)primaryBucket.exposureKnowledge;
                record.primary.actualThirdPartyWitness = (int)primaryBucket.actualThirdPartyWitness;
                record.primary.locationRoleDefName = primaryBucket.locationRoleDefName ?? string.Empty;
                record.primary.actorThingId = primaryBucket.actorThingId;
                record.primary.actorLabel = primaryBucket.actorNameSnapshot ?? string.Empty;
            }

            // Third-party witness is a different fact and a different role from the toucher.
            // It is scheduled only when both the actual witness and the subject's ability to
            // name that witness are explicitly evidenced on the same contact.
            AsfrStatuePendingActorBucket witnessBucket = record.snapshot.GetPrimaryRecognizedWitnessBucket();
            if (witnessBucket == null
                || witnessBucket.witnessThingId < 0
                || witnessBucket.witnessThingId == originalPawnId
                || witnessBucket.witnessThingId == witnessBucket.actorThingId)
            {
                record.witness.state = AsfrHandoffItemState.NotNeeded;
            }
            else
            {
                record.witness.state = AsfrHandoffItemState.Pending;
                record.witness.role = (int)AsfrImpressionRole.Witness;
                record.witness.sourceKind = (int)VisitKindForPerception(witnessBucket.kind);
                record.witness.locationRisk = (int)witnessBucket.locationRisk;
                record.witness.exposureKnowledge = (int)witnessBucket.exposureKnowledge;
                record.witness.actualThirdPartyWitness = (int)AsfrEvidenceState.Yes;
                record.witness.locationRoleDefName = witnessBucket.locationRoleDefName ?? string.Empty;
                record.witness.actorThingId = witnessBucket.witnessThingId;
                record.witness.actorLabel = witnessBucket.witnessNameSnapshot ?? string.Empty;
            }

            // B2-2: a recognised voice is its own role/fact. It never becomes a toucher or
            // a Core Witness, and a heard-only voice creates no named impression at all.
            AsfrStatuePendingActorBucket voiceBucket = record.snapshot.GetPrimaryRecognizedVoiceBucket();
            if (voiceBucket == null
                || voiceBucket.actorThingId < 0
                || voiceBucket.actorThingId == originalPawnId)
            {
                record.speaker.state = AsfrHandoffItemState.NotNeeded;
            }
            else
            {
                record.speaker.state = AsfrHandoffItemState.Pending;
                record.speaker.role = (int)AsfrImpressionRole.Speaker;
                record.speaker.sourceKind = (int)AsfrVisitKind.Whisper;
                record.speaker.locationRisk = (int)AsfrEvidenceState.Unknown;
                record.speaker.exposureKnowledge = (int)AsfrExposureKnowledge.Unknown;
                record.speaker.actualThirdPartyWitness = (int)AsfrEvidenceState.Unknown;
                record.speaker.actorThingId = voiceBucket.actorThingId;
                record.speaker.actorLabel = voiceBucket.actorNameSnapshot ?? string.Empty;
            }

            // B2-1/2: a recognised carrier exists only where a recognized voice notice by
            // the same actor was still valid at the actual pickup of this statue. Touching
            // someone is never evidence that they carried her.
            AsfrStatuePendingActorBucket carrierBucket = record.snapshot.GetPrimaryRecognizedCarrierBucket();
            if (carrierBucket == null
                || carrierBucket.actorThingId < 0
                || carrierBucket.actorThingId == originalPawnId)
            {
                record.carrier.state = AsfrHandoffItemState.NotNeeded;
            }
            else
            {
                record.carrier.state = AsfrHandoffItemState.Pending;
                record.carrier.role = (int)AsfrImpressionRole.Carrier;
                record.carrier.sourceKind = (int)AsfrVisitKind.Carry;
                record.carrier.locationRisk = (int)AsfrEvidenceState.Unknown;
                record.carrier.exposureKnowledge = (int)AsfrExposureKnowledge.Unknown;
                record.carrier.actualThirdPartyWitness = (int)AsfrEvidenceState.Unknown;
                record.carrier.actorThingId = carrierBucket.actorThingId;
                record.carrier.actorLabel = carrierBucket.actorNameSnapshot ?? string.Empty;
            }

            if (rescuer == null
                || rescuer.thingIDNumber < 0
                || rescuer.thingIDNumber == originalPawnId)
            {
                record.rescuer.state = AsfrHandoffItemState.NotNeeded;
            }
            else
            {
                record.rescuer.state = AsfrHandoffItemState.Pending;
                record.rescuer.role = (int)AsfrImpressionRole.Rescuer;
                record.rescuer.sourceKind = (int)AsfrVisitKind.RescueCompleted;
                record.rescuer.actorThingId = rescuer.thingIDNumber;
                record.rescuer.actorLabel = rescuer.LabelShort ?? string.Empty;
            }

            // Only now, with the replacement record fully built, supersede a same-key
            // terminal diagnostic (e.g. stale Prepared while the Pawn was still sealed, or
            // a dependency that later recovered): a new physical unseal attempt for that
            // still-existing statue must not be blocked forever by it (logged).
            if (statueHandoffDiagnostics != null)
            {
                for (int i = statueHandoffDiagnostics.Count - 1; i >= 0; i--)
                {
                    AsfrStatuePendingHandoff existing = statueHandoffDiagnostics[i];
                    if (existing != null && string.Equals(existing.Key, key, StringComparison.Ordinal))
                    {
                        Log.Warning("[ASFR] Superseding terminal diagnostic for same key by a new unseal attempt: key="
                            + key + " oldError=" + (existing.lastError ?? string.Empty));
                        statueHandoffDiagnostics.RemoveAt(i);
                    }
                }
            }

            pendingStatueHandoffs.Add(record);
            prepareResult = AsfrHandoffPrepareResult.Prepared;
            rejectReason = "none";
            return true;
        }

        /// <summary>
        /// Cancels only a still-Prepared reservation (release refused or recovery start
        /// refused). Nothing was settled or queued, so this restores the exact pre-attempt
        /// state and restores the capacity it reserved.
        /// </summary>
        public bool CancelPreparedStatuePendingHandoff(string statueUid, int pawnId)
        {
            if (string.IsNullOrEmpty(statueUid) || pendingStatueHandoffs == null)
            {
                return false;
            }

            string key = statueUid + "|" + pawnId;
            for (int i = pendingStatueHandoffs.Count - 1; i >= 0; i--)
            {
                AsfrStatuePendingHandoff record = pendingStatueHandoffs[i];
                if (record != null
                    && record.phase == AsfrHandoffPhase.Prepared
                    && string.Equals(record.Key, key, StringComparison.Ordinal))
                {
                    pendingStatueHandoffs.RemoveAt(i);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Marks a Prepared record as physically confirmed (the original Pawn was released
        /// AND recovery started), capturing the event tick and the room classification so
        /// later cold-read continuation uses the original inputs instead of fresh ones.
        /// </summary>
        public bool ConfirmStatuePendingHandoff(string statueUid, int pawnId)
        {
            AsfrStatuePendingHandoff record = FindPendingStatueHandoff(statueUid, pawnId);
            if (record == null)
            {
                return false;
            }

            if (record.phase == AsfrHandoffPhase.Active)
            {
                // Idempotent: an already confirmed record stays confirmed.
                return true;
            }

            if (record.phase != AsfrHandoffPhase.Prepared)
            {
                return false;
            }

            Pawn owner = parent as Pawn;
            if (owner == null || owner.Dead || owner.Destroyed)
            {
                // Do not mutate the Prepared record for a dead/destroyed owner; it stays
                // exactly as reserved for diagnosis / a later valid path.
                return false;
            }

            Room room = null;
            try
            {
                room = owner != null && owner.Spawned ? owner.GetRoom() : null;
            }
            catch
            {
                room = null;
            }

            record.phase = AsfrHandoffPhase.Active;
            record.eventTick = AsfrSolidificationRules.CurrentTick;
            try
            {
                record.roomRoleDefName = room != null && room.Role != null ? room.Role.defName : "None";
                record.roomIsPublic = IsPublicRoom(room);
                record.roomIsPrivate = IsQuietPrivateRoom(room);
            }
            catch
            {
                record.roomRoleDefName = "None";
                record.roomIsPublic = false;
                record.roomIsPrivate = false;
            }

            record.lastError = string.Empty;
            record.waitingSinceTick = -1;
            record.nextAttemptTick = -1;
            return true;
        }

        /// <summary>
        /// Recovery entry used only AFTER physical success was already achieved: guarantees the
        /// independent snapshot is still persisted even if the first Confirm did not stick.
        /// Existing Prepared/Active record -> confirm/idempotent; missing record -> re-prepare
        /// from the snapshot (bounded by the Prepare hard cap Max+1; no record is demoted
        /// here, capacity converges on the following Advance / tick enforcement); already
        /// settled -> nothing to do. Checks every intermediate result and reports failure reason.
        /// </summary>
        public bool EnsureStatuePendingHandoffAfterPhysicalSuccess(
            string statueUid,
            int pawnId,
            AsfrStatuePendingExperienceSummary snapshot,
            Pawn rescuer,
            out string reason)
        {
            reason = "none";
            Pawn owner = parent as Pawn;
            if (owner == null
                || string.IsNullOrEmpty(statueUid)
                || snapshot == null
                || !snapshot.HasAny
                || pawnId != owner.thingIDNumber
                || owner.Dead
                || owner.Destroyed
                || !MindExpansionEligibility.IsEligibleAdult(owner))
            {
                reason = "ownerOrSnapshotInvalid";
                return false;
            }

            AsfrStatuePendingHandoff existing = FindPendingStatueHandoff(statueUid, pawnId);
            if (existing != null)
            {
                if (existing.phase == AsfrHandoffPhase.Prepared)
                {
                    bool confirmedExisting = ConfirmStatuePendingHandoff(statueUid, pawnId);
                    if (!confirmedExisting) reason = "confirmExistingPreparedFailed";
                    return confirmedExisting;
                }

                if (existing.phase == AsfrHandoffPhase.Active)
                {
                    return true;
                }

                // Existing terminal diagnostic for the same key: do NOT remove it here.
                // TryPrepare below supersedes it only after the replacement record is
                // fully built; if Prepare is refused (e.g. capacity) or throws, the old
                // diagnostic remains intact instead of a delete-then-fail double loss.
            }

            string key = statueUid + "|" + pawnId;
            if (settledStatueKeys != null && settledStatueKeys.Contains(key))
            {
                reason = "alreadySettled";
                return true;
            }

            // Transactional: nothing is evicted/demoted here. TryPrepare is reversible, is
            // hard-capped at Max+1 and may temporarily reserve one soft-overflow slot; if it
            // fails the prior state (including any same-key diagnostic) is intact. Capacity
            // is deliberately NOT enforced inside Ensure (that could demote the oldest
            // record before the synchronous Advance gets its chance to complete this one);
            // the following Advance and the tick path enforce it after an attempt.

            AsfrHandoffPrepareResult prepareResult;
            string rejectReason;
            bool prepared = TryPrepareStatuePendingHandoff(
                statueUid,
                pawnId,
                snapshot,
                rescuer,
                out prepareResult,
                out rejectReason);
            if (!prepared)
            {
                if (prepareResult == AsfrHandoffPrepareResult.AlreadySettled)
                {
                    return true;
                }

                if (prepareResult == AsfrHandoffPrepareResult.Rejected
                    && rejectReason != null
                    && rejectReason.StartsWith("pendingRecordAlreadyExists", StringComparison.Ordinal))
                {
                    bool confirmedRetry = ConfirmStatuePendingHandoff(statueUid, pawnId);
                    if (!confirmedRetry) reason = "confirmRetryFailed:" + rejectReason;
                    return confirmedRetry;
                }

                reason = "prepareFailed:" + (rejectReason ?? "unknown");
                Log.Error("[ASFR] Statue pending handoff recovery could not persist the snapshot: key="
                    + key + " reason=" + reason);
                return false;
            }

            bool confirmed = ConfirmStatuePendingHandoff(statueUid, pawnId);
            if (!confirmed) reason = "confirmFailed";
            return confirmed;
        }

        public AsfrStatuePendingHandoff FindPendingStatueHandoff(string statueUid, int pawnId)
        {
            if (string.IsNullOrEmpty(statueUid))
            {
                return null;
            }

            string key = statueUid + "|" + pawnId;
            if (pendingStatueHandoffs != null)
            {
                for (int i = 0; i < pendingStatueHandoffs.Count; i++)
                {
                    AsfrStatuePendingHandoff record = pendingStatueHandoffs[i];
                    if (record != null && string.Equals(record.Key, key, StringComparison.Ordinal))
                    {
                        return record;
                    }
                }
            }

            if (statueHandoffDiagnostics != null)
            {
                for (int i = 0; i < statueHandoffDiagnostics.Count; i++)
                {
                    AsfrStatuePendingHandoff record = statueHandoffDiagnostics[i];
                    if (record != null && string.Equals(record.Key, key, StringComparison.Ordinal))
                    {
                        return record;
                    }
                }
            }

            return null;
        }

        public AsfrStatueHandoffDiagnostics GetHandoffDiagnostics(string statueUid, int pawnId)
        {
            AsfrStatuePendingHandoff record = FindPendingStatueHandoff(statueUid, pawnId);
            if (record == null)
            {
                return null;
            }

            return new AsfrStatueHandoffDiagnostics
            {
                key = record.Key,
                phase = record.phase,
                coreState = record.coreState,
                feedbackState = record.feedbackState,
                primaryState = record.primary != null ? record.primary.state : -1,
                witnessState = record.witness != null ? record.witness.state : -1,
                speakerState = record.speaker != null ? record.speaker.state : -1,
                carrierState = record.carrier != null ? record.carrier.state : -1,
                rescuerState = record.rescuer != null ? record.rescuer.state : -1,
                primaryActorId = record.primary != null ? record.primary.actorThingId : -1,
                witnessActorId = record.witness != null ? record.witness.actorThingId : -1,
                speakerActorId = record.speaker != null ? record.speaker.actorThingId : -1,
                carrierActorId = record.carrier != null ? record.carrier.actorThingId : -1,
                rescuerActorId = record.rescuer != null ? record.rescuer.actorThingId : -1,
                failureCount = record.failureCount,
                attemptCount = record.attemptCount,
                createdTick = record.createdTick,
                eventTick = record.eventTick,
                roomRoleDefName = record.roomRoleDefName ?? string.Empty,
                lastError = record.lastError ?? string.Empty,
                snapshotTotalCount = record.snapshot != null ? record.snapshot.totalCount : 0,
                snapshotIntensity = record.snapshot != null ? record.snapshot.totalIntensity : 0f,
                snapshotBuckets = record.snapshot != null && record.snapshot.buckets != null
                    ? record.snapshot.buckets.Count : 0,
                publicShareIntensity = record.publicShareIntensity,
                privateShareIntensity = record.privateShareIntensity,
                mixedExposureGap = record.mixedExposureGap
            };
        }

        /// <summary>Compact diagnostic text for all unfinished handoff records (read-only).</summary>
        public string DescribePendingStatueHandoffs()
        {
            StringBuilder sb = new StringBuilder();
            AppendHandoffDescriptions(sb, pendingStatueHandoffs);
            AppendHandoffDescriptions(sb, statueHandoffDiagnostics);
            return sb.Length > 0 ? sb.ToString() : "none";
        }

        private static void AppendHandoffDescriptions(
            StringBuilder sb,
            List<AsfrStatuePendingHandoff> list)
        {
            if (list == null)
            {
                return;
            }

            for (int i = 0; i < list.Count; i++)
            {
                AsfrStatuePendingHandoff record = list[i];
                if (record == null)
                {
                    continue;
                }

                if (sb.Length > 0)
                {
                    sb.Append(";");
                }

                sb.Append("key=").Append(record.Key)
                    .Append(",phase=").Append(record.phase)
                    .Append(",core=").Append(record.coreState)
                    .Append(",feedback=").Append(record.feedbackState)
                    .Append(",primary=").Append(record.primary != null ? record.primary.state : -1)
                    .Append(",witness=").Append(record.witness != null ? record.witness.state : -1)
                    .Append(",speaker=").Append(record.speaker != null ? record.speaker.state : -1)
                    .Append(",carrier=").Append(record.carrier != null ? record.carrier.state : -1)
                    .Append(",rescuer=").Append(record.rescuer != null ? record.rescuer.state : -1)
                    .Append(",failures=").Append(record.failureCount)
                    .Append(",attempts=").Append(record.attemptCount)
                    .Append(",eventTick=").Append(record.eventTick)
                    .Append(",error=").Append(record.lastError ?? string.Empty);
            }
        }

        private void MoveHandoffToDiagnostics(AsfrStatuePendingHandoff record)
        {
            if (record == null)
            {
                return;
            }

            if (pendingStatueHandoffs != null)
            {
                pendingStatueHandoffs.Remove(record);
            }

            AddHandoffDiagnostic(record);
        }

        private void AddHandoffDiagnostic(AsfrStatuePendingHandoff record)
        {
            if (record == null)
            {
                return;
            }

            if (statueHandoffDiagnostics == null)
            {
                statueHandoffDiagnostics = new List<AsfrStatuePendingHandoff>();
            }

            for (int i = 0; i < statueHandoffDiagnostics.Count; i++)
            {
                if (ReferenceEquals(statueHandoffDiagnostics[i], record))
                {
                    return;
                }
            }

            statueHandoffDiagnostics.Add(record);
            TrimHandoffDiagnostics();
        }

        private void TrimHandoffDiagnostics()
        {
            if (statueHandoffDiagnostics == null)
            {
                return;
            }

            if (statueHandoffDiagnostics.Count > AsfrStatuePendingHandoff.MaxDiagnosticRecordsPerPawn)
            {
                int drop = statueHandoffDiagnostics.Count - AsfrStatuePendingHandoff.MaxDiagnosticRecordsPerPawn;
                statueHandoffDiagnostics.RemoveRange(0, drop);
                statueHandoffDiagnosticsDropped += drop;
                Log.Warning("[ASFR] Statue handoff diagnostic store full; dropped " + drop
                    + " oldest diagnostic record(s); totalDropped=" + statueHandoffDiagnosticsDropped);
            }
        }

        private void ProcessPendingStatueHandoffs(Pawn owner)
        {
            if (pendingStatueHandoffs == null)
            {
                return;
            }

            // No capacity enforcement at tick START: demoting the oldest record before this
            // pass attempts it could discard a record that would complete (or a Prepared
            // reservation that was never physically attempted). Enforcement runs at the
            // END of this pass, after every record had its chance in this tick.
            if (pendingStatueHandoffs.Count == 0)
            {
                return;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            for (int i = 0; i < pendingStatueHandoffs.Count; )
            {
                AsfrStatuePendingHandoff record = pendingStatueHandoffs[i];
                if (record == null || record.phase == AsfrHandoffPhase.Completed)
                {
                    pendingStatueHandoffs.RemoveAt(i);
                    continue;
                }

                if (record.phase == AsfrHandoffPhase.Failed)
                {
                    pendingStatueHandoffs.RemoveAt(i);
                    AddHandoffDiagnostic(record);
                    continue;
                }

                if (record.phase == AsfrHandoffPhase.Prepared)
                {
                    // Self-heal: a Prepared record whose original Pawn is already released and
                    // no longer fully sealed means physical success happened but the job could
                    // not confirm it (return value ignored or Confirm threw). Activate from the
                    // stored snapshot instead of leaving the record stranded forever.
                    bool released;
                    try
                    {
                        released = owner != null && owner.Spawned && !AsfrApi.IsFullySealed(owner);
                    }
                    catch
                    {
                        released = false;
                    }

                    if (!released)
                    {
                        if (now - record.createdTick >= AsfrStatuePendingHandoff.PreparedStaleTicks)
                        {
                            record.phase = AsfrHandoffPhase.Failed;
                            record.lastError = "preparedButNeverActivated";
                            Log.Warning("[ASFR] Statue pending handoff was prepared but never confirmed by physical release; kept as diagnostic: key="
                                + record.Key);
                            pendingStatueHandoffs.RemoveAt(i);
                            AddHandoffDiagnostic(record);
                            continue;
                        }

                        i++;
                        continue;
                    }

                    ActivatePreparedFromTick(record, owner, now);
                    // Fall through into the Active handling below in this same pass.
                }

                if (record.nextAttemptTick > now)
                {
                    i++;
                    continue;
                }

                if (record.lastFailureTick >= 0
                    && now - record.lastFailureTick < AsfrStatuePendingHandoff.RetryDelayTicks)
                {
                    i++;
                    continue;
                }

                bool advanced;
                try
                {
                    bool applied;
                    advanced = AdvanceStatuePendingHandoffInternal(
                        record.statueUid, record.pawnId, false, out applied);
                }
                catch (Exception ex)
                {
                    RecordHandoffFailure(
                        record, "advanceEntry", ex, now, ref handoffFailureCountedThisPass);
                    if (pendingStatueHandoffs.Contains(record))
                    {
                        i++;
                    }

                    continue;
                }

                // Advance may complete and remove the record, or mark it Failed and move it to
                // the diagnostic store; in both cases the next record shifts into index i.
                if (!pendingStatueHandoffs.Contains(record))
                {
                    continue;
                }

                i++;
            }

            EnforceActiveHandoffCapacity();
        }

        /// <summary>
        /// Keeps the active handoff store bounded at MaxPendingRecordsPerPawn AFTER an
        /// attempt. Prepare hard-caps the store at Max+1; on Cancel the soft-overflow slot
        /// disappears without any demotion. Enforcement demotes only the oldest ACTIVE
        /// record that has already had at least one Advance attempt (attemptCount > 0),
        /// optionally excluding the record a synchronous Advance just attempted: a Prepared
        /// reservation or a never-attempted Active record is never demoted here, so if no
        /// eligible record exists the store may stay at Max+1 until a tick attempts the
        /// records and the tick-end enforcement converges it. Demotion keeps the snapshot
        /// and reason in the bounded diagnostic store (never silent).
        /// </summary>
        private void EnforceActiveHandoffCapacity(
            AsfrStatuePendingHandoff excludeRecord = null)
        {
            if (pendingStatueHandoffs == null)
            {
                return;
            }

            while (pendingStatueHandoffs.Count > AsfrStatuePendingHandoff.MaxPendingRecordsPerPawn)
            {
                AsfrStatuePendingHandoff candidate = null;
                bool removedNull = false;
                for (int i = 0; i < pendingStatueHandoffs.Count; i++)
                {
                    AsfrStatuePendingHandoff record = pendingStatueHandoffs[i];
                    if (record == null)
                    {
                        pendingStatueHandoffs.RemoveAt(i);
                        removedNull = true;
                        break;
                    }

                    if (candidate == null
                        && !ReferenceEquals(record, excludeRecord)
                        && record.phase == AsfrHandoffPhase.Active
                        && record.attemptCount > 0)
                    {
                        candidate = record;
                    }
                }

                if (removedNull)
                {
                    continue;
                }

                if (candidate == null)
                {
                    break;
                }

                candidate.phase = AsfrHandoffPhase.Failed;
                candidate.lastError = "demotedByCapacityAfterAttempt:" + (candidate.lastError ?? "pending");
                Log.Warning("[ASFR] Statue pending handoff active store over capacity after attempt; oldest attempted active record demoted to bounded diagnostics (state kept): key="
                    + candidate.Key);
                MoveHandoffToDiagnostics(candidate);
            }
        }

        private void ActivatePreparedFromTick(
            AsfrStatuePendingHandoff record,
            Pawn owner,
            int now)
        {
            record.phase = AsfrHandoffPhase.Active;
            if (record.eventTick <= 0)
            {
                record.eventTick = record.createdTick;
            }

            Room room = null;
            try
            {
                room = owner != null && owner.Spawned ? owner.GetRoom() : null;
            }
            catch
            {
                room = null;
            }

            try
            {
                record.roomRoleDefName = room != null && room.Role != null ? room.Role.defName : "None";
                record.roomIsPublic = IsPublicRoom(room);
                record.roomIsPrivate = IsQuietPrivateRoom(room);
            }
            catch
            {
                record.roomRoleDefName = "None";
                record.roomIsPublic = false;
                record.roomIsPrivate = false;
            }

            record.lastError = "activatedFromPreparedOnTick";
            record.waitingSinceTick = -1;
            record.nextAttemptTick = -1;
            Log.Warning("[ASFR] Statue pending handoff confirmed by tick self-heal (physical release recorded): key=" + record.Key);
        }

        /// <summary>
        /// Records one stage failure. The retry budget is charged at most ONCE per Advance
        /// pass (<paramref name="failureCountedThisPass"/> is shared by the four stages):
        /// four stage exceptions in one pass update lastError/lastFailureTick and are each
        /// logged, but advance failureCount by one, not four.
        /// </summary>
        private void RecordHandoffFailure(
            AsfrStatuePendingHandoff record,
            string stage,
            Exception exception,
            int now,
            ref bool failureCountedThisPass)
        {
            bool countThisFailure = !failureCountedThisPass;
            if (countThisFailure)
            {
                record.failureCount++;
                failureCountedThisPass = true;
            }

            record.lastFailureTick = now;
            string message = exception != null ? exception.Message : "unknown";
            if (message != null && message.Length > 150)
            {
                message = message.Substring(0, 150);
            }

            record.lastError = stage + ":" + (exception != null ? exception.GetType().Name : "Exception")
                + ":" + message;
            if (countThisFailure
                && record.failureCount >= AsfrStatuePendingHandoff.MaxFailures)
            {
                record.phase = AsfrHandoffPhase.Failed;
                Log.Error("[ASFR] Statue pending handoff retry budget exhausted; kept as unresolved diagnostic: key="
                    + record.Key + " error=" + record.lastError);
                MoveHandoffToDiagnostics(record);
            }
            else
            {
                Log.Warning("[ASFR] Statue pending handoff stage failed (attempt "
                    + record.failureCount + "/" + AsfrStatuePendingHandoff.MaxFailures
                    + (countThisFailure ? string.Empty : "; budget already counted this pass")
                    + "): key=" + record.Key + " error=" + record.lastError);
            }
        }

        private static Pawn ResolveHandoffActor(Pawn owner, int actorThingId)
        {
            if (owner == null || actorThingId < 0)
            {
                return null;
            }

            if (owner.thingIDNumber == actorThingId)
            {
                return owner;
            }

            if (owner.Map == null || owner.Map.mapPawns == null)
            {
                return null;
            }

            IReadOnlyList<Pawn> pawns = owner.Map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p != null && p.thingIDNumber == actorThingId)
                {
                    return p;
                }
            }

            return null;
        }

        private static MindExpansionExperienceRequest BuildHandoffRequest(
            AsfrStatuePendingHandoff record,
            Pawn owner)
        {
            AsfrStatuePendingExperienceSummary pending = record.snapshot
                ?? new AsfrStatuePendingExperienceSummary();
            if (!pending.HasAny)
            {
                // No perceptible contact was recorded. Never send Core a request just to
                // receive its forced minimum intensity, and never turn a silent display into
                // a subjective event.
                return null;
            }

            // Room role alone is only risk. Core's public/shame branch needs an actual
            // third-party witness bound to this same event AND the subject's knowledge
            // (perceived at the time or learned later). A witness from another display or
            // another place/time is not this event's witness.
            bool hasSplitShares = pending.HasSplitShares;
            float rawPublicShare = hasSplitShares && pending.HasSubjectivePublicExposure
                ? pending.publicExposureIntensity
                : 0f;
            float rawPrivateShare = hasSplitShares ? pending.privateExposureIntensity : 0f;
            bool subjectivelyPublic = hasSplitShares
                ? rawPublicShare > 0f
                : (!pending.legacyShareDowngraded && pending.HasSubjectivePublicExposure);
            Pawn witness = null;
            if (subjectivelyPublic)
            {
                AsfrStatuePendingActorBucket witnessBucket = pending.GetPrimaryRecognizedWitnessBucket();
                if (witnessBucket != null
                    && witnessBucket.witnessThingId >= 0
                    && witnessBucket.witnessThingId != record.pawnId
                    && witnessBucket.witnessThingId != witnessBucket.actorThingId)
                {
                    witness = ResolveHandoffActor(owner, witnessBucket.witnessThingId);
                }
            }

            if (witness == owner)
            {
                witness = null;
            }

            return new MindExpansionExperienceRequest
            {
                SourceId = "asfr.statue|" + record.statueUid,
                ExperienceKind = subjectivelyPublic
                    ? MindExpansionExperienceKind.PublicExposure
                    : MindExpansionExperienceKind.ExternalStructured,
                Intensity = pending.GetSettlementIntensity(),
                IsPublicOrWitnessed = subjectivelyPublic,
                PublicShareIntensity = rawPublicShare,
                PrivateShareIntensity = rawPrivateShare,
                WitnessPawn = witness,
                PartnerOrGuidePawn = null,
                HasCognitiveGuidanceEvidence = false,
                DedupeKey = "asfr.statue|" + record.statueUid + "|" + record.pawnId,
                ReasonKey = "MEASFR_Reason_StatueContact"
            };
        }

        private bool AdvanceStatuePendingHandoffInternal(
            string statueUid,
            int pawnId,
            bool enforceCapacityAfterAttempt,
            out bool coreAppliedNow)
        {
            handoffFailureCountedThisPass = false;
            coreAppliedNow = false;
            AsfrStatuePendingHandoff record = FindPendingStatueHandoff(statueUid, pawnId);
            if (record == null)
            {
                return false;
            }

            Pawn owner = parent as Pawn;
            if (owner == null
                || owner.Dead
                || owner.Destroyed
                || record.phase != AsfrHandoffPhase.Active
                || record.pawnId != pawnId
                || owner.thingIDNumber != record.pawnId)
            {
                // No mutation (not even attemptCount / failure budget) for a dead or
                // destroyed owner; the Active record stays exactly as persisted.
                return false;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            record.attemptCount++;
            bool stageError = false;

            // Stage 1: Core settlement. The dedupe key uses this statue UID + original
            // Pawn ID. F6 makes the Core numeric commit + dedupe key atomic, so retrying
            // an exceptional call can never add the axes twice: either the previous
            // numeric part rolled back completely, or the retry sees DuplicateSkipped.
            if (record.coreState == AsfrHandoffCoreState.Pending)
            {
                try
                {
                    MindExpansionExperienceRequest request = BuildHandoffRequest(record, owner);
                    if (request == null)
                    {
                        // No perceptible evidence (silent/legacy ledger): no Core
                        // request is owed and nothing is backfilled. Independent
                        // items below (feedback NotNeeded, legacy primary
                        // NotNeeded, rescuer impression) must still run; failing
                        // the whole record here would lose the rescuer fact.
                        record.coreState = AsfrHandoffCoreState.NotNeeded;
                        record.lastError = "coreNotNeededNoPerceptibleEvidence";
                    }
                    else
                    {

                    MindExpansionExperienceResult result = MindExpansionApi.RecordExperience(owner, request);
                    if (result.Applied)
                    {
                        record.coreState = AsfrHandoffCoreState.Applied;
                        coreAppliedNow = true;
                        record.lastError = result.FollowUpPending ? "coreFollowUpPending" : string.Empty;
                    }
                    else if (result.DuplicateSkipped)
                    {
                        record.coreState = AsfrHandoffCoreState.AlreadySettled;
                        record.lastError = result.FollowUpPending ? "coreFollowUpPending" : string.Empty;
                    }
                    else
                    {
                        record.coreState = AsfrHandoffCoreState.Rejected;
                        record.phase = AsfrHandoffPhase.Failed;
                        record.lastError = "coreRejected:" + (result.ReasonKey ?? "unknown");
                        Log.Warning("[ASFR] Statue pending handoff permanently rejected by Core (kept as diagnostic, no retry): key="
                            + record.Key + " reason=" + record.lastError);
                        MoveHandoffToDiagnostics(record);
                        if (enforceCapacityAfterAttempt)
                        {
                            EnforceActiveHandoffCapacity(record);
                        }

                        return false;
                    }
                    }
                }
                catch (Exception ex)
                {
                    RecordHandoffFailure(record, "core", ex, now, ref handoffFailureCountedThisPass);
                    // Do NOT block the remaining independent items: feedback queue and the
                    // ASFR impressions are still attempted in this same pass; Core stage is
                    // retried later under the failure delay/budget (the record cannot complete
                    // while coreState stays Pending).
                    stageError = true;
                }
            }

            // Stage 2: queue the one-shot first-lucid feedback exactly once, separately from
            // Core numeric state. The bounded FIFO queue never blocks record completion:
            // when full, the new count is coalesced into the newest entry (explicit counter
            // and warning) instead of waiting forever and bricking the active store.
            if (record.feedbackState == AsfrHandoffFeedbackState.Pending)
            {
                try
                {
                    if (record.snapshot != null && record.snapshot.HasAny)
                    {
                        string contactLabel; string voiceLabel; string carryLabel;
                        int anonymousCarryFeel; int recognizedCarryFeel;
                        int facts = AsfrStatueFeedbackFacts.FromSummary(
                            record.snapshot,
                            out contactLabel, out voiceLabel, out carryLabel,
                            out anonymousCarryFeel, out recognizedCarryFeel);
                        // Pure anonymous touch/wipe keeps the existing B1-2 wording exactly.
                        bool legacyOnly = (facts & ~AsfrStatueFeedbackFacts.LegacyAnonymousContactMask) == 0;
                        if (legacyOnly)
                        {
                            facts = 0;
                            contactLabel = voiceLabel = carryLabel = string.Empty;
                            anonymousCarryFeel = recognizedCarryFeel = 0;
                        }

                        EnqueueStatueFeedback(
                            record.statueUid,
                            record.snapshot.totalCount,
                            now,
                            record.snapshot.PerceivedKindMask,
                            facts,
                            contactLabel, voiceLabel, carryLabel,
                            anonymousCarryFeel, recognizedCarryFeel);
                        record.feedbackState = AsfrHandoffFeedbackState.Queued;
                    }
                    else
                    {
                        record.feedbackState = AsfrHandoffFeedbackState.NotNeeded;
                    }
                }
                catch (Exception ex)
                {
                    // Feedback exception must not block the independent impression items.
                    RecordHandoffFailure(record, "feedback", ex, now, ref handoffFailureCountedThisPass);
                    stageError = true;
                }
            }

            // Stage 3: primary contact impression. Only this missing item is written; a
            // later unrelated newer impression for the same Pawn is never overwritten.
            // A missing actor for ONE item never blocks the OTHER independent item.
            bool itemThrew = false;
            if (record.primary != null && record.primary.state == AsfrHandoffItemState.Pending
                && record.primary.role == (int)AsfrImpressionRole.Unknown)
            {
                // Legacy in-flight record: the primary actor was auto-filled from
                // an internal ID without recognition evidence. Never name them.
                record.primary.state = AsfrHandoffItemState.NotNeeded;
            }

            if (record.primary != null && record.primary.state == AsfrHandoffItemState.Pending)
            {
                try
                {
                    Pawn actor = ResolveHandoffActor(owner, record.primary.actorThingId);
                    if (actor == null)
                    {
                        MarkHandoffWaiting(record, "primary", record.primary, record.primary.actorThingId, now);
                    }
                    else
                    {
                        if (!record.primary.evaluated)
                        {
                            AsfrSocialAttitude attitude;
                            float weightFactor;
                            string reactionKey;
                            EvaluateHandoffImpressionReaction(
                                owner,
                                actor,
                                record,
                                record.primary,
                                out attitude,
                                out weightFactor,
                                out reactionKey);
                            record.primary.attitude = (int)attitude;
                            record.primary.weightFactor = weightFactor;
                            record.primary.reasonKey = reactionKey ?? string.Empty;
                            record.primary.actorLabel = actor.LabelShort ?? record.primary.actorLabel;
                            record.primary.evaluated = true;
                        }

                        ApplyHandoffImpression(record, record.primary, actor);
                    }
                }
                catch (Exception ex)
                {
                    RecordHandoffFailure(record, "primaryImpression", ex, now, ref handoffFailureCountedThisPass);
                    // Do NOT return: a primary evaluation/upsert exception must not swallow the
                    // independent rescuer impression. It stays retryable via the failure delay.
                    itemThrew = true;
                }
            }

            // Stage 4: a separately evidenced, personally recognizable third-party witness.
            // This item is never derived from the primary contact actor or from an Admire/
            // PublicDisplay sample belonging to another event.
            if (record.witness != null && record.witness.state == AsfrHandoffItemState.Pending)
            {
                try
                {
                    Pawn actor = ResolveHandoffActor(owner, record.witness.actorThingId);
                    if (actor == null)
                    {
                        MarkHandoffWaiting(record, "witness", record.witness, record.witness.actorThingId, now);
                    }
                    else
                    {
                        if (!record.witness.evaluated)
                        {
                            AsfrSocialAttitude attitude;
                            float weightFactor;
                            string reactionKey;
                            EvaluateHandoffImpressionReaction(
                                owner,
                                actor,
                                record,
                                record.witness,
                                out attitude,
                                out weightFactor,
                                out reactionKey);
                            record.witness.attitude = (int)attitude;
                            record.witness.weightFactor = weightFactor;
                            record.witness.reasonKey = reactionKey ?? string.Empty;
                            record.witness.actorLabel = actor.LabelShort ?? record.witness.actorLabel;
                            record.witness.evaluated = true;
                        }

                        ApplyHandoffImpression(record, record.witness, actor);
                    }
                }
                catch (Exception ex)
                {
                    RecordHandoffFailure(record, "witnessImpression", ex, now, ref handoffFailureCountedThisPass);
                    itemThrew = true;
                }
            }

            // Stage 5: rescuer rescue impression, independent of the primary/witness waits.
            // (B2 speaker and carrier stages are evaluated before this block; see below.)
            if (record.speaker != null && record.speaker.state == AsfrHandoffItemState.Pending)
            {
                try
                {
                    Pawn actor = ResolveHandoffActor(owner, record.speaker.actorThingId);
                    if (actor == null)
                    {
                        MarkHandoffWaiting(record, "speaker", record.speaker, record.speaker.actorThingId, now);
                    }
                    else
                    {
                        if (!record.speaker.evaluated)
                        {
                            AsfrSocialAttitude attitude;
                            float weightFactor;
                            string reactionKey;
                            EvaluateHandoffImpressionReaction(
                                owner,
                                actor,
                                record,
                                record.speaker,
                                out attitude,
                                out weightFactor,
                                out reactionKey);
                            record.speaker.attitude = (int)attitude;
                            record.speaker.weightFactor = weightFactor;
                            record.speaker.reasonKey = reactionKey ?? string.Empty;
                            record.speaker.actorLabel = actor.LabelShort ?? record.speaker.actorLabel;
                            record.speaker.evaluated = true;
                        }

                        ApplyHandoffImpression(record, record.speaker, actor);
                    }
                }
                catch (Exception ex)
                {
                    RecordHandoffFailure(record, "speakerImpression", ex, now, ref handoffFailureCountedThisPass);
                    itemThrew = true;
                }
            }

            if (record.carrier != null && record.carrier.state == AsfrHandoffItemState.Pending)
            {
                try
                {
                    Pawn actor = ResolveHandoffActor(owner, record.carrier.actorThingId);
                    if (actor == null)
                    {
                        MarkHandoffWaiting(record, "carrier", record.carrier, record.carrier.actorThingId, now);
                    }
                    else
                    {
                        if (!record.carrier.evaluated)
                        {
                            AsfrSocialAttitude attitude;
                            float weightFactor;
                            string reactionKey;
                            EvaluateHandoffImpressionReaction(
                                owner,
                                actor,
                                record,
                                record.carrier,
                                out attitude,
                                out weightFactor,
                                out reactionKey);
                            record.carrier.attitude = (int)attitude;
                            record.carrier.weightFactor = weightFactor;
                            record.carrier.reasonKey = reactionKey ?? string.Empty;
                            record.carrier.actorLabel = actor.LabelShort ?? record.carrier.actorLabel;
                            record.carrier.evaluated = true;
                        }

                        ApplyHandoffImpression(record, record.carrier, actor);
                    }
                }
                catch (Exception ex)
                {
                    RecordHandoffFailure(record, "carrierImpression", ex, now, ref handoffFailureCountedThisPass);
                    itemThrew = true;
                }
            }

            if (record.rescuer != null && record.rescuer.state == AsfrHandoffItemState.Pending)
            {
                try
                {
                    if (record.rescuer.role == (int)AsfrImpressionRole.Unknown)
                        record.rescuer.role = (int)AsfrImpressionRole.Rescuer;
                    record.rescuer.sourceKind = (int)AsfrVisitKind.RescueCompleted;
                    Pawn actor = ResolveHandoffActor(owner, record.rescuer.actorThingId);
                    if (actor == null)
                    {
                        MarkHandoffWaiting(record, "rescuer", record.rescuer, record.rescuer.actorThingId, now);
                    }
                    else
                    {
                        if (!record.rescuer.evaluated)
                        {
                            int opinion = owner.relations != null ? owner.relations.OpinionOf(actor) : 0;
                            AsfrSocialAttitude rescuerAttitude = opinion >= -15
                                ? AsfrSocialAttitude.Reassured
                                : AsfrSocialAttitude.Neutral;
                            float rescuerWeight = opinion >= -15 ? 2.20f : 1.00f;
                            record.rescuer.attitude = (int)rescuerAttitude;
                            record.rescuer.weightFactor = rescuerWeight;
                            record.rescuer.reasonKey = "MEASFR_Social_React_RescuedGrateful";
                            record.rescuer.actorLabel = actor.LabelShort ?? record.rescuer.actorLabel;
                            record.rescuer.evaluated = true;
                        }

                        ApplyHandoffImpression(record, record.rescuer, actor);
                    }
                }
                catch (Exception ex)
                {
                    RecordHandoffFailure(record, "rescuerImpression", ex, now, ref handoffFailureCountedThisPass);
                    itemThrew = true;
                }
            }

            bool stillWaiting = (record.primary != null && record.primary.state == AsfrHandoffItemState.Pending)
                || (record.witness != null && record.witness.state == AsfrHandoffItemState.Pending)
                || (record.speaker != null && record.speaker.state == AsfrHandoffItemState.Pending)
                || (record.carrier != null && record.carrier.state == AsfrHandoffItemState.Pending)
                || (record.rescuer != null && record.rescuer.state == AsfrHandoffItemState.Pending);
            if (stillWaiting)
            {
                // nextAttemptTick throttles the next dependency poll; the other item was
                // already processed in this same pass.
                if (enforceCapacityAfterAttempt)
                {
                    EnforceActiveHandoffCapacity(record);
                }

                return false;
            }

            record.waitingSinceTick = -1;
            record.nextAttemptTick = -1;

            if (stageError || itemThrew || record.phase == AsfrHandoffPhase.Failed)
            {
                // Retry after RetryDelayTicks (LastFailureTick) within the failure budget.
                if (enforceCapacityAfterAttempt)
                {
                    EnforceActiveHandoffCapacity(record);
                }

                return false;
            }

            if (record.AllItemsSettled)
            {
                bool anyUnavailable = (record.primary != null
                        && record.primary.state == AsfrHandoffItemState.Unavailable)
                    || (record.witness != null && record.witness.state == AsfrHandoffItemState.Unavailable)
                    || (record.speaker != null && record.speaker.state == AsfrHandoffItemState.Unavailable)
                    || (record.carrier != null && record.carrier.state == AsfrHandoffItemState.Unavailable)
                    || (record.rescuer != null && record.rescuer.state == AsfrHandoffItemState.Unavailable);
                if (anyUnavailable)
                {
                    // A needed item could not be written because its dependency never became
                    // available. The record is kept as a terminal diagnostic (NOT a completed
                    // settlement key); the other independent items were still written above.
                    record.phase = AsfrHandoffPhase.Failed;
                    if (string.IsNullOrEmpty(record.lastError)
                        || !record.lastError.StartsWith("dependencyUnavailable:", StringComparison.Ordinal))
                    {
                        record.lastError = "dependencyUnavailable:record";
                    }

                    Log.Warning("[ASFR] Statue pending handoff partially finished with unavailable dependency; kept as terminal diagnostic: key="
                        + record.Key + " error=" + record.lastError);
                    MoveHandoffToDiagnostics(record);
                    if (enforceCapacityAfterAttempt)
                    {
                        EnforceActiveHandoffCapacity(record);
                    }

                    return false;
                }

                record.phase = AsfrHandoffPhase.Completed;
                record.completedTick = now;
                record.lastFailureTick = -1;
                record.waitingSinceTick = -1;
                record.nextAttemptTick = -1;
                record.lastError = string.Empty;
                RememberSettledStatueKey(record.Key);
                pendingStatueHandoffs.Remove(record);
                if (enforceCapacityAfterAttempt)
                {
                    EnforceActiveHandoffCapacity(record);
                }

                return true;
            }

            if (enforceCapacityAfterAttempt)
            {
                EnforceActiveHandoffCapacity(record);
            }

            return false;
        }

        /// <summary>
        /// Per-item bounded dependency wait. Does NOT block the other item: the caller keeps
        /// evaluating the rest of the record and the polls are throttled to one map scan per
        /// ActorPollTicks. After MaxActorWaitTicks the item is marked Unavailable and the
        /// record becomes a terminal diagnostic that keeps the snapshot and the reason.
        /// </summary>
        private bool MarkHandoffWaiting(
            AsfrStatuePendingHandoff record,
            string role,
            AsfrStatueHandoffImpression item,
            int actorThingId,
            int now)
        {
            if (record.waitingSinceTick < 0)
            {
                record.waitingSinceTick = now;
            }

            record.dependencyPolls++;
            record.nextAttemptTick = now + AsfrStatuePendingHandoff.ActorPollTicks;
            record.lastError = "waitingActor:" + role + ":" + actorThingId;
            int waited = now - record.waitingSinceTick;
            if (waited >= AsfrStatuePendingHandoff.MaxActorWaitTicks)
            {
                item.state = AsfrHandoffItemState.Unavailable;
                record.lastError = "dependencyUnavailable:" + role + ":" + actorThingId
                    + ":waited=" + waited + ":polls=" + record.dependencyPolls;
                Log.Warning("[ASFR] Statue pending handoff dependency unavailable after bounded wait; item marked Unavailable: key="
                    + record.Key + " error=" + record.lastError);
                return false;
            }

            return true;
        }

        /// <summary>Adds one FIFO feedback entry (deduplicated by statue UID). Never blocks the
        /// record: when the bounded queue is full, the new count is coalesced into the newest
        /// entry (explicit counter + warning), so no handoff waits on feedback forever.</summary>
        private bool EnqueueStatueFeedback(
            string statueUid,
            int count,
            int now,
            int kindMask = 0,
            int factMask = 0,
            string contactLabel = null,
            string voiceLabel = null,
            string carryLabel = null,
            int anonymousCarryFeel = 0,
            int recognizedCarryFeel = 0)
        {
            if (pendingStatueFeedbackQueue == null)
            {
                pendingStatueFeedbackQueue = new List<AsfrStatueFeedbackEntry>();
            }

            for (int i = 0; i < pendingStatueFeedbackQueue.Count; i++)
            {
                AsfrStatueFeedbackEntry existing = pendingStatueFeedbackQueue[i];
                if (existing != null && string.Equals(existing.statueUid, statueUid, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            if (pendingStatueFeedbackQueue.Count >= MaxPendingStatueFeedbackEntries)
            {
                AsfrStatueFeedbackEntry last = pendingStatueFeedbackQueue[pendingStatueFeedbackQueue.Count - 1];
                long merged = (long)Mathf.Max(1, last.count) + Mathf.Max(1, count);
                last.count = merged > int.MaxValue ? int.MaxValue : (int)merged;
                last.kindMask |= kindMask & 3;
                if (factMask != 0)
                {
                    if (last.factMask == 0)
                    {
                        if ((last.kindMask & 1) != 0) last.factMask |= AsfrStatueFeedbackFacts.AnonymousTouch;
                        if ((last.kindMask & 2) != 0) last.factMask |= AsfrStatueFeedbackFacts.AnonymousWipe;
                    }


                }

                statueFeedbackCoalesced++;
                Log.Warning("[ASFR] Statue feedback queue full; coalesced new feedback into newest entry (coalesced="
                    + statueFeedbackCoalesced + ") uid=" + statueUid);
                pendingStatueFeedback = true;
                return true;
            }

            pendingStatueFeedbackQueue.Add(new AsfrStatueFeedbackEntry
            {
                statueUid = statueUid ?? string.Empty,
                count = Mathf.Max(1, count),
                queuedTick = now,
                kindMask = kindMask & 3,
                factMask = factMask,
                recognizedLabel = carryLabel ?? string.Empty,
                carryFeel = recognizedCarryFeel,
                contactLabel = contactLabel ?? string.Empty,
                voiceLabel = voiceLabel ?? string.Empty,
                carryLabel = carryLabel ?? string.Empty,
                anonymousCarryFeel = anonymousCarryFeel,
                recognizedCarryFeel = recognizedCarryFeel
            });
            if (pendingStatueFeedbackQueue.Count == 1)
            {
                pendingStatueFeedbackUid = statueUid ?? string.Empty;
                pendingStatueFeedbackCount = Mathf.Max(1, count);
            }

            pendingStatueFeedback = true;
            return true;
        }

        private void ApplyHandoffImpression(
            AsfrStatuePendingHandoff record,
            AsfrStatueHandoffImpression item,
            Pawn actor)
        {
            if (record == null || item == null || actor == null
                || item.state != AsfrHandoffItemState.Pending)
            {
                return;
            }

            if (impressions == null)
            {
                impressions = new List<AsfrSocialImpression>();
            }

            int eventTick = record.eventTick;
            // Historical contact/witness/speaker/carrier entries keep their own location
            // snapshot (empty when unknown); the unseal room is never substituted for them.
            string roomRole = item.role == (int)AsfrImpressionRole.Contact
                    || item.role == (int)AsfrImpressionRole.Witness
                    || item.role == (int)AsfrImpressionRole.Speaker
                    || item.role == (int)AsfrImpressionRole.Carrier
                ? (item.locationRoleDefName ?? string.Empty)
                : (record.roomRoleDefName ?? string.Empty);
            string reactionKey = item.reasonKey ?? string.Empty;
            AsfrImpressionRole role = item.role == (int)AsfrImpressionRole.Unknown
                ? AsfrImpressionRole.Contact
                : (AsfrImpressionRole)item.role;

            for (int i = 0; i < impressions.Count; i++)
            {
                AsfrSocialImpression existing = impressions[i];
                if (existing == null || !ImpressionBelongsTo(existing, actor, actor.LabelShort ?? item.actorLabel ?? "?", role))
                {
                    continue;
                }

                // This exact handoff impression is already present (e.g. the write
                // happened before an interrupted stage update): do not renew it.
                if (existing.lastEventTick == eventTick
                    && string.Equals(existing.reasonKey, reactionKey, StringComparison.Ordinal)
                    && string.Equals(existing.roomRoleDefName, roomRole, StringComparison.Ordinal))
                {
                    item.state = AsfrHandoffItemState.Done;
                    item.appliedTick = eventTick;
                    return;
                }

                // A newer (or same-tick unrelated) impression exists: never overwrite it
                // with this older pending item.
                if (existing.lastEventTick > eventTick
                    || (existing.lastEventTick == eventTick
                        && !string.Equals(existing.reasonKey, reactionKey, StringComparison.Ordinal)))
                {
                    item.state = AsfrHandoffItemState.Superseded;
                    item.appliedTick = eventTick;
                    return;
                }

                break;
            }

            // Write through the same impression writer used by the legacy handoff, with
            // the ORIGINAL event tick (never the resume tick) so a resumed write does not
            // renew or overwrite an unrelated newer impression.
            bool applied = UpsertImpression(
                actor,
                (AsfrSocialAttitude)item.attitude,
                item.weightFactor,
                reactionKey,
                roomRole,
                eventTick,
                role);
            item.state = applied ? AsfrHandoffItemState.Done : AsfrHandoffItemState.Superseded;
            item.appliedTick = eventTick;
        }

        private static bool ImpressionBelongsTo(
            AsfrSocialImpression existing,
            Pawn actor,
            string actorLabel,
            AsfrImpressionRole role)
        {
            if (existing.role != role)
            {
                return false;
            }

            if (existing.otherPawn == actor)
            {
                return true;
            }

            return existing.otherPawn == null
                && !string.IsNullOrEmpty(existing.otherLabel)
                && string.Equals(existing.otherLabel, actorLabel, StringComparison.Ordinal);
        }

        /// <summary>
        /// Advances one Active handoff record. Returns true when the record completed and
        /// was removed, false when it is still pending/failed. <paramref name="coreAppliedNow"/>
        /// is true only when this call's Core settlement returned Applied (legacy callers'
        /// "settled exactly once by this call" contract).
        /// </summary>
        public bool AdvanceStatuePendingHandoff(string statueUid, int pawnId)
        {
            bool applied;
            return AdvanceStatuePendingHandoffInternal(statueUid, pawnId, true, out applied);
        }

        public bool AdvanceStatuePendingHandoff(string statueUid, int pawnId, out bool coreAppliedNow)
        {
            return AdvanceStatuePendingHandoffInternal(statueUid, pawnId, true, out coreAppliedNow);
        }

        /// <summary>
        /// Legacy direct-call entry preserved for existing callers/tests. It prepares an
        /// independent snapshot record, confirms it immediately (direct callers are outside
        /// the JobDriver release flow) and advances it through the same staged handoff.
        /// Returns true only when this call itself applied the Core settlement.
        /// </summary>
        public bool ReceiveStatuePendingExperience(
            string statueUid,
            int releasedPawnId,
            AsfrStatuePendingExperienceSummary pending,
            Pawn rescuer)
        {
            Pawn owner = parent as Pawn;
            if (owner == null
                || string.IsNullOrEmpty(statueUid)
                || releasedPawnId != owner.thingIDNumber
                || pending == null
                || !pending.HasAny
                || owner.Dead
                || owner.Destroyed
                || !MindExpansionEligibility.IsEligibleAdult(owner))
            {
                return false;
            }

            AsfrHandoffPrepareResult prepareResult;
            string rejectReason;
            bool prepared = TryPrepareStatuePendingHandoff(
                statueUid,
                releasedPawnId,
                pending,
                rescuer,
                out prepareResult,
                out rejectReason);
            if (!prepared)
            {
                return false;
            }

            if (!ConfirmStatuePendingHandoff(statueUid, releasedPawnId))
            {
                CancelPreparedStatuePendingHandoff(statueUid, releasedPawnId);
                return false;
            }

            bool coreAppliedNow;
            AdvanceStatuePendingHandoffInternal(statueUid, releasedPawnId, true, out coreAppliedNow);
            return coreAppliedNow;
        }

        private void RememberSettledStatueKey(string key)
        {
            if (settledStatueKeys == null)
            {
                settledStatueKeys = new List<string>();
            }

            if (settledStatueKeys.Contains(key))
            {
                return;
            }

            settledStatueKeys.Add(key);
            if (settledStatueKeys.Count > MaxSettledStatueKeys)
            {
                settledStatueKeys.RemoveRange(0, settledStatueKeys.Count - MaxSettledStatueKeys);
            }
        }

        private static Pawn ResolveActor(Pawn owner, AsfrStatuePendingActorBucket bucket)
        {
            if (owner == null
                || bucket == null
                || bucket.actorThingId < 0
                || owner.Map == null
                || owner.Map.mapPawns == null)
            {
                return null;
            }

            IReadOnlyList<Pawn> pawns = owner.Map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p != null && p.thingIDNumber == bucket.actorThingId)
                {
                    return p;
                }
            }

            return null;
        }

        public bool RecordExperience(Pawn visitor, AsfrVisitKind kind, Room room)
        {
            Pawn owner = parent as Pawn;
            if (owner == null
                || visitor == null
                || visitor == owner
                || !MindExpansionEligibility.IsEligibleAdult(owner))
            {
                return false;
            }

            // Only settle during an active solidification/sealed episode (or real rescue of solidified pawn).
            Hediff_AsfrSolidification solid;
            if (!AsfrApi.TryGet(owner, out solid))
            {
                return false;
            }

            if (kind != AsfrVisitKind.RescueCompleted && !solid.IsFullySealed)
            {
                return false;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            // Strict once-per-event deduplication (survives save/reload).
            for (int i = recentVisits.Count - 1; i >= 0; i--)
            {
                AsfrVisitRecord existing = recentVisits[i];
                if (existing != null
                    && existing.visitor == visitor
                    && existing.kind == kind
                    && now - existing.tick >= 0
                    && now - existing.tick < DuplicateEventCooldownTicks)
                {
                    return false;
                }
            }

            bool canPerceive = owner.health != null
                && owner.health.capacities != null
                && owner.health.capacities.CanBeAwake;

            string roomRole = room != null && room.Role != null
                ? room.Role.defName
                : "None";

            if (kind != AsfrVisitKind.RescueCompleted && solid.IsFullySealed)
            {
                // B2-Fix 6.5 legacy display stand: silent nearby presence, Admire and DwellWitness
                // never create a subjective memory or named impression. A real completed Wipe
                // strictly checks perception capability (canPerceive) first.
                if (kind != AsfrVisitKind.Wipe)
                {
                    return false;
                }

                if (!canPerceive)
                {
                    // Objective action record only: zero subjective experience or impression.
                    recentVisits.Add(new AsfrVisitRecord
                    {
                        visitor = visitor,
                        visitorLabel = visitor.LabelShort ?? "?",
                        kind = kind,
                        roomRoleDefName = roomRole,
                        tick = now,
                        perceived = false,
                        attitude = AsfrSocialAttitude.Neutral,
                        reactionKey = "MEASFR_Social_Unperceived"
                    });
                    if (recentVisits.Count > MaxVisitRecords)
                    {
                        recentVisits.RemoveRange(0, recentVisits.Count - MaxVisitRecords);
                    }

                    return true;
                }

                // Perceivable legacy Wipe: reuse same-seal-cycle living statue ledger once if
                // traceable; never forge a statue, second ledger, named impression, or room shame.
                Thing_AsfrLivingStatue activeStatue;
                if (Thing_AsfrLivingStatue.TryGetStatueForPawn(owner, out activeStatue)
                    && activeStatue != null
                    && !activeStatue.Destroyed
                    && activeStatue.OriginalPawnId == owner.thingIDNumber
                    && !string.IsNullOrEmpty(activeStatue.StatueUid))
                {
                    string roomLabel = room != null && !room.PsychologicallyOutdoors && room.Role != null
                        ? room.Role.label
                        : MindExpansionText.T("MEASFR_Stand_Outdoors");
                    AsfrPendingContactEvidence ev = AsfrPendingContactEvidence.ForContactInRoom(room);
                    activeStatue.RecordObjectiveEvent("MEASFR_StatueEvt_Wiped", visitor.LabelShort ?? "?", roomLabel);
                    activeStatue.RecordPendingInteraction(AsfrStatueInteractionKind.Wipe, visitor, roomLabel, ev);
                }

                recentVisits.Add(new AsfrVisitRecord
                {
                    visitor = visitor,
                    visitorLabel = "?",
                    kind = kind,
                    roomRoleDefName = roomRole,
                    tick = now,
                    perceived = true,
                    attitude = AsfrSocialAttitude.Neutral,
                    reactionKey = "MEASFR_Social_React_SealedAnonymousContact"
                });
                if (recentVisits.Count > MaxVisitRecords)
                {
                    recentVisits.RemoveRange(0, recentVisits.Count - MaxVisitRecords);
                }

                return true;
            }

            AsfrSocialAttitude attitude = AsfrSocialAttitude.Neutral;
            float weightFactor = 1f;
            string reactionKey = "MEASFR_Social_Unperceived";

            if (canPerceive)
            {
                EvaluateSubjectiveReaction(
                    owner,
                    visitor,
                    kind,
                    room,
                    out attitude,
                    out weightFactor,
                    out reactionKey);
            }

            AsfrVisitRecord record = new AsfrVisitRecord
            {
                visitor = visitor,
                visitorLabel = visitor.LabelShort ?? "?",
                kind = kind,
                roomRoleDefName = roomRole,
                tick = now,
                perceived = canPerceive,
                attitude = attitude,
                reactionKey = reactionKey
            };

            recentVisits.Add(record);
            if (recentVisits.Count > MaxVisitRecords)
            {
                recentVisits.RemoveRange(0, recentVisits.Count - MaxVisitRecords);
            }

            if (canPerceive && attitude != AsfrSocialAttitude.Neutral)
            {
                UpsertImpression(
                    visitor,
                    attitude,
                    weightFactor,
                    reactionKey,
                    roomRole,
                    now,
                    RoleForLegacyVisit(kind));
            }

            return true;
        }

        public float GetChitchatWeightFactor(Pawn recipient, out string reasonKey)
        {
            reasonKey = null;
            Pawn owner = parent as Pawn;
            if (owner == null || recipient == null || impressions == null || impressions.Count == 0)
            {
                return 1f;
            }

            // Social talk consequence applies after unsealing (when able to interact normally).
            if (AsfrApi.IsFullySealed(owner))
            {
                return 1f;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            AsfrSocialImpression selected = SelectStrongestActiveImpression(recipient, now, true);
            if (selected != null)
            {
                reasonKey = selected.reasonKey;
                if (selected.chitchatWeightFactor <= 0f)
                {
                    return 0f;
                }

                return Mathf.Clamp(selected.chitchatWeightFactor, 0.2f, 3.0f);
            }

            return 1f;
        }

        public AsfrSocialImpression GetActiveImpressionFor(Pawn other)
        {
            if (other == null || impressions == null)
            {
                return null;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            return SelectStrongestActiveImpression(other, now, true);
        }

        /// <summary>
        /// B3-1 read-only preference input: the visitor's own currently active, attributed
        /// impression of the exact original person. This reuses the existing salience
        /// selector without pruning, renewing, or writing any impression. The explicit
        /// non-null guard is required because the shared selector intentionally treats a
        /// null filterOther as "any person"; that mode must never be used for an exhibit.
        /// Anonymous labels, other people, expired records and neutral records all return
        /// the neutral weight. Only attitude direction is used; chitchat blocking is not
        /// an automatic ban on admiration.
        /// </summary>
        internal float GetAdmireWeightForOriginal(Pawn originalPawn, int now)
        {
            if (originalPawn == null || impressions == null || impressions.Count == 0)
            {
                return AsfrAdmirePreferenceRules.NeutralWeight;
            }

            AsfrSocialImpression selected = SelectStrongestActiveImpressionFromList(
                impressions,
                originalPawn,
                now,
                false);
            if (selected == null || !ReferenceEquals(selected.otherPawn, originalPawn))
            {
                return AsfrAdmirePreferenceRules.NeutralWeight;
            }

            return AsfrAdmirePreferenceRules.WeightForAttitude(selected.attitude);
        }

        /// <summary>
        /// Single shared salience selector (B2-Fix 6.4): multiple independent roles for the same
        /// person coexist as facts without multiplying weights. Non-neutral beats neutral; explicit
        /// zero blocking (factor &lt;= 0) is handled separately and wins over any positive factor;
        /// positive factors compare abs(log(factor)) so strong avoidance (e.g. 0.35, |ln|=1.0498)
        /// beats milder reassurance (e.g. 1.60, |ln|=0.4700). Ties break deterministically by
        /// recency of valid evidence (lastEventTick), role priority, and stable key.
        /// </summary>
        public static bool IsMoreSalientImpression(
            AsfrSocialImpression candidate,
            AsfrSocialImpression incumbent)
        {
            if (candidate == null) return false;
            if (incumbent == null) return true;

            bool candNonNeutral = candidate.attitude != AsfrSocialAttitude.Neutral;
            bool incNonNeutral = incumbent.attitude != AsfrSocialAttitude.Neutral;
            if (candNonNeutral != incNonNeutral)
            {
                return candNonNeutral;
            }

            bool candZeroBlock = candidate.chitchatWeightFactor <= 0f;
            bool incZeroBlock = incumbent.chitchatWeightFactor <= 0f;
            if (candZeroBlock != incZeroBlock)
            {
                return candZeroBlock;
            }

            if (!candZeroBlock)
            {
                double candMag = Math.Abs(Math.Log(Math.Max(candidate.chitchatWeightFactor, 1e-6f)));
                double incMag = Math.Abs(Math.Log(Math.Max(incumbent.chitchatWeightFactor, 1e-6f)));
                if (Math.Abs(candMag - incMag) > 1e-5)
                {
                    return candMag > incMag;
                }
            }

            if (candidate.lastEventTick != incumbent.lastEventTick)
            {
                return candidate.lastEventTick > incumbent.lastEventTick;
            }

            int candRole = RolePriority(candidate.role);
            int incRole = RolePriority(incumbent.role);
            if (candRole != incRole)
            {
                return candRole > incRole;
            }

            return string.CompareOrdinal(StableImpressionTieKey(candidate), StableImpressionTieKey(incumbent)) > 0;
        }

        private static string StableImpressionTieKey(AsfrSocialImpression imp)
        {
            if (imp == null) return string.Empty;
            int id = imp.otherPawn != null ? imp.otherPawn.thingIDNumber : -1;
            return id.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "|" + ((int)imp.role).ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "|" + (imp.reasonKey ?? string.Empty);
        }

        public static AsfrSocialImpression SelectStrongestActiveImpressionFromList(
            List<AsfrSocialImpression> list,
            Pawn filterOther,
            int now,
            bool pruneExpired)
        {
            if (list == null || list.Count == 0)
            {
                return null;
            }

            AsfrSocialImpression best = null;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                AsfrSocialImpression imp = list[i];
                if (imp == null || imp.expiresTick <= now)
                {
                    if (pruneExpired) list.RemoveAt(i);
                    continue;
                }

                if (filterOther != null && imp.otherPawn != filterOther)
                {
                    continue;
                }

                if (IsMoreSalientImpression(imp, best))
                {
                    best = imp;
                }
            }

            return best;
        }

        private AsfrSocialImpression SelectStrongestActiveImpression(Pawn other, int now, bool pruneExpired)
        {
            if (other == null)
            {
                return null;
            }

            return SelectStrongestActiveImpressionFromList(impressions, other, now, pruneExpired);
        }

        private static int RolePriority(AsfrImpressionRole role)
        {
            switch (role)
            {
                case AsfrImpressionRole.Carrier: return 5;
                case AsfrImpressionRole.Speaker: return 4;
                case AsfrImpressionRole.Rescuer: return 3;
                case AsfrImpressionRole.Witness: return 2;
                case AsfrImpressionRole.Contact: return 1;
                default: return 0;
            }
        }

        public override string CompInspectStringExtra()
        {
            Pawn owner = parent as Pawn;
            if (owner == null || !MindExpansionEligibility.IsEligibleAdult(owner))
            {
                return null;
            }

            int now = AsfrSolidificationRules.CurrentTick;
            bool isSealed = AsfrApi.IsFullySealed(owner);
            AsfrVisitRecord latest = recentVisits != null && recentVisits.Count > 0
                ? recentVisits[recentVisits.Count - 1]
                : null;

            AsfrSocialImpression activeImp = SelectStrongestActiveImpressionFromList(impressions, null, now, false);

            if (!isSealed && activeImp == null)
            {
                return null;
            }

            StringBuilder sb = new StringBuilder();
            if (isSealed)
            {
                if (latest != null)
                {
                    string visitorName = latest.reactionKey == "MEASFR_Social_React_SealedAnonymousContact"
                        ? (string.IsNullOrEmpty(latest.visitorLabel) ? "?" : latest.visitorLabel)
                        : (latest.visitor != null ? latest.visitor.LabelShort : latest.visitorLabel);
                    sb.Append(MindExpansionText.T(
                        "MEASFR_Social_InspectLatest",
                        recentVisits.Count,
                        visitorName,
                        MindExpansionText.T(VisitKindKey(latest.kind)),
                        MindExpansionText.T(latest.reactionKey)));
                }
                else
                {
                    sb.Append(MindExpansionText.T("MEASFR_Social_InspectNoVisits"));
                }
            }
            else if (activeImp != null)
            {
                string otherName = activeImp.otherPawn != null ? activeImp.otherPawn.LabelShort : activeImp.otherLabel;
                sb.Append(MindExpansionText.T(
                    "MEASFR_Social_InspectPostUnseal",
                    otherName,
                    MindExpansionText.T(activeImp.reasonKey),
                    Mathf.RoundToInt(activeImp.chitchatWeightFactor * 100f)));
            }

            return sb.Length > 0 ? sb.ToString() : null;
        }

        private bool UpsertImpression(
            Pawn visitor,
            AsfrSocialAttitude attitude,
            float weightFactor,
            string reasonKey,
            string roomRole,
            int now,
            AsfrImpressionRole role = AsfrImpressionRole.Unknown)
        {
            if (impressions == null)
            {
                impressions = new List<AsfrSocialImpression>();
            }

            for (int i = 0; i < impressions.Count; i++)
            {
                AsfrSocialImpression imp = impressions[i];
                if (imp != null && imp.otherPawn == visitor && imp.role == role)
                {
                    bool existingActiveStrong = imp.expiresTick > now
                        && imp.attitude != AsfrSocialAttitude.Neutral;
                    if (attitude == AsfrSocialAttitude.Neutral && existingActiveStrong)
                    {
                        // A neutral new record is not evidence strong enough to erase or
                        // renew an active non-neutral impression of the same person+role.
                        return false;
                    }

                    imp.otherLabel = visitor.LabelShort ?? imp.otherLabel;
                    imp.attitude = attitude;
                    imp.chitchatWeightFactor = weightFactor;
                    imp.lastEventTick = now;
                    imp.expiresTick = now + ImpressionDurationTicks;
                    imp.reasonKey = reasonKey;
                    imp.roomRoleDefName = roomRole;
                    return true;
                }
            }

            impressions.Add(new AsfrSocialImpression
            {
                otherPawn = visitor,
                otherLabel = visitor.LabelShort ?? "?",
                role = role,
                attitude = attitude,
                chitchatWeightFactor = weightFactor,
                lastEventTick = now,
                expiresTick = now + ImpressionDurationTicks,
                reasonKey = reasonKey,
                roomRoleDefName = roomRole
            });
            return true;
        }

        private static void EvaluateSubjectiveReaction(
            Pawn owner,
            Pawn visitor,
            AsfrVisitKind kind,
            Room room,
            out AsfrSocialAttitude attitude,
            out float weightFactor,
            out string reactionKey)
        {
            EvaluateSubjectiveReactionCore(
                owner,
                visitor,
                kind,
                IsPublicRoom(room),
                IsQuietPrivateRoom(room),
                out attitude,
                out weightFactor,
                out reactionKey);
        }

        private static AsfrVisitKind VisitKindForPerception(AsfrStatueInteractionKind kind)
        {
            switch (kind)
            {
                case AsfrStatueInteractionKind.Wipe:
                    return AsfrVisitKind.Wipe;
                case AsfrStatueInteractionKind.Admire:
                    return AsfrVisitKind.Admire;
                case AsfrStatueInteractionKind.PublicDisplay:
                    return AsfrVisitKind.DwellWitness;
                case AsfrStatueInteractionKind.Carry:
                    return AsfrVisitKind.Carry;
                case AsfrStatueInteractionKind.Whisper:
                    return AsfrVisitKind.Whisper;
                default:
                    return AsfrVisitKind.Touch;
            }
        }

        private static AsfrImpressionRole RoleForLegacyVisit(AsfrVisitKind kind)
        {
            switch (kind)
            {
                case AsfrVisitKind.Wipe:
                case AsfrVisitKind.Touch:
                    return AsfrImpressionRole.Contact;
                case AsfrVisitKind.RescueCompleted:
                    return AsfrImpressionRole.Rescuer;
                case AsfrVisitKind.Whisper:
                    return AsfrImpressionRole.Speaker;
                case AsfrVisitKind.Carry:
                    return AsfrImpressionRole.Carrier;
                case AsfrVisitKind.Admire:
                case AsfrVisitKind.DwellWitness:
                    return AsfrImpressionRole.Witness;
                default:
                    return AsfrImpressionRole.Unknown;
            }
        }

        /// <summary>
        /// Evaluates one handoff impression from the SAME recorded evidence, never from the
        /// room where the statue happened to be unsealed. Old in-flight B1-1 records with
        /// role=Unknown/Admire fall back to the historical wrapper for compatibility only.
        /// </summary>
        private static void EvaluateHandoffImpressionReaction(
            Pawn owner,
            Pawn actor,
            AsfrStatuePendingHandoff record,
            AsfrStatueHandoffImpression item,
            out AsfrSocialAttitude attitude,
            out float weightFactor,
            out string reactionKey)
        {
            AsfrImpressionRole role = item.role == (int)AsfrImpressionRole.Unknown
                ? AsfrImpressionRole.Contact
                : (AsfrImpressionRole)item.role;
            AsfrVisitKind sourceKind = (AsfrVisitKind)item.sourceKind;

            if (role == AsfrImpressionRole.Rescuer || sourceKind == AsfrVisitKind.RescueCompleted)
            {
                EvaluateSubjectiveReactionCore(
                    owner,
                    actor,
                    AsfrVisitKind.RescueCompleted,
                    false,
                    false,
                    out attitude,
                    out weightFactor,
                    out reactionKey);
                return;
            }

            AsfrEvidenceState locationRisk = (AsfrEvidenceState)item.locationRisk;
            AsfrExposureKnowledge exposure = (AsfrExposureKnowledge)item.exposureKnowledge;
            AsfrEvidenceState actualWitness = (AsfrEvidenceState)item.actualThirdPartyWitness;
            bool publiclyExposed = actualWitness == AsfrEvidenceState.Yes
                && (exposure == AsfrExposureKnowledge.PerceivedAtTime
                    || exposure == AsfrExposureKnowledge.LearnedLater);

            if (role == AsfrImpressionRole.Speaker || sourceKind == AsfrVisitKind.Whisper)
            {
                // B2-Fix 6.2: voice recognition is NOT unconditional trust/reassurance.
                // Attitude is derived from relationship basis; lacking basis stays Neutral
                // while preserving the recognition fact.
                EvaluateRecognizedVoiceReaction(owner, actor, out attitude, out weightFactor, out reactionKey);
                return;
            }

            if (role == AsfrImpressionRole.Carrier || sourceKind == AsfrVisitKind.Carry)
            {
                EvaluateRecognizedCarrierReaction(
                    owner,
                    actor,
                    locationRisk,
                    publiclyExposed,
                    out attitude,
                    out weightFactor,
                    out reactionKey);
                return;
            }

            if (role == AsfrImpressionRole.Witness)
            {
                // Watching is a separate role; it is never labelled as touching. Reuse
                // the existing observed/public thresholds, driven only by evidence.
                EvaluateSubjectiveReactionCore(
                    owner,
                    actor,
                    AsfrVisitKind.Admire,
                    publiclyExposed,
                    locationRisk == AsfrEvidenceState.No,
                    out attitude,
                    out weightFactor,
                    out reactionKey);
                return;
            }

            if (item.role == (int)AsfrImpressionRole.Unknown
                && (sourceKind == AsfrVisitKind.Admire || sourceKind == AsfrVisitKind.DwellWitness))
            {
                // Compatibility for an old in-flight prepared record only.
                EvaluateSubjectiveReactionCore(
                    owner,
                    actor,
                    sourceKind,
                    record.roomIsPublic,
                    record.roomIsPrivate,
                    out attitude,
                    out weightFactor,
                    out reactionKey);
                return;
            }

            if (sourceKind == AsfrVisitKind.Touch || sourceKind == AsfrVisitKind.Wipe)
            {
                EvaluateRecognizedContactReaction(
                    owner,
                    actor,
                    sourceKind,
                    locationRisk,
                    publiclyExposed,
                    out attitude,
                    out weightFactor,
                    out reactionKey);
                return;
            }

            // Unknown original kind must never be upgraded to Admire; stay neutral.
            attitude = AsfrSocialAttitude.Neutral;
            weightFactor = 1.00f;
            reactionKey = "MEASFR_Social_React_ObservedCalm";
        }

        /// <summary>
        /// Named-contact reaction keyed by the actual completed behaviour. Touch and Wipe
        /// stay different; public embarrassment requires evidenced exposure, not a room.
        /// Coefficients reuse the existing thresholds/weights, no new balance axis.
        /// </summary>
        private static void EvaluateRecognizedContactReaction(
            Pawn owner,
            Pawn actor,
            AsfrVisitKind sourceKind,
            AsfrEvidenceState locationRisk,
            bool publiclyExposed,
            out AsfrSocialAttitude attitude,
            out float weightFactor,
            out string reactionKey)
        {
            int opinion = owner.relations != null ? owner.relations.OpinionOf(actor) : 0;
            MindExpansionDiagnostics diag = MindExpansionApi.GetDiagnostics(owner);

            if (sourceKind == AsfrVisitKind.Wipe)
            {
                if (opinion >= 15 || diag.Stage >= CorruptionStage.Reckless)
                {
                    attitude = AsfrSocialAttitude.Reassured;
                    weightFactor = 1.85f;
                    reactionKey = "MEASFR_Social_React_WipeReassured";
                }
                else if (publiclyExposed || diag.Stage == CorruptionStage.Resistant)
                {
                    attitude = AsfrSocialAttitude.Embarrassed;
                    weightFactor = 0.40f;
                    reactionKey = "MEASFR_Social_React_WipeUneasy";
                }
                else
                {
                    attitude = AsfrSocialAttitude.Neutral;
                    weightFactor = 1.00f;
                    reactionKey = "MEASFR_Social_React_WipeNeutral";
                }

                return;
            }

            // Recognized Touch, distinct from Wipe and never routed through Admire.
            if (publiclyExposed)
            {
                if (diag.Stage >= CorruptionStage.Indulgent && opinion >= 10)
                {
                    attitude = AsfrSocialAttitude.Reassured;
                    weightFactor = 1.60f;
                    reactionKey = "MEASFR_Social_React_TouchPublicIndulgent";
                }
                else
                {
                    attitude = AsfrSocialAttitude.Embarrassed;
                    weightFactor = 0.35f;
                    reactionKey = "MEASFR_Social_React_TouchPublicExposed";
                }

                return;
            }

            if (locationRisk == AsfrEvidenceState.No
                && (opinion >= 15 || diag.Stage >= CorruptionStage.Reckless))
            {
                attitude = AsfrSocialAttitude.Reassured;
                weightFactor = 1.75f;
                reactionKey = "MEASFR_Social_React_TouchQuietReassured";
                return;
            }

            if (diag.Stage == CorruptionStage.Resistant && opinion < 15)
            {
                attitude = AsfrSocialAttitude.Embarrassed;
                weightFactor = 0.50f;
                reactionKey = "MEASFR_Social_React_TouchAwkward";
                return;
            }

            attitude = AsfrSocialAttitude.Neutral;
            weightFactor = 1.00f;
            reactionKey = "MEASFR_Social_React_TouchCalm";
        }

        /// <summary>
        /// B2-Fix 6.2: separates voice recognition from attitude/trust. Recognizing a disliked
        /// or feared voice produces unease (0.50), recognizing a genuinely trusted voice gives
        /// reassurance (1.60), and lacking strong attitude basis stays Neutral (1.00).
        /// </summary>
        public static void EvaluateRecognizedVoiceReactionForOpinion(
            int opinion,
            out AsfrSocialAttitude attitude,
            out float weightFactor,
            out string reactionKey)
        {
            if (opinion <= -15)
            {
                attitude = AsfrSocialAttitude.Embarrassed;
                weightFactor = 0.50f;
                reactionKey = "MEASFR_Social_React_RecognizedVoiceUneasy";
                return;
            }

            if (opinion >= 25)
            {
                attitude = AsfrSocialAttitude.Reassured;
                weightFactor = 1.60f;
                reactionKey = "MEASFR_Social_React_RecognizedVoiceReassured";
                return;
            }

            attitude = AsfrSocialAttitude.Neutral;
            weightFactor = 1.00f;
            reactionKey = "MEASFR_Social_React_RecognizedVoice";
        }

        private static void EvaluateRecognizedVoiceReaction(
            Pawn owner,
            Pawn actor,
            out AsfrSocialAttitude attitude,
            out float weightFactor,
            out string reactionKey)
        {
            int opinion = owner != null && actor != null && owner.relations != null
                ? owner.relations.OpinionOf(actor)
                : 0;
            EvaluateRecognizedVoiceReactionForOpinion(opinion, out attitude, out weightFactor, out reactionKey);
        }

        /// <summary>
        /// B2-Fix 6.2: recognized carrier evaluated strictly from knowable facts (the carrying
        /// act, relationship opinion, and psychological stage). Unknown carry location is never
        /// treated as private or public.
        /// </summary>
        public static void EvaluateRecognizedCarrierReactionForState(
            int opinion,
            CorruptionStage stage,
            out AsfrSocialAttitude attitude,
            out float weightFactor,
            out string reactionKey)
        {
            if (opinion <= -15)
            {
                attitude = AsfrSocialAttitude.Embarrassed;
                weightFactor = 0.35f;
                reactionKey = "MEASFR_Social_React_CarriedUneasy";
                return;
            }

            if (opinion >= 25 || (opinion >= 15 && stage >= CorruptionStage.Reckless))
            {
                attitude = AsfrSocialAttitude.Reassured;
                weightFactor = 1.75f;
                reactionKey = "MEASFR_Social_React_CarriedKindly";
                return;
            }

            if (stage == CorruptionStage.Resistant && opinion < 15)
            {
                attitude = AsfrSocialAttitude.Embarrassed;
                weightFactor = 0.50f;
                reactionKey = "MEASFR_Social_React_CarriedUneasy";
                return;
            }

            attitude = AsfrSocialAttitude.Neutral;
            weightFactor = 1.00f;
            reactionKey = "MEASFR_Social_React_CarriedCalm";
        }

        private static void EvaluateRecognizedCarrierReaction(
            Pawn owner,
            Pawn actor,
            AsfrEvidenceState locationRisk,
            bool publiclyExposed,
            out AsfrSocialAttitude attitude,
            out float weightFactor,
            out string reactionKey)
        {
            int opinion = owner != null && actor != null && owner.relations != null
                ? owner.relations.OpinionOf(actor)
                : 0;
            MindExpansionDiagnostics diag = owner != null
                ? MindExpansionApi.GetDiagnostics(owner)
                : default(MindExpansionDiagnostics);
            EvaluateRecognizedCarrierReactionForState(opinion, diag.Stage, out attitude, out weightFactor, out reactionKey);
        }

        private static void EvaluateSubjectiveReactionCore(
            Pawn owner,
            Pawn visitor,
            AsfrVisitKind kind,
            bool isPublicRoom,
            bool isPrivateRoom,
            out AsfrSocialAttitude attitude,
            out float weightFactor,
            out string reactionKey)
        {
            int opinion = owner.relations != null ? owner.relations.OpinionOf(visitor) : 0;
            MindExpansionDiagnostics diag = MindExpansionApi.GetDiagnostics(owner);

            if (kind == AsfrVisitKind.RescueCompleted)
            {
                if (opinion >= -15)
                {
                    attitude = AsfrSocialAttitude.Reassured;
                    weightFactor = 2.20f;
                    reactionKey = "MEASFR_Social_React_RescuedGrateful";
                }
                else
                {
                    attitude = AsfrSocialAttitude.Neutral;
                    weightFactor = 1.00f;
                    reactionKey = "MEASFR_Social_React_RescuedNeutral";
                }

                return;
            }

            if (kind == AsfrVisitKind.Wipe)
            {
                // Wiping is NOT automatically assumed to feel benign: context, privacy & relationship matter.
                if (opinion >= 15 || diag.Stage >= CorruptionStage.Reckless)
                {
                    attitude = AsfrSocialAttitude.Reassured;
                    weightFactor = 1.85f;
                    reactionKey = "MEASFR_Social_React_WipeReassured";
                }
                else if (isPublicRoom || diag.Stage == CorruptionStage.Resistant)
                {
                    attitude = AsfrSocialAttitude.Embarrassed;
                    weightFactor = 0.40f;
                    reactionKey = "MEASFR_Social_React_WipeUneasy";
                }
                else
                {
                    attitude = AsfrSocialAttitude.Neutral;
                    weightFactor = 1.00f;
                    reactionKey = "MEASFR_Social_React_WipeNeutral";
                }

                return;
            }

            // Admire or DwellWitness: public dining room exposure vs quiet private bedroom care.
            if (isPublicRoom)
            {
                if (diag.Stage >= CorruptionStage.Indulgent && opinion >= 10)
                {
                    attitude = AsfrSocialAttitude.Reassured;
                    weightFactor = 1.60f;
                    reactionKey = "MEASFR_Social_React_PublicIndulgent";
                }
                else
                {
                    attitude = AsfrSocialAttitude.Embarrassed;
                    weightFactor = 0.35f;
                    reactionKey = "MEASFR_Social_React_PublicExposed";
                }

                return;
            }

            if (isPrivateRoom && (opinion >= 15 || diag.Stage >= CorruptionStage.Reckless))
            {
                attitude = AsfrSocialAttitude.Reassured;
                weightFactor = 1.75f;
                reactionKey = "MEASFR_Social_React_QuietReassured";
                return;
            }

            if (kind == AsfrVisitKind.Admire && diag.Stage == CorruptionStage.Resistant && opinion < 15)
            {
                attitude = AsfrSocialAttitude.Embarrassed;
                weightFactor = 0.50f;
                reactionKey = "MEASFR_Social_React_AdmireAwkward";
                return;
            }

            attitude = AsfrSocialAttitude.Neutral;
            weightFactor = 1.00f;
            reactionKey = "MEASFR_Social_React_ObservedCalm";
        }

        public static bool IsPublicRoom(Room room)
        {
            if (room == null || room.PsychologicallyOutdoors || room.Role == null)
            {
                return false;
            }

            string defName = room.Role.defName ?? string.Empty;
            return defName == "DiningRoom"
                || defName == "RecRoom"
                || defName == "DiningRecRoom"
                || defName == "Barracks"
                || defName == "ThroneRoom";
        }

        public static bool IsQuietPrivateRoom(Room room)
        {
            if (room == null || room.PsychologicallyOutdoors || room.Role == null)
            {
                return false;
            }

            string defName = room.Role.defName ?? string.Empty;
            return defName == "Bedroom" || defName == "Hospital";
        }

        public static string VisitKindKey(AsfrVisitKind kind)
        {
            switch (kind)
            {
                case AsfrVisitKind.Admire:
                    return "MEASFR_VisitKind_Admire";
                case AsfrVisitKind.Wipe:
                    return "MEASFR_VisitKind_Wipe";
                case AsfrVisitKind.RescueCompleted:
                    return "MEASFR_VisitKind_Rescue";
                case AsfrVisitKind.Whisper:
                    return "MEASFR_VisitKind_Whisper";
                case AsfrVisitKind.Carry:
                    return "MEASFR_VisitKind_Carry";
                default:
                    return "MEASFR_VisitKind_Dwell";
            }
        }
    }
}
