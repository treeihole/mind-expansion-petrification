using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Player-triggered "touch the living statue" interaction, semantically independent from
    /// Admire (joy) and Wipe (maintenance). The Pawn must really walk adjacent (PathEndMode.Touch)
    /// and finish the full progress bar. Interruption, cancellation, statue removal or identity
    /// mismatch never records anything. Only the single Instant settle toil accounts once.
    /// </summary>
    public class JobDriver_TouchLivingStatue : JobDriver
    {
        private const TargetIndex StatueInd = TargetIndex.A;
        public const int TouchDurationTicks = 150;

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

        /// <summary>Adult eligibility that is both data-complete and true. Uncertainty is never guessed.</summary>
        public static bool IsCertainAdult(Pawn p)
        {
            return p != null
                && MindExpansionEligibility.IsEligibilityDataReady(p)
                && MindExpansionEligibility.IsEligibleAdult(p);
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
                && actor.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)
                && IsCertainAdult(actor);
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
                    || s.InnerPawn.thingIDNumber != expectedInnerId
                    || !IsCertainAdult(s.InnerPawn))
                {
                    return true;
                }

                return !IsActorStillValid(pawn);
            });

            yield return Toils_Goto.GotoThing(StatueInd, PathEndMode.Touch);

            Toil touch = Toils_General.Wait(TouchDurationTicks, StatueInd)
                .WithProgressBarToilDelay(StatueInd);
            touch.tickIntervalAction = delegate(int delta)
            {
                Thing_AsfrLivingStatue s = Statue;
                if (s != null)
                {
                    pawn.rotationTracker.FaceTarget(s);
                }
            };
            yield return touch;

            Toil settle = ToilMaker.MakeToil("AsfrSettleTouchLivingStatue");
            settle.defaultCompleteMode = ToilCompleteMode.Instant;
            settle.initAction = delegate
            {
                SettleTouch(initialStatue, expectedUid, expectedInnerId);
            };
            yield return settle;
        }

        private void SettleTouch(Thing_AsfrLivingStatue expectedStatue, string expectedUid, int expectedInnerId)
        {
            if (settled)
            {
                return;
            }

            Thing_AsfrLivingStatue s = Statue;
            if (s == null || expectedStatue == null || s != expectedStatue)
            {
                return;
            }

            if (!IsActorStillValid(pawn))
            {
                return;
            }

            if (s.Destroyed || !s.Spawned || s.Map == null || s.Map != pawn.Map)
            {
                return;
            }

            if (string.IsNullOrEmpty(expectedUid)
                || !string.Equals(s.StatueUid, expectedUid, StringComparison.Ordinal))
            {
                return;
            }

            if (!s.HasInnerPawn)
            {
                return;
            }

            Pawn inner = s.InnerPawn;
            if (inner == null
                || inner == pawn
                || inner.thingIDNumber != expectedInnerId
                || inner.thingIDNumber != s.OriginalPawnId)
            {
                return;
            }

            // Adult eligibility must be certain and true; uncertain data is skipped, never guessed.
            if (!IsCertainAdult(inner))
            {
                return;
            }

            Room room = s.GetRoom();
            string roomLabel = room != null && !room.PsychologicallyOutdoors && room.Role != null
                ? room.Role.label
                : MindExpansionText.T("MEASFR_Stand_Outdoors");
            AsfrPendingContactEvidence evidence = AsfrPendingContactEvidence.ForContactInRoom(room);

            s.RecordObjectiveEvent("MEASFR_StatueEvt_Touched", pawn.LabelShort, roomLabel);
            s.RecordPendingInteraction(
                AsfrStatueInteractionKind.Touch,
                pawn,
                roomLabel,
                evidence);
            settled = true;
        }

        /// <summary>
        /// Human readable reason key text when the touch interaction is currently impossible, or
        /// null when it is available. Never mutates state.
        /// </summary>
        public static string GetUnavailableReason(Pawn actor, Thing_AsfrLivingStatue statue)
        {
            if (actor == null)
            {
                return MindExpansionText.T("MEASFR_Touch_Unavailable");
            }

            if (statue == null || statue.Destroyed)
            {
                return MindExpansionText.T("MEASFR_Touch_Unavailable");
            }

            if (!statue.Spawned || statue.Map == null)
            {
                return MindExpansionText.T("MEASFR_Touch_MustBeOnMap");
            }

            if (!statue.HasInnerPawn)
            {
                return MindExpansionText.T("MEASFR_Touch_NoInnerPawn");
            }

            if (!actor.IsColonistPlayerControlled)
            {
                return MindExpansionText.T("MEASFR_Touch_NotColonist");
            }

            if (actor == statue.InnerPawn)
            {
                return MindExpansionText.T("MEASFR_Touch_Self");
            }

            if (actor.Dead || actor.Downed)
            {
                return MindExpansionText.T("MEASFR_Touch_ActorDowned");
            }

            if (!actor.Spawned || actor.Map != statue.Map)
            {
                return MindExpansionText.T("MEASFR_Touch_ActorOffMap");
            }

            if (actor.InMentalState)
            {
                return MindExpansionText.T("MEASFR_Touch_ActorMental");
            }

            if (actor.health == null
                || actor.health.capacities == null
                || !actor.health.capacities.CanBeAwake
                || !actor.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
            {
                return MindExpansionText.T("MEASFR_Touch_ActorIncapable");
            }

            if (!IsCertainAdult(actor))
            {
                return MindExpansionText.T("MEASFR_Touch_ActorNotEligible");
            }

            Pawn inner = statue.InnerPawn;
            if (inner == null
                || !IsCertainAdult(inner))
            {
                return MindExpansionText.T("MEASFR_Touch_StatueNotEligible");
            }

            if (!actor.CanReach(statue, PathEndMode.Touch, Danger.Some))
            {
                return MindExpansionText.T("MEASFR_Touch_CannotReach");
            }

            if (!actor.CanReserve(statue, 1, -1, null, false))
            {
                return MindExpansionText.T("MEASFR_Touch_Reserved");
            }

            return null;
        }

        public static Job TryCreateJob(Pawn actor, Thing_AsfrLivingStatue statue, out string failReason)
        {
            failReason = GetUnavailableReason(actor, statue);
            if (!string.IsNullOrEmpty(failReason))
            {
                return null;
            }

            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(
                AsfrSolidificationRules.TouchStatueJobDefName);
            if (def == null)
            {
                failReason = MindExpansionText.T("MEASFR_Touch_Unavailable");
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
                    MindExpansionText.T("MEASFR_Float_TouchStatue_Disabled", label, reason),
                    null);
            }

            return new FloatMenuOption(
                MindExpansionText.T("MEASFR_Float_TouchStatue", label),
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
