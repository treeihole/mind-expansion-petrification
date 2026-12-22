using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// B2-2 optional "gently tell her before carrying" action. The colonist walks up and
    /// completes a short spoken action (no audio asset required). Completion records ONLY a
    /// heard voice fact; it never carries the statue and never invents a carry. The SAME
    /// colonist picking up this SAME statue while the notice is still valid binds that one
    /// carry episode; a recognized voice may attribute that episode, a stranger's claim
    /// never does.
    /// </summary>
    public class JobDriver_WhisperToLivingStatue : JobDriver
    {
        private const TargetIndex StatueInd = TargetIndex.A;
        public const int WhisperDurationTicks = 120;
        private bool settled;

        private Thing_AsfrLivingStatue Statue
        {
            get
            {
                LocalTargetInfo t = job != null ? job.GetTarget(StatueInd) : LocalTargetInfo.Invalid;
                return t.Thing as Thing_AsfrLivingStatue;
            }
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            Thing_AsfrLivingStatue statue = Statue;
            return statue != null && pawn.Reserve(statue, job, 1, -1, null, errorOnFailed);
        }

        private static bool IsActorStillValid(Pawn actor)
        {
            return actor != null
                && actor.Spawned
                && !actor.Dead
                && !actor.Downed
                && actor.IsColonistPlayerControlled
                && !actor.InMentalState
                && actor.health != null
                && actor.health.capacities != null
                && actor.health.capacities.CanBeAwake
                && actor.health.capacities.CapableOf(PawnCapacityDefOf.Talking)
                && MindExpansionEligibility.IsEligibilityDataReady(actor)
                && MindExpansionEligibility.IsEligibleAdult(actor);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            Thing_AsfrLivingStatue initialStatue = Statue;
            string expectedUid = initialStatue != null ? initialStatue.StatueUid : string.Empty;
            int expectedInnerId = initialStatue != null ? initialStatue.OriginalPawnId : -1;

            this.FailOnDestroyedOrNull(StatueInd);
            this.FailOn(delegate
            {
                Thing_AsfrLivingStatue s = Statue;
                if (s == null
                    || s != initialStatue
                    || s.Destroyed
                    || !s.Spawned
                    || s.Map == null
                    || s.Map != pawn.Map
                    || string.IsNullOrEmpty(expectedUid)
                    || !string.Equals(s.StatueUid, expectedUid, StringComparison.Ordinal)
                    || !s.HasInnerPawn
                    || s.OriginalPawnId != expectedInnerId
                    || s.InnerPawn == null
                    || s.InnerPawn.thingIDNumber != expectedInnerId)
                {
                    return true;
                }

                return !IsActorStillValid(pawn);
            });

            yield return Toils_Goto.GotoThing(StatueInd, PathEndMode.Touch);

            Toil tell = Toils_General.Wait(WhisperDurationTicks, StatueInd)
                .WithProgressBarToilDelay(StatueInd);
            tell.tickIntervalAction = delegate(int delta)
            {
                Thing_AsfrLivingStatue s = Statue;
                if (s != null)
                {
                    pawn.rotationTracker.FaceTarget(s);
                }
            };
            yield return tell;

            Toil settle = ToilMaker.MakeToil("AsfrSettleWhisperToLivingStatue");
            settle.defaultCompleteMode = ToilCompleteMode.Instant;
            settle.initAction = delegate
            {
                SettleWhisper(initialStatue, expectedUid, expectedInnerId);
            };
            yield return settle;
        }

        private void SettleWhisper(
            Thing_AsfrLivingStatue expectedStatue,
            string expectedUid,
            int expectedInnerId)
        {
            if (settled) return;
            Thing_AsfrLivingStatue s = Statue;
            if (s == null || expectedStatue == null || s != expectedStatue) return;
            if (!IsActorStillValid(pawn)) return;
            if (s.Destroyed || !s.Spawned || s.Map == null || s.Map != pawn.Map) return;
            if (string.IsNullOrEmpty(expectedUid)
                || !string.Equals(s.StatueUid, expectedUid, StringComparison.Ordinal)) return;
            if (!s.HasInnerPawn || s.InnerPawn == null || s.InnerPawn.thingIDNumber != expectedInnerId
                || s.InnerPawn.thingIDNumber != s.OriginalPawnId) return;

            AsfrVoiceNotice _;
            if (AsfrStatueCarryPerception.RecordWhisperCompleted(
                s, pawn, AsfrSolidificationRules.CurrentTick, out _))
            {
                settled = true;
            }
        }

        /// <summary>Null when the optional notice action is currently possible.</summary>
        public static string GetUnavailableReason(Pawn actor, Thing_AsfrLivingStatue statue)
        {
            if (actor == null || statue == null || statue.Destroyed)
                return MindExpansionText.T("MEASFR_Whisper_Unavailable");
            if (!statue.Spawned || statue.Map == null)
                return MindExpansionText.T("MEASFR_Whisper_MustBeOnMap");
            if (!statue.HasInnerPawn)
                return MindExpansionText.T("MEASFR_Whisper_NoInnerPawn");
            if (!actor.IsColonistPlayerControlled)
                return MindExpansionText.T("MEASFR_Whisper_NotColonist");
            if (actor == statue.InnerPawn)
                return MindExpansionText.T("MEASFR_Whisper_Self");
            if (actor.Dead || actor.Downed)
                return MindExpansionText.T("MEASFR_Whisper_ActorDowned");
            if (!actor.Spawned || actor.Map != statue.Map)
                return MindExpansionText.T("MEASFR_Whisper_ActorOffMap");
            if (actor.InMentalState)
                return MindExpansionText.T("MEASFR_Whisper_ActorMental");
            if (actor.health == null || actor.health.capacities == null || !actor.health.capacities.CanBeAwake)
                return MindExpansionText.T("MEASFR_Whisper_ActorIncapable");
            if (!actor.health.capacities.CapableOf(PawnCapacityDefOf.Talking))
                return MindExpansionText.T("MEASFR_Whisper_CannotSpeak");
            if (!MindExpansionEligibility.IsEligibilityDataReady(actor)
                || !MindExpansionEligibility.IsEligibleAdult(actor))
                return MindExpansionText.T("MEASFR_Touch_ActorNotEligible");

            Pawn inner = statue.InnerPawn;
            if (inner == null || !MindExpansionEligibility.IsEligibilityDataReady(inner)
                || !MindExpansionEligibility.IsEligibleAdult(inner))
                return MindExpansionText.T("MEASFR_Touch_StatueNotEligible");
            if (inner.health == null || inner.health.capacities == null || !inner.health.capacities.CanBeAwake)
                return MindExpansionText.T("MEASFR_Whisper_SubjectUnaware");
            if (!inner.health.capacities.CapableOf(PawnCapacityDefOf.Hearing))
                return MindExpansionText.T("MEASFR_Whisper_SubjectDeaf");

            if (!actor.CanReach(statue, PathEndMode.Touch, Danger.Some))
                return MindExpansionText.T("MEASFR_Touch_CannotReach");
            if (!actor.CanReserve(statue, 1, -1, null, false))
                return MindExpansionText.T("MEASFR_Touch_Reserved");
            return null;
        }

        public static Job TryCreateJob(Pawn actor, Thing_AsfrLivingStatue statue, out string failReason)
        {
            failReason = GetUnavailableReason(actor, statue);
            if (!string.IsNullOrEmpty(failReason)) return null;
            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(
                AsfrSolidificationRules.WhisperStatueJobDefName);
            if (def == null)
            {
                failReason = MindExpansionText.T("MEASFR_Whisper_Unavailable");
                return null;
            }

            Job job = JobMaker.MakeJob(def, statue);
            job.count = 1;
            return job;
        }

        public static FloatMenuOption CreateFloatMenuOption(Pawn actor, Thing_AsfrLivingStatue statue)
        {
            string label = statue != null ? statue.LabelShort : "?";
            string reason = GetUnavailableReason(actor, statue);
            if (!string.IsNullOrEmpty(reason))
            {
                return new FloatMenuOption(
                    MindExpansionText.T("MEASFR_Float_WhisperStatue_Disabled", label, reason),
                    null);
            }

            return new FloatMenuOption(
                MindExpansionText.T("MEASFR_Float_WhisperStatue", label),
                delegate
                {
                    string failReason;
                    Job job = TryCreateJob(actor, statue, out failReason);
                    if (job == null)
                    {
                        if (!string.IsNullOrEmpty(failReason))
                        {
                            Messages.Message(failReason, MessageTypeDefOf.RejectInput, false);
                        }

                        return;
                    }

                    actor.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                });
        }
    }
}
