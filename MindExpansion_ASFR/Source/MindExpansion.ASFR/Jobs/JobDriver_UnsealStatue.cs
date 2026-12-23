using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Unified transactional unsealing job executed on a materialized Thing_AsfrLivingStatue
    /// (invoked from either the statue's gizmo/float-menu OR right-clicking MEASFR_ResonanceAntidote
    /// via CompUsable_AsfrAntidote + CompTargetable_AsfrLivingStatue).
    /// P0 Safety: a valid, player-approved damaged attempt that fails the ONE HP/Max roll
    /// consumes exactly one dose and changes nothing else. Cancellation, stale or rising
    /// risk, expiry, no landing, internal refusal or a throwing rollback consume zero.
    /// Verifies the drop cell, checks TryReleasePawn/BeginAntidoteRecovery and atomically
    /// re-absorbs the exact same Pawn (restoring any display stand link) if recovery did
    /// not start. Never kills or invokes ResurrectionUtility on these internal failures.
    /// </summary>
    public class JobDriver_UnsealStatue : JobDriver
    {
        private const TargetIndex StatueInd = TargetIndex.A;
        private const TargetIndex AntidoteInd = TargetIndex.B;
        private const int UnsealWorkTicks = 240;

        /// <summary>
        /// Optional failure-injection hook for isolated QA verification (always null in play).
        /// </summary>
        internal static Func<Pawn, bool> RecoveryGateHook { get; set; }
        internal static Func<IntVec3, Map, bool> UnsealDropCellGateHook { get; set; }
        internal static int SuccessMessagesEmittedCount { get; set; }

        private bool settleEntered;
        private bool failIfDesignationCleared;
        private int pausedRemainingTicks = -1;
        private bool pauseMessageSent;

        public bool IsPausedForRisk
        {
            get { return pausedRemainingTicks >= 0; }
        }

        private Thing_AsfrLivingStatue Statue
        {
            get { return job.GetTarget(StatueInd).Thing as Thing_AsfrLivingStatue; }
        }

        private Thing Antidote
        {
            get { return job.GetTarget(AntidoteInd).Thing; }
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve(Statue, job, 1, -1, null, errorOnFailed)
                && pawn.Reserve(Antidote, job, 1, 1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            failIfDesignationCleared = Statue != null && Statue.UnsealDesignated;
            this.FailOnDestroyedOrNull(StatueInd);
            this.FailOn(() =>
                Statue == null
                || !Statue.Spawned
                || Statue.Map == null
                || !Statue.HasInnerPawn);
            this.FailOn(() =>
                failIfDesignationCleared
                && Statue != null
                && !Statue.UnsealDesignated);

            yield return Toils_Goto.GotoThing(AntidoteInd, PathEndMode.ClosestTouch)
                .FailOnDestroyedNullOrForbidden(AntidoteInd)
                .FailOnSomeonePhysicallyInteracting(AntidoteInd);

            yield return Toils_Haul.StartCarryThing(AntidoteInd, false, false, false)
                .FailOnDestroyedNullOrForbidden(AntidoteInd);

            yield return Toils_Goto.GotoThing(StatueInd, PathEndMode.Touch);

            Toil applyWork = Toils_General.Wait(UnsealWorkTicks, StatueInd)
                .WithProgressBarToilDelay(StatueInd);
            Action existingTick = applyWork.tickAction;
            applyWork.tickAction = delegate
            {
                if (existingTick != null)
                {
                    existingTick();
                }

                TickUnsealWork();
            };
            applyWork.FailOn(() =>
                Statue == null
                || !Statue.Spawned
                || Statue.Map == null
                || !Statue.HasInnerPawn
                || pawn.carryTracker == null
                || pawn.carryTracker.CarriedThing == null
                || pawn.carryTracker.CarriedThing.def.defName != AsfrSolidificationRules.AntidoteItemDefName);
            yield return applyWork;

            Toil settle = ToilMaker.MakeToil("AsfrSettleUnsealStatue");
            settle.defaultCompleteMode = ToilCompleteMode.Instant;
            settle.initAction = delegate
            {
                if (settleEntered)
                {
                    return;
                }

                settleEntered = true;
                Thing_AsfrLivingStatue targetStatue = Statue;
                Map map = targetStatue != null ? targetStatue.Map : null;
                Thing carried = pawn.carryTracker != null ? pawn.carryTracker.CarriedThing : null;
                if (targetStatue == null
                    || !targetStatue.Spawned
                    || map == null
                    || !targetStatue.HasInnerPawn
                    || targetStatue.InnerPawn == null
                    || targetStatue.InnerPawn.Dead
                    || targetStatue.InnerPawn.Destroyed
                    || targetStatue.InnerPawn.thingIDNumber != targetStatue.OriginalPawnId
                    || carried == null
                    || carried.Destroyed
                    || carried.stackCount < 1
                    || carried.def.defName != AsfrSolidificationRules.AntidoteItemDefName)
                {
                    return;
                }

                // Expiry priority for the ordinary antidote path too: if the absolute
                // timed due tick has arrived, do not consume a vial or start a 12500-tick
                // course. The timed component restores directly (or waits for safe landing).
                if (GameComponent_AsfrTimedRecovery.IsRecoveryDueForStatue(
                        targetStatue,
                        AsfrSolidificationRules.CurrentTick))
                {
                    AsfrUnsealRiskRuntime.NoteOutcome("DuePriorityZeroCost");
                    return;
                }

                if (targetStatue.HitPoints <= 0
                    || targetStatue.EffectiveMaxHitPoints <= 0
                    || !targetStatue.CanAttemptUnsealNow)
                {
                    AsfrUnsealRiskRuntime.NoteOutcome("RiskPausedOrInvalid");
                    return;
                }

                IntVec3 dropCell;
                if (!TryFindValidUnsealCell(targetStatue.Position, map, out dropCell))
                {
                    Messages.Message(
                        MindExpansionText.T("MEASFR_Statue_UnsealBlocked", targetStatue.LabelShort),
                        targetStatue,
                        MessageTypeDefOf.RejectInput,
                        false);
                    return;
                }

                // Read the committed values only after the landing/expiry checks, at
                // the actual injection boundary. A hook or callback during preflight
                // cannot leave us rolling against an earlier HP snapshot.
                int currentHitPoints = targetStatue.HitPoints;
                int currentMaxHitPoints = targetStatue.EffectiveMaxHitPoints;
                if (currentHitPoints <= 0
                    || currentMaxHitPoints <= 0
                    || !targetStatue.CanAttemptUnsealNow)
                {
                    AsfrUnsealRiskRuntime.NoteOutcome("RiskPausedOrInvalid");
                    return;
                }

                // Only a valid, player-approved damaged attempt reaches this call. The
                // float current HP / current Max HP odds are drawn ONCE, before any
                // pawn/handoff/timer/notification callback. A full shell never draws.
                if (currentHitPoints < currentMaxHitPoints)
                {
                    float unitRoll = AsfrUnsealRiskRuntime.DrawUnitRollOnce();
                    bool riskSucceeded = AsfrStatueDurabilityRules.RollSucceeds(
                        currentHitPoints,
                        currentMaxHitPoints,
                        unitRoll);
                    if (!riskSucceeded)
                    {
                        Thing failedDose = null;
                        try
                        {
                            failedDose = carried.SplitOff(1);
                        }
                        catch (Exception splitError)
                        {
                            Log.Error("[ASFR] Risk-failure dose split threw; nothing further will be consumed: "
                                + splitError.GetType().Name + ": " + splitError.Message);
                        }

                        if (failedDose == null)
                        {
                            AsfrUnsealRiskRuntime.NoteOutcome("RiskFailureConsumeFailed");
                            return;
                        }

                        // Probability failure is the one zero-release consumption path:
                        // only this exact one dose is removed. The original, shell HP,
                        // holder, history, timer and every other inventory stack stay put.
                        failedDose.Destroy(DestroyMode.Vanish);
                        targetStatue.CancelUnsealOrderAndConsent();
                        AsfrUnsealRiskRuntime.NoteOutcome("RiskFailedConsumedOne");
                        Messages.Message(
                            MindExpansionText.T("MEASFR_UnsealRisk_FailedMessage", targetStatue.LabelShort),
                            targetStatue,
                            MessageTypeDefOf.NegativeEvent,
                            false);
                        return;
                    }

                    AsfrUnsealRiskRuntime.NoteOutcome("RiskPassed");
                }

                // Re-check automatic-expiry priority at the actual release boundary.
                // It may have become due without any callback interleaving; it still wins
                // with zero consumption and without rolling a second time.
                if (GameComponent_AsfrTimedRecovery.IsRecoveryDueForStatue(
                        targetStatue,
                        AsfrSolidificationRules.CurrentTick))
                {
                    AsfrUnsealRiskRuntime.NoteOutcome("DuePriorityZeroCost");
                    return;
                }

                int pawnId = targetStatue.OriginalPawnId;
                GameComponent_AsfrMigration.SuppressMaterializationForPawnId = pawnId;
                try
                {
                    // Shared minimal F5/F7 transaction: snapshot -> B11 prepare -> TryReleasePawn
                    // (display-stand unbind only after the verified drop). Refusals before this
                    // point leave Pawn, stand, statue ledger and antidote untouched.
                    AsfrRecoveryLease lease;
                    AsfrRecoveryLeaseFailure failure;
                    string detail;
                    if (!AsfrStatueRecoveryFlow.TryAcquireLease(
                            targetStatue,
                            pawn,
                            dropCell,
                            map,
                            out lease,
                            out failure,
                            out detail))
                    {
                        Messages.Message(
                            MindExpansionText.T("MEASFR_Statue_UnsealBlocked", targetStatue.LabelShort),
                            targetStatue,
                            MessageTypeDefOf.RejectInput,
                            false);
                        return;
                    }

                    Pawn released = lease.releasedPawn;

                    // P0 Safety: MUST verify BeginAntidoteRecovery returns true BEFORE consuming
                    // antidote or destroying the empty statue! On failure (or a throwing gate),
                    // cancel the prepared snapshot reservation, atomically re-absorb the exact
                    // same Pawn and restore any display stand link!
                    bool recoveryStarted;
                    try
                    {
                        bool recoveryAllowed = RecoveryGateHook == null || RecoveryGateHook(released);
                        recoveryStarted = recoveryAllowed && AsfrApi.BeginAntidoteRecovery(released);
                    }
                    catch (Exception recoveryError)
                    {
                        recoveryStarted = false;
                        Log.Error("[ASFR] Statue recovery start threw; rolling back as a recovery refusal: "
                            + recoveryError.GetType().Name + ": " + recoveryError.Message);
                    }

                    if (!recoveryStarted)
                    {
                        AsfrStatueRecoveryFlow.RollbackAfterFailedRecoveryStart(lease);
                        Messages.Message(
                            MindExpansionText.T("MEASFR_Statue_UnsealRecoveryFailed", targetStatue.LabelShort),
                            targetStatue,
                            MessageTypeDefOf.RejectInput,
                            false);
                        return;
                    }

                    // Physical success (release + recovery started). From here on the released
                    // Pawn is the only owner of the pending ledger: confirm the persisted record
                    // and advance the separated psychological stages. A failure in this part
                    // leaves the record on the Pawn for its own tick path; it must NEVER roll
                    // back or repeat the physical unseal.
                    AsfrStatueRecoveryFlow.CompleteHandoffAfterPhysicalSuccess(lease);

                    // A successful ordinary unseal keeps its normal drug/course and cancels
                    // this statue's automatic recovery only now, after physical success. A
                    // refused/rolled-back unseal above left the timer intact.
                    GameComponent_AsfrTimedRecovery.CancelForManualUnsealStatic(lease.statue);

                    // Alpha.3 Tasks E/F: apply any pending post-unseal join identity (e.g.
                    // trader-purchased human -> Slave/Colonist, or settlement-buyback animal
                    // -> PlayerAnimal) EXACTLY ONCE after physical unseal has committed.
                    AsfrTradeSettlement.ApplyPendingJoinAfterUnseal(targetStatue, released);

                    // Success confirmed: consume EXACTLY ONE antidote, destroy now-empty statue,
                    // and emit completion message once.
                    Thing used = carried.SplitOff(1);
                    used.Destroy(DestroyMode.Vanish);

                    targetStatue.ClearUnsealRiskConsent();
                    targetStatue.Destroy(DestroyMode.Vanish);

                    SuccessMessagesEmittedCount++;
                    Messages.Message(
                        MindExpansionText.T("MEASFR_Statue_UnsealSucceeded", released.LabelShort),
                        released,
                        MessageTypeDefOf.PositiveEvent,
                        false);

                    // 39-1 success notification only: all release/rollback/consumption/
                    // destruction steps above have already committed for the ordinary
                    // injector path. Ordinary statues have no promise record and are untouched.
                    AsfrSosPromiseRuntime.NotifyOrdinaryUnsealSucceeded(
                        lease.releasedPawn,
                        lease.rescuer,
                        lease.statueUid,
                        lease.originalPawn != null ? lease.originalPawn.thingIDNumber : -1);
                }
                finally
                {
                    if (GameComponent_AsfrMigration.SuppressMaterializationForPawnId == pawnId)
                    {
                        GameComponent_AsfrMigration.SuppressMaterializationForPawnId = -1;
                    }
                }
            };

            yield return settle;
        }

        /// <summary>
        /// The unseal work is a real delay whose remaining ticks freeze while the
        /// persisted approval no longer covers the increased risk. If repair restores
        /// the ratio, or the player approves the newly shown risk, the same job resumes
        /// without dropping the carried antidote or changing any inventory count.
        /// </summary>
        private void TickUnsealWork()
        {
            Thing_AsfrLivingStatue target = Statue;
            if (target == null
                || target.Destroyed
                || !target.Spawned
                || target.Map == null
                || !target.HasInnerPawn)
            {
                return;
            }

            if (target.CanAttemptUnsealNow)
            {
                if (pausedRemainingTicks > 0 && ticksLeftThisToil < pausedRemainingTicks)
                {
                    ticksLeftThisToil = pausedRemainingTicks;
                }

                pausedRemainingTicks = -1;
                pauseMessageSent = false;
                return;
            }

            if (!target.UnsealDesignated)
            {
                // A stale queued/second-doctor job whose designation and approval were
                // already cleared by a failed attempt must not sit paused forever holding
                // reservations. The player's new explicit order creates a fresh job.
                pawn.jobs.EndCurrentJob(JobCondition.Incompletable, true, false);
                return;
            }

            AsfrUnsealRiskRuntime.NotePaused();
            int remainingAfterThisTick = ticksLeftThisToil;
            if (pausedRemainingTicks < 0)
            {
                pausedRemainingTicks = Math.Max(2, remainingAfterThisTick);
            }

            ticksLeftThisToil = pausedRemainingTicks;
            if (!pauseMessageSent)
            {
                pauseMessageSent = true;
                AsfrUnsealRiskRuntime.NoteOutcome("PausedRiskIncreased");
                Messages.Message(
                    MindExpansionText.T("MEASFR_UnsealRisk_PausedMessage", target.LabelShort),
                    target,
                    MessageTypeDefOf.RejectInput,
                    false);
            }
        }

        public static bool TryFindValidUnsealCell(IntVec3 origin, Map map, out IntVec3 result)
        {
            result = IntVec3.Invalid;
            if (map == null || !origin.InBounds(map))
            {
                return false;
            }

            if (UnsealDropCellGateHook != null && !UnsealDropCellGateHook(origin, map))
            {
                return false;
            }

            return AsfrStatueRecoveryFlow.TryFindLandingCell(origin, map, out result);
        }

        public static Thing FindBestAntidote(Pawn doctor, Thing_AsfrLivingStatue statue, out string failReason)
        {
            failReason = null;
            if (doctor == null || statue == null || !statue.HasInnerPawn)
            {
                failReason = MindExpansionText.T("MEASFR_Statue_UnsealUnavailable");
                return null;
            }

            if (!statue.Spawned || statue.Map == null)
            {
                failReason = MindExpansionText.T("MEASFR_Statue_UnsealMustBeOnMap");
                return null;
            }

            if (doctor.health == null
                || doctor.health.capacities == null
                || !doctor.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
            {
                failReason = MindExpansionText.T("MEASFR_Statue_IncapableDoctor");
                return null;
            }

            ThingDef antidoteDef = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.AntidoteItemDefName);
            if (antidoteDef == null)
            {
                failReason = MindExpansionText.T("MEASFR_Statue_NeedAntidote");
                return null;
            }

            Thing found = GenClosest.ClosestThingReachable(
                statue.Position,
                statue.Map,
                ThingRequest.ForDef(antidoteDef),
                PathEndMode.ClosestTouch,
                TraverseParms.For(doctor),
                9999f,
                t => t != null
                    && !t.IsForbidden(doctor)
                    && doctor.CanReserve(t, 1, 1));

            if (found == null)
            {
                failReason = MindExpansionText.T("MEASFR_Statue_NeedAntidote");
                return null;
            }

            return found;
        }

        public static Job CreateJob(Thing_AsfrLivingStatue statue, Thing antidote)
        {
            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.UnsealStatueJobDefName);
            if (def == null || statue == null || antidote == null)
            {
                return null;
            }

            Job job = JobMaker.MakeJob(def, statue, antidote);
            job.count = 1;
            return job;
        }
    }

    public class WorkGiver_UnsealStatue : WorkGiver_Scanner
    {
        public override PathEndMode PathEndMode
        {
            get { return PathEndMode.Touch; }
        }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            if (pawn == null || pawn.Map == null)
            {
                yield break;
            }

            IReadOnlyList<Thing_AsfrLivingStatue> statues = Thing_AsfrLivingStatue.GetStatuesOnMap(pawn.Map);
            for (int i = 0; i < statues.Count; i++)
            {
                Thing_AsfrLivingStatue s = statues[i];
                if (s != null && s.Spawned && s.HasInnerPawn && s.UnsealDesignated)
                {
                    yield return s;
                }
            }
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            Thing_AsfrLivingStatue statue = t as Thing_AsfrLivingStatue;
            if (statue == null
                || !statue.Spawned
                || !statue.HasInnerPawn
                || (!forced && !statue.UnsealDesignated)
                || !pawn.CanReserveAndReach(statue, PathEndMode.Touch, Danger.Some, 1, -1, null, forced))
            {
                return null;
            }

            // Damaged shells need the player's persisted approval even when a WorkGiver
            // is forced, called by a second doctor, or wakes an old designation from a
            // save. Full shells remain unconditionally allowed without a dialog.
            if (!statue.CanAttemptUnsealNow)
            {
                if (forced)
                {
                    JobFailReason.Is(MindExpansionText.T("MEASFR_UnsealRisk_NeedsConfirmation"));
                }

                return null;
            }

            string _;
            Thing antidote = JobDriver_UnsealStatue.FindBestAntidote(pawn, statue, out _);
            if (antidote == null)
            {
                return null;
            }

            return JobDriver_UnsealStatue.CreateJob(statue, antidote);
        }
    }
}
