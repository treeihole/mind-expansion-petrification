using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// One still-open or already closed carry episode. Objective ticks exist only for
    /// ordering, merging, persistence and objective history; <see cref="feel"/> is the
    /// coarse subjective-time category that may ever reach player-facing text.
    /// </summary>
    public sealed class AsfrCarryEpisode : IExposable
    {
        public bool active;
        public int episodeId;
        public int holderThingId = -1;
        public string holderLabel = string.Empty;
        public int startTick;
        public int lastTick;
        public int boundNoticeId = -1;
        public bool attributed;
        public string attributionBasis = string.Empty;
        public bool resumedAfterBreak;
        public int accumulatedTicks;
        public int feel;

        public void ExposeData()
        {
            Scribe_Values.Look(ref active, "active", false);
            Scribe_Values.Look(ref episodeId, "episodeId", 0);
            Scribe_Values.Look(ref holderThingId, "holderThingId", -1);
            Scribe_Values.Look(ref holderLabel, "holderLabel", string.Empty);
            Scribe_Values.Look(ref startTick, "startTick", 0);
            Scribe_Values.Look(ref lastTick, "lastTick", 0);
            Scribe_Values.Look(ref boundNoticeId, "boundNoticeId", -1);
            Scribe_Values.Look(ref attributed, "attributed", false);
            Scribe_Values.Look(ref attributionBasis, "attributionBasis", string.Empty);
            Scribe_Values.Look(ref resumedAfterBreak, "resumedAfterBreak", false);
            Scribe_Values.Look(ref accumulatedTicks, "accumulatedTicks", 0);
            Scribe_Values.Look(ref feel, "feel", 0);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (holderLabel == null) holderLabel = string.Empty;
                if (attributionBasis == null) attributionBasis = string.Empty;
                if (!active)
                {
                    // A closed episode never reopens on load.
                    attributed = false;
                    attributionBasis = string.Empty;
                }

                if (feel < (int)AsfrSubjectiveTimeFeel.Unspecified
                    || feel > (int)AsfrSubjectiveTimeFeel.Lingering) feel = 0;
                if (accumulatedTicks < 0) accumulatedTicks = 0;
            }
        }
    }

    /// <summary>
    /// One completed spoken notice ("I am about to pick you up"). A stranger's notice is
    /// HeardOnly: it may bind to that same actor's very next real pickup as a mere claim,
    /// but it can never grant recognition or a name. Only a RecognizedVoice notice from a
    /// snapshot of a pre-event verified interaction may attribute the following carry.
    /// </summary>
    public sealed class AsfrVoiceNotice : IExposable
    {
        public int noticeId;
        public string statueUid = string.Empty;
        public int speakerThingId = -1;
        public string speakerLabel = string.Empty;
        public int tick;
        public int voiceEvidence = (int)AsfrVoiceEvidence.HeardOnly;
        public string familiarityBasis = string.Empty;
        public bool selfClaimedCarrier = true;
        public bool consumed;
        public int boundEpisodeId = -1;
        public int boundTick = -1;

        public void ExposeData()
        {
            Scribe_Values.Look(ref noticeId, "noticeId", 0);
            Scribe_Values.Look(ref statueUid, "statueUid", string.Empty);
            Scribe_Values.Look(ref speakerThingId, "speakerThingId", -1);
            Scribe_Values.Look(ref speakerLabel, "speakerLabel", string.Empty);
            Scribe_Values.Look(ref tick, "tick", 0);
            Scribe_Values.Look(ref voiceEvidence, "voiceEvidence", (int)AsfrVoiceEvidence.HeardOnly);
            Scribe_Values.Look(ref familiarityBasis, "familiarityBasis", string.Empty);
            Scribe_Values.Look(ref selfClaimedCarrier, "selfClaimedCarrier", true);
            Scribe_Values.Look(ref consumed, "consumed", false);
            Scribe_Values.Look(ref boundEpisodeId, "boundEpisodeId", -1);
            Scribe_Values.Look(ref boundTick, "boundTick", -1);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (statueUid == null) statueUid = string.Empty;
                if (speakerLabel == null) speakerLabel = string.Empty;
                if (familiarityBasis == null) familiarityBasis = string.Empty;
                if (voiceEvidence < (int)AsfrVoiceEvidence.None
                    || voiceEvidence > (int)AsfrVoiceEvidence.RecognizedVoice)
                    voiceEvidence = (int)AsfrVoiceEvidence.HeardOnly;
                if (voiceEvidence != (int)AsfrVoiceEvidence.RecognizedVoice)
                    familiarityBasis = string.Empty;
            }
        }

        public bool IsValidFor(int speakerId, string uid, int now)
        {
            if (consumed || speakerId < 0 || speakerThingId != speakerId) return false;
            if (string.IsNullOrEmpty(uid) || !string.Equals(statueUid ?? string.Empty, uid, StringComparison.Ordinal))
                return false;
            if (tick < 0 || now < tick) return false;
            return now - tick <= AsfrStatueCarryLedger.NoticeValidTicks;
        }
    }

    /// <summary>
    /// Bounded persistent carry/voice state on the statue. Closed episodes have already been
    /// folded into the existing pending summary (same slots, same intensity total, same
    /// omission counters, same single settlement); only the still-open episode and a small
    /// notice window live here.
    /// </summary>
    public sealed class AsfrStatueCarryLedger : IExposable
    {
        public const int CurrentSchema = 1;
        public const int MaxNotices = 6;
        /// <summary>How long a completed notice can bind a following same-actor pickup.</summary>
        public const int NoticeValidTicks = 2500;
        /// <summary>A carry starting this soon after the previous one ended feels interrupted.</summary>
        public const int ResumeWindowTicks = 1500;
        /// <summary>Subjective-time thresholds (objective ticks, never shown to the player).</summary>
        public const int FragmentMaxTicks = 120;
        public const int BriefMaxTicks = 1800;

        public int schema;
        public int nextEpisodeId = 1;
        public int nextNoticeId = 1;
        public AsfrCarryEpisode ongoing = new AsfrCarryEpisode();
        public List<AsfrVoiceNotice> notices = new List<AsfrVoiceNotice>();
        public int closedEpisodeCount;
        public int lastClosedTick = -1;
        public int lastClosedHolderId = -1;
        public int omittedNotices;
        // M3.4 38-0R: actual hostile-carrier evidence, independent of the later current job.
        // This is ownership evidence only; it never grants recognition or a subjective event.
        public int confirmedTheftCarrierThingId = -1;
        public string confirmedTheftBasis = string.Empty;
        public int confirmedTheftTick = -1;

        public bool HasOpenEpisode
        {
            get { return ongoing != null && ongoing.active; }
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref schema, "schema", 0);
            Scribe_Values.Look(ref nextEpisodeId, "nextEpisodeId", 1);
            Scribe_Values.Look(ref nextNoticeId, "nextNoticeId", 1);
            Scribe_Deep.Look(ref ongoing, "ongoing");
            Scribe_Collections.Look(ref notices, "notices", LookMode.Deep);
            Scribe_Values.Look(ref closedEpisodeCount, "closedEpisodeCount", 0);
            Scribe_Values.Look(ref lastClosedTick, "lastClosedTick", -1);
            Scribe_Values.Look(ref lastClosedHolderId, "lastClosedHolderId", -1);
            Scribe_Values.Look(ref omittedNotices, "omittedNotices", 0);
            Scribe_Values.Look(ref confirmedTheftCarrierThingId, "confirmedTheftCarrierThingId", -1);
            Scribe_Values.Look(ref confirmedTheftBasis, "confirmedTheftBasis", string.Empty);
            Scribe_Values.Look(ref confirmedTheftTick, "confirmedTheftTick", -1);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                NormalizeAfterLoad();
            }
        }

        private void NormalizeAfterLoad()
        {
            if (schema < 0 || schema > CurrentSchema) schema = 0;
            if (ongoing == null) ongoing = new AsfrCarryEpisode();
            if (notices == null) notices = new List<AsfrVoiceNotice>();
            for (int i = notices.Count - 1; i >= 0; i--)
            {
                if (notices[i] == null) notices.RemoveAt(i);
            }

            while (notices.Count > MaxNotices)
            {
                notices.RemoveAt(0);
                omittedNotices++;
            }

            if (nextEpisodeId < 1) nextEpisodeId = 1;
            if (nextNoticeId < 1) nextNoticeId = 1;
            for (int i = 0; i < notices.Count; i++)
            {
                if (notices[i].noticeId >= nextNoticeId) nextNoticeId = notices[i].noticeId + 1;
            }

            if (ongoing.episodeId >= nextEpisodeId) nextEpisodeId = ongoing.episodeId + 1;
            if (closedEpisodeCount < 0) closedEpisodeCount = 0;
            if (omittedNotices < 0) omittedNotices = 0;
            if (confirmedTheftBasis == null) confirmedTheftBasis = string.Empty;
            if (confirmedTheftCarrierThingId < 0 || string.IsNullOrEmpty(confirmedTheftBasis))
            {
                ClearConfirmedTheftCarryEvidence();
            }
            if (schema == 0 && ongoing.active)
            {
                // Unknown old data never becomes a carry episode.
                ongoing.active = false;
            }
        }

        internal void ClearConfirmedTheftCarryEvidence()
        {
            confirmedTheftCarrierThingId = -1;
            confirmedTheftBasis = string.Empty;
            confirmedTheftTick = -1;
        }
    }

    /// <summary>Pure rules for carry boundaries, persistent episodes, notices and voice recognition.</summary>
    public static class AsfrStatueCarryPerception
    {
        public static AsfrSubjectiveTimeFeel ClassifyFeel(int ticks, bool resumedAfterBreak)
        {
            if (resumedAfterBreak) return AsfrSubjectiveTimeFeel.Intermittent;
            if (ticks < AsfrStatueCarryLedger.FragmentMaxTicks) return AsfrSubjectiveTimeFeel.Fragment;
            if (ticks < AsfrStatueCarryLedger.BriefMaxTicks) return AsfrSubjectiveTimeFeel.Brief;
            return AsfrSubjectiveTimeFeel.Lingering;
        }

        /// <summary>
        /// The actual direct carrier on a live map, only when the statue is inside that Pawn's
        /// carryTracker AND that carrier is still spawned on a map. Off-map carriers (caravans,
        /// world pawns, transport pods) do not represent active on-map carry evidence.
        /// </summary>
        public static Pawn ResolveDirectCarrier(Thing_AsfrLivingStatue statue)
        {
            Pawn raw = ResolveDirectCarrierRaw(statue);
            if (raw == null || !raw.Spawned || raw.Map == null) return null;
            return raw;
        }

        /// <summary>Returns the Pawn owning the statue's carryTracker even if currently off-map.</summary>
        public static Pawn ResolveDirectCarrierRaw(Thing_AsfrLivingStatue statue)
        {
            if (statue == null || statue.Destroyed) return null;
            if (statue.Spawned && statue.Map != null) return null;
            IThingHolder holder = statue.ParentHolder;
            Pawn_CarryTracker tracker = holder as Pawn_CarryTracker;
            if (tracker == null && statue.holdingOwner != null)
            {
                tracker = statue.holdingOwner.Owner as Pawn_CarryTracker;
            }

            if (tracker == null || tracker.pawn == null || tracker.pawn.Destroyed) return null;
            return tracker.pawn;
        }

        private static bool IsConfirmedAdult(Pawn p)
        {
            return p != null
                && !p.Dead
                && MindExpansionEligibility.IsEligibilityDataReady(p)
                && MindExpansionEligibility.IsEligibleAdult(p);
        }

        private static bool SubjectCanHear(Pawn inner)
        {
            return inner != null
                && inner.health != null
                && inner.health.capacities != null
                && inner.health.capacities.CanBeAwake
                && inner.health.capacities.CapableOf(PawnCapacityDefOf.Hearing);
        }

        private static bool SpeakerCanSpeak(Pawn speaker)
        {
            return speaker != null
                && !speaker.Dead
                && !speaker.Downed
                && speaker.Spawned
                && speaker.health != null
                && speaker.health.capacities != null
                && speaker.health.capacities.CanBeAwake
                && speaker.health.capacities.CapableOf(PawnCapacityDefOf.Talking);
        }

        /// <summary>Checks the speaker, speaking ability, target and the sealed person's perception.</summary>
        public static bool CanCompleteWhisper(Thing_AsfrLivingStatue statue, Pawn speaker)
        {
            if (statue == null || statue.Destroyed || !statue.HasInnerPawn || string.IsNullOrEmpty(statue.StatueUid))
                return false;
            Pawn inner = statue.InnerPawn;
            if (inner == null || inner == speaker || inner.thingIDNumber != statue.OriginalPawnId) return false;
            if (!IsConfirmedAdult(inner) || !SubjectCanHear(inner)) return false;
            if (speaker == null || speaker.thingIDNumber == inner.thingIDNumber) return false;
            if (!speaker.Spawned || statue.Map == null || speaker.Map != statue.Map) return false;
            if (!AsfrAnimalRules.IsHumanlikeSubjectiveParticipant(speaker)
                || !IsConfirmedAdult(speaker)
                || !SpeakerCanSpeak(speaker)) return false;
            return true;
        }

        private static AsfrStatueCarryLedger LedgerOf(Thing_AsfrLivingStatue statue)
        {
            AsfrStatueCarryLedger ledger = statue.CarryLedger;
            if (ledger.schema < AsfrStatueCarryLedger.CurrentSchema)
            {
                ledger.schema = AsfrStatueCarryLedger.CurrentSchema;
            }

            return ledger;
        }

        /// <summary>
        /// Completes one real spoken notice. The notice is recorded independently of any
        /// later carry: if the carry never happens only the heard voice remains.
        /// </summary>
        public static bool RecordWhisperCompleted(
            Thing_AsfrLivingStatue statue,
            Pawn speaker,
            int now,
            out AsfrVoiceNotice notice)
        {
            notice = null;
            if (!CanCompleteWhisper(statue, speaker)) return false;
            AsfrStatueCarryLedger ledger = LedgerOf(statue);
            Pawn inner = statue.InnerPawn;

            string basis;
            bool recognized = AsfrVoiceRecognition.HasPriorVerifiedInteraction(inner, speaker, statue, now, out basis);
            int evidence = recognized
                ? (int)AsfrVoiceEvidence.RecognizedVoice
                : (int)AsfrVoiceEvidence.HeardOnly;

            notice = new AsfrVoiceNotice
            {
                noticeId = ledger.nextNoticeId++,
                statueUid = statue.StatueUid ?? string.Empty,
                speakerThingId = speaker.thingIDNumber,
                speakerLabel = speaker.LabelShort ?? string.Empty,
                tick = now,
                voiceEvidence = evidence,
                familiarityBasis = recognized ? (basis ?? string.Empty) : string.Empty,
                selfClaimedCarrier = true,
                consumed = false
            };

            if (ledger.notices == null) ledger.notices = new List<AsfrVoiceNotice>();
            while (ledger.notices.Count >= AsfrStatueCarryLedger.MaxNotices)
            {
                ledger.notices.RemoveAt(0);
                ledger.omittedNotices++;
            }

            ledger.notices.Add(notice);

            // One completed event => one subjective fragment with one intensity (no extra axis).
            // Animals do not enter the humanlike subjective mental experience pipeline.
            if (statue.InnerPawn != null && AsfrAnimalRules.IsHumanSubject(statue.InnerPawn))
            {
                AsfrPendingContactEvidence contact = AsfrPendingContactEvidence.ForVoice(recognized, basis);
                statue.PendingExperience.Record(
                    AsfrStatueInteractionKind.Whisper,
                    speaker.thingIDNumber,
                    speaker.LabelShort ?? string.Empty,
                    string.Empty,
                    contact,
                    now);
            }

            Room room = statue.GetRoom();
            string roomLabel = room != null && !room.PsychologicallyOutdoors && room.Role != null
                ? room.Role.label
                : MindExpansionText.T("MEASFR_Stand_Outdoors");
            statue.RecordObjectiveEvent("MEASFR_StatueEvt_HeardTell", speaker.LabelShort ?? string.Empty, roomLabel);
            return true;
        }

        private static AsfrVoiceNotice FindBindableNotice(
            AsfrStatueCarryLedger ledger,
            int holderId,
            string statueUid,
            int now)
        {
            if (ledger.notices == null) return null;
            AsfrVoiceNotice best = null;
            for (int i = 0; i < ledger.notices.Count; i++)
            {
                AsfrVoiceNotice n = ledger.notices[i];
                if (n == null || !n.IsValidFor(holderId, statueUid, now)) continue;
                if (best == null || n.tick >= best.tick) best = n;
            }

            return best;
        }

        private static void OpenEpisode(
            Thing_AsfrLivingStatue statue,
            AsfrStatueCarryLedger ledger,
            Pawn holder,
            int now)
        {
            bool resumed = ledger.lastClosedTick >= 0
                && now >= ledger.lastClosedTick
                && now - ledger.lastClosedTick <= AsfrStatueCarryLedger.ResumeWindowTicks;
            AsfrVoiceNotice bound = FindBindableNotice(ledger, holder.thingIDNumber, statue.StatueUid, now);
            bool attributed = bound != null && bound.voiceEvidence == (int)AsfrVoiceEvidence.RecognizedVoice;
            string basis = attributed
                ? "bound_recognized_notice:" + bound.noticeId.ToString()
                : string.Empty;
            int episodeId = ledger.nextEpisodeId++;
            ledger.ongoing = new AsfrCarryEpisode
            {
                active = true,
                episodeId = episodeId,
                holderThingId = holder.thingIDNumber,
                holderLabel = holder.LabelShort ?? string.Empty,
                startTick = now,
                lastTick = now,
                boundNoticeId = bound != null ? bound.noticeId : -1,
                attributed = attributed,
                attributionBasis = basis,
                resumedAfterBreak = resumed,
                feel = (int)AsfrSubjectiveTimeFeel.Unspecified
            };
            if (bound != null)
            {
                // A notice can bind only one pickup. A stranger's claim is consumed too but
                // never grants attribution/identity.
                bound.consumed = true;
                bound.boundEpisodeId = episodeId;
                bound.boundTick = now;
            }
        }

        private static void CloseOngoing(
            Thing_AsfrLivingStatue statue,
            AsfrStatueCarryLedger ledger,
            int closeTick)
        {
            AsfrCarryEpisode ep = ledger.ongoing;
            if (ep == null || !ep.active) return;
            int effectiveEnd = closeTick >= ep.startTick ? closeTick : ep.startTick;
            int ticks = effectiveEnd >= ep.startTick ? effectiveEnd - ep.startTick : 0;
            AsfrSubjectiveTimeFeel feel = ClassifyFeel(ticks, ep.resumedAfterBreak);
            if (statue.InnerPawn != null && AsfrAnimalRules.IsHumanSubject(statue.InnerPawn))
            {
                AsfrPendingContactEvidence contact = AsfrPendingContactEvidence.ForCarry(
                    ep.attributed,
                    ep.attributionBasis,
                    feel);
                statue.PendingExperience.Record(
                    AsfrStatueInteractionKind.Carry,
                    ep.holderThingId,
                    ep.holderLabel ?? string.Empty,
                    "carry",
                    contact,
                    effectiveEnd);
            }
            ep.accumulatedTicks = ticks;
            ep.feel = (int)feel;
            ep.lastTick = effectiveEnd;
            ep.active = false;
            ledger.closedEpisodeCount++;
            ledger.lastClosedTick = effectiveEnd;
            ledger.lastClosedHolderId = ep.holderThingId;

            // Objective history records the real behaviour separately from subjective feeling.
            try
            {
                statue.RecordObjectiveEvent("MEASFR_StatueEvt_Carried", ep.holderLabel ?? string.Empty, string.Empty);
            }
            catch
            {
            }
        }

        /// <summary>
        /// Computes a conservative evidence endpoint when an open episode is discovered after
        /// an off-map gap: never credits unobserved blank time between lastTick and now.
        /// </summary>
        public static int ConservativeCloseTick(AsfrCarryEpisode ep, int now)
        {
            if (ep == null) return now;
            if (ep.lastTick > 0 && ep.lastTick < now)
            {
                return Math.Max(ep.startTick, ep.lastTick);
            }

            return Math.Max(ep.startTick, now);
        }

        /// <summary>
        /// Idempotent reconciliation with the statue's ACTUAL on-map ownership. Repeated calls for
        /// the same on-map holder extend the same episode; a different holder closes the old
        /// episode and opens exactly one new one; no on-map holder closes it (conservatively at
        /// the last evidenced on-map tick if the carrier is already off-map).
        /// </summary>
        public static bool ReconcileCarryOwnership(Thing_AsfrLivingStatue statue, int now)
        {
            if (statue == null || statue.Destroyed) return false;
            AsfrStatueCarryLedger ledger = LedgerOf(statue);
            Pawn holder = ResolveDirectCarrier(statue);
            AsfrM380RExitCustodyGuard.ObserveCarryOwnership(statue, ledger, holder, now);
            if (holder == null)
            {
                if (ledger.ongoing != null && ledger.ongoing.active)
                {
                    Pawn offMapCarrier = ResolveDirectCarrierRaw(statue);
                    int closeTick = offMapCarrier != null
                        ? ConservativeCloseTick(ledger.ongoing, now)
                        : now;
                    CloseOngoing(statue, ledger, closeTick);
                    return true;
                }

                return false;
            }

            if (ledger.ongoing != null && ledger.ongoing.active
                && ledger.ongoing.holderThingId == holder.thingIDNumber)
            {
                if (now > ledger.ongoing.lastTick) ledger.ongoing.lastTick = now;
                return false;
            }

            bool changed = false;
            if (ledger.ongoing != null && ledger.ongoing.active)
            {
                CloseOngoing(statue, ledger, now);
                changed = true;
            }

            if (!AsfrAnimalRules.IsHumanlikeSubjectiveParticipant(holder) || !IsConfirmedAdult(holder)) return changed;
            OpenEpisode(statue, ledger, holder, now);
            return true;
        }

        /// <summary>
        /// Crossing the map boundary is evidence only up to that point. Anything after it
        /// (off-map absence, a year in a caravan, etc.) stays blank and never accrues.
        /// </summary>
        public static void OnStatueLeftMap(Thing_AsfrLivingStatue statue, int now)
        {
            if (statue == null || statue.Destroyed) return;
            AsfrStatueCarryLedger ledger = statue.CarryLedger;
            if (ledger != null && ledger.ongoing != null && ledger.ongoing.active)
            {
                int closeTick = now > 0 ? now : ConservativeCloseTick(ledger.ongoing, now);
                CloseOngoing(statue, ledger, closeTick);
            }
        }

        /// <summary>
        /// Called when an actual carrier Pawn leaves a map (caravan ExitMap, pod/world DeSpawn).
        /// Because a carried statue is already despawned inside carryTracker, statue.DeSpawn never
        /// fires when the carrier leaves; observing the carrier directly closes open episodes at
        /// the real departure endpoint and leaves off-map duration blank.
        /// </summary>
        public static bool OnCarrierLeftMap(Pawn carrier, int now)
        {
            if (carrier == null || Scribe.mode != LoadSaveMode.Inactive) return false;
            bool closedAny = false;
            bool carrierWasOnMap = carrier.Spawned && carrier.Map != null;

            Thing_AsfrLivingStatue carried = carrier.carryTracker != null
                ? carrier.carryTracker.CarriedThing as Thing_AsfrLivingStatue
                : null;
            if (carried != null && !carried.Destroyed)
            {
                AsfrM380RExitCustodyGuard.ObserveCarrierLeavingMap(carrier, carried, now);
                AsfrStatueCarryLedger ledger = carried.CarryLedger;
                if (ledger != null && ledger.ongoing != null && ledger.ongoing.active)
                {
                    int closeTick = carrierWasOnMap && now > 0
                        ? now
                        : ConservativeCloseTick(ledger.ongoing, now);
                    CloseOngoing(carried, ledger, closeTick);
                    closedAny = true;
                }
            }

            if (carrier.inventory != null && carrier.inventory.innerContainer != null)
            { 
                ThingOwner<Thing> inv = carrier.inventory.innerContainer;
                for (int i = 0; i < inv.Count; i++)
                {
                    Thing_AsfrLivingStatue st = inv[i] as Thing_AsfrLivingStatue;
                    if (st == null || st.Destroyed) continue;
                    AsfrStatueCarryLedger ledger = st.CarryLedger;
                    if (ledger != null && ledger.ongoing != null && ledger.ongoing.active)
                    {
                        int closeTick = carrierWasOnMap && now > 0
                            ? now
                            : ConservativeCloseTick(ledger.ongoing, now);
                        CloseOngoing(st, ledger, closeTick);
                        closedAny = true;
                    }
                }
            }

            return closedAny;
        }

        /// <summary>
        /// Called when a carrier Pawn spawns onto a map. Normal same-map cold reloads
        /// (respawningAfterLoad == true) never close, reopen, or duplicate an ongoing episode.
        /// Genuine re-entry from off-map starts a fresh episode only if the carrier is actually
        /// carrying the statue in carryTracker on the new map.
        /// </summary>
        public static bool OnCarrierEnteredMap(Pawn carrier, bool respawningAfterLoad, int now)
        {
            if (carrier == null || respawningAfterLoad || Scribe.mode != LoadSaveMode.Inactive)
            {
                return false;
            }

            Thing_AsfrLivingStatue carried = carrier.carryTracker != null
                ? carrier.carryTracker.CarriedThing as Thing_AsfrLivingStatue
                : null;
            if (carried == null || carried.Destroyed || now <= 0)
            {
                return false;
            }

            return ReconcileCarryOwnership(carried, now);
        }
    }

    /// <summary>
    /// B2-2 recognition evidence (tightened per M3.3 B2 Ruling 4). Voice familiarity requires
    /// verifiable PRIOR bidirectional/vocal social interaction (including verified negative
    /// interactions such as insults or social fights, without turning them into liking).
    /// Bare opinion, faction, kinship, internal IDs, generalized impressions, self-claims,
    /// non-vocal passive thoughts, or historical voice notices alone never qualify.
    /// </summary>
    public static class AsfrVoiceRecognition
    {
        private static readonly HashSet<string> PositiveOrNeutralVocalSocialThoughts = new HashSet<string>(StringComparer.Ordinal)
        {
            "Chitchat",
            "DeepTalk",
            "KindWords",
            "RapportBuilt",
            "RecruitedMe",
            "ConvertedMe",
            "Counselled",
            "HoneymoonPhase",
            "GotSomeLovin",
            "SharedBed",
            "Cuddled"
        };

        private static readonly HashSet<string> NegativeVocalSocialThoughts = new HashSet<string>(StringComparer.Ordinal)
        {
            "Insulted",
            "InsultedMood",
            "Slighted",
            "RebuffedMyRomanceAttempt",
            "FailedRomanceAttemptOnMe",
            "HadAngeringFight",
            "SocialFight",
            "BrokeUpWithMe",
            "DivorcedMe",
            "CheatedOnMe",
            "RejectedMyProposal"
        };

        public static bool IsVerifiedVocalSocialThought(string thoughtDefName, out bool isNegative)
        {
            isNegative = false;
            if (string.IsNullOrEmpty(thoughtDefName)) return false;
            if (NegativeVocalSocialThoughts.Contains(thoughtDefName))
            {
                isNegative = true;
                return true;
            }

            return PositiveOrNeutralVocalSocialThoughts.Contains(thoughtDefName);
        }

        public static bool HasPriorVerifiedInteraction(
            Pawn subject,
            Pawn speaker,
            Thing_AsfrLivingStatue statue,
            int now,
            out string basis)
        {
            basis = string.Empty;
            if (subject == null || speaker == null || subject == speaker) return false;

            // Snapshot check: only verified bidirectional/vocal social memories established
            // before or at the event qualify. Positive AND negative vocal interactions both
            // prove voice familiarity; passive/non-vocal social thoughts (e.g. Disfigured,
            // ObservedLayingCorpse, KilledMyFriend) do not.
            try
            {
                if (subject.needs != null && subject.needs.mood != null
                    && subject.needs.mood.thoughts != null && subject.needs.mood.thoughts.memories != null)
                {
                    List<Thought_Memory> memories = subject.needs.mood.thoughts.memories.Memories;
                    if (memories != null)
                    {
                        for (int i = 0; i < memories.Count; i++)
                        {
                            Thought_MemorySocial social = memories[i] as Thought_MemorySocial;
                            if (social == null || social.def == null || social.OtherPawn() != speaker)
                            {
                                continue;
                            }

                            bool isNegative;
                            if (IsVerifiedVocalSocialThought(social.def.defName, out isNegative))
                            {
                                basis = (isNegative
                                    ? "verified_social_interaction_negative:"
                                    : "verified_social_interaction:") + social.def.defName;
                                return true;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Missing needs/thought data is simply no evidence.
            }

            // Historical voice notices are NOT a permanent familiarity pass (2500 ticks only
            // binds one notice to one pickup), and generalized ASFR impressions alone do not
            // prove voice recognition. Return false when no verified vocal basis exists.
            return false;
        }
    }
}
