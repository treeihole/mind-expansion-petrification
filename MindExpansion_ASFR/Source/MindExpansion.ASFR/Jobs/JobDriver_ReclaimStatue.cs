using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// One player-confirmed statue reclamation order. It carries the statue to a real vanilla
    /// workstation (interaction cell), works for 1600 ticks with the vanilla progress bar,
    /// then re-verifies every binding and commits death through vanilla Pawn.Kill exactly once.
    /// Any interruption or failed check before that commit leaves the original alive.
    /// </summary>
    public class JobDriver_ReclaimStatue : JobDriver
    {
        private const TargetIndex StatueInd = TargetIndex.A;
        private const TargetIndex StationInd = TargetIndex.B;
        private const TargetIndex WorkCellInd = TargetIndex.C;
        private static readonly Dictionary<Job, AsfrReclamationOrder> PendingOrdersByJob = new Dictionary<Job, AsfrReclamationOrder>();

        private AsfrReclamationOrder order = new AsfrReclamationOrder();
        private int workTicksDone;
        private bool settled;
        private bool rejectMessageSent;
        private bool placedAtStation;

        public AsfrReclamationOrder Order
        {
            get { return order; }
        }

        private Thing_AsfrLivingStatue Statue
        {
            get
            {
                LocalTargetInfo target = job != null ? job.GetTarget(StatueInd) : LocalTargetInfo.Invalid;
                return target.Thing as Thing_AsfrLivingStatue;
            }
        }

        private Building Station
        {
            get
            {
                LocalTargetInfo target = job != null ? job.GetTarget(StationInd) : LocalTargetInfo.Invalid;
                return target.Thing as Building;
            }
        }

        public static Job CreateJob(
            AsfrReclamationOrder order,
            Thing_AsfrLivingStatue statue,
            Building station)
        {
            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ReclaimStatueJobDefName);
            if (def == null || order == null || statue == null || station == null)
            {
                return null;
            }

            Job job = JobMaker.MakeJob(def, statue, station);
            job.count = 1;
            job.playerForced = true;
            job.SetTarget(WorkCellInd, new LocalTargetInfo(order.workCell));
            if (PendingOrdersByJob.Count > 64)
            {
                PendingOrdersByJob.Clear();
            }
            PendingOrdersByJob[job] = order;
            return job;
        }

        internal static void ClearPendingOrder(Job job)
        {
            if (job != null)
            {
                PendingOrdersByJob.Remove(job);
            }
        }

        private void EnsureOrderAttached(bool consume)
        {
            if (job == null)
            {
                return;
            }

            if (order == null || string.IsNullOrEmpty(order.orderId))
            {
                AsfrReclamationOrder pending;
                if (PendingOrdersByJob.TryGetValue(job, out pending) && pending != null)
                {
                    order = pending;
                }
            }

            if (consume)
            {
                PendingOrdersByJob.Remove(job);
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref order, "MEASFR_ReclamationJobOrder");
            if (order == null)
            {
                order = new AsfrReclamationOrder();
            }

            Scribe_Values.Look(ref workTicksDone, "MEASFR_ReclamationJobWorkDone", 0);
            Scribe_Values.Look(ref settled, "MEASFR_ReclamationJobSettled", false);
            Scribe_Values.Look(ref rejectMessageSent, "MEASFR_ReclamationJobRejectSent", false);
            Scribe_Values.Look(ref placedAtStation, "MEASFR_ReclamationJobPlaced", false);
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            EnsureOrderAttached(false);
            if (order == null
                || string.IsNullOrEmpty(order.orderId)
                || !order.MatchesWorker(pawn))
            {
                return false;
            }

            Thing_AsfrLivingStatue statue = Statue;
            Building station = Station;
            if (statue == null
                || station == null
                || !order.MatchesStatue(statue)
                || !order.MatchesStation(station))
            {
                return false;
            }

            return pawn.Reserve(statue, job, 1, -1, null, errorOnFailed)
                && pawn.Reserve(station, job, 1, -1, null, errorOnFailed);
        }

        private void EmitRejectOnce(string reasonKey)
        {
            if (rejectMessageSent)
            {
                return;
            }

            rejectMessageSent = true;
            string name = order != null ? order.originalPawnNameSnapshot : string.Empty;
            if (string.IsNullOrEmpty(name) && Statue != null)
            {
                name = Statue.LabelShort;
            }

            AsfrReclamationMessages.NotifyRejected(
                name,
                string.IsNullOrEmpty(reasonKey) ? AsfrReclamationReasons.WorkInterrupted : reasonKey);
        }

        private bool ValidateLive(out string reasonKey)
        {
            reasonKey = null;
            if (settled)
            {
                // The single settle toil has already committed/aborted this order. Never
                // let a global fail condition emit a contradictory rejection afterwards.
                return true;
            }

            if (order == null || string.IsNullOrEmpty(order.orderId))
            {
                reasonKey = AsfrReclamationReasons.OrderMismatch;
                return false;
            }

            if (!order.MatchesWorker(pawn))
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            if (!AsfrReclamationRules.IsWorkerAvailable(pawn, out reasonKey))
            {
                return false;
            }

            Thing_AsfrLivingStatue statue = Statue;
            Building station = Station;
            if (statue == null || statue.Destroyed || !order.MatchesStatue(statue))
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            if (station == null
                || station.Destroyed
                || !station.Spawned
                || !order.MatchesStation(station))
            {
                reasonKey = AsfrReclamationReasons.StationInvalid;
                return false;
            }

            if (station.Map != pawn.Map || (statue.Map != null && statue.Map != pawn.Map))
            {
                reasonKey = AsfrReclamationReasons.NotOnMap;
                return false;
            }

            Pawn original = statue.InnerPawn;
            if (original == null)
            {
                reasonKey = AsfrReclamationReasons.MissingInner;
                return false;
            }

            if (original.Dead || original.Destroyed)
            {
                reasonKey = AsfrReclamationReasons.InnerDead;
                return false;
            }

            if (GameComponent_AsfrTimedRecovery.IsRecoveryDueForStatue(
                    statue,
                    AsfrSolidificationRules.CurrentTick))
            {
                reasonKey = AsfrReclamationReasons.TimedRecoveryDue;
                return false;
            }

            if (original.thingIDNumber != order.originalPawnId
                || statue.OriginalPawnId != order.originalPawnId)
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            AsfrReclamationTargetKind targetKind;
            float animalBodySize;
            if (!AsfrReclamationRules.TryValidateReclamationTarget(
                    original,
                    statue,
                    out targetKind,
                    out animalBodySize,
                    out reasonKey))
            {
                return false;
            }

            if (targetKind != order.targetKind
                || !AsfrReclamationRules.IsSupportedFormulaVersion(order.targetKind, order.formulaVersion))
            {
                reasonKey = AsfrReclamationReasons.StaleIdentity;
                return false;
            }

            bool carriedByMe = pawn.carryTracker != null && pawn.carryTracker.CarriedThing == statue;
            if (!statue.Spawned && !carriedByMe)
            {
                reasonKey = AsfrReclamationReasons.NotOnMap;
                return false;
            }

            if (statue.UnsealDesignated)
            {
                reasonKey = AsfrReclamationReasons.UnsealQueued;
                return false;
            }

            Building_AsfrDisplayStand stand;
            if (Building_AsfrDisplayStand.TryGetStandForStatue(statue, out stand))
            {
                reasonKey = AsfrReclamationReasons.OnStand;
                return false;
            }

            WorldComponent_AsfrCustody custody = WorldComponent_AsfrCustody.Current;
            if (custody != null
                && (custody.IsInOffMapCustody(statue.StatueUid) || custody.ContainsPawn(original)))
            {
                reasonKey = AsfrReclamationReasons.Custody;
                return false;
            }

            AsfrReclamationMaterialSpec spec;
            if (!AsfrReclamationRules.TryResolveStatueSpec(statue, out spec, out reasonKey))
            {
                return false;
            }

            if (!spec.Matches(order.kind, order.stuffDefName, order.stationDefName))
            {
                reasonKey = AsfrReclamationReasons.OrderMismatch;
                return false;
            }

            if (!AsfrReclamationRules.IsStationUsable(station, pawn, spec, out reasonKey))
            {
                return false;
            }

            if (placedAtStation
                && (!statue.Spawned || statue.Map != pawn.Map || statue.Position != order.workCell))
            {
                reasonKey = AsfrReclamationReasons.StationNoSpace;
                return false;
            }

            return true;
        }

        private bool ValidateForWork(out string reasonKey)
        {
            if (!ValidateLive(out reasonKey))
            {
                return false;
            }

            Thing_AsfrLivingStatue statue = Statue;
            Building station = Station;
            if (!placedAtStation
                || statue == null
                || !statue.Spawned
                || statue.Map != pawn.Map
                || statue.Position != order.workCell)
            {
                reasonKey = AsfrReclamationReasons.StationNoSpace;
                return false;
            }

            if (!AsfrReclamationRules.IsValidWorkCell(station, statue.Map, order.workCell, statue, out reasonKey))
            {
                return false;
            }

            if (!AsfrReclamationRules.IsWorkerAtStation(pawn, station))
            {
                reasonKey = AsfrReclamationReasons.TooFar;
                return false;
            }

            return true;
        }

        private void DropCarriedStatueIfStillHeld()
        {
            Thing_AsfrLivingStatue statue = Statue;
            if (statue == null
                || pawn == null
                || pawn.carryTracker == null
                || pawn.carryTracker.CarriedThing != statue
                || pawn.Map == null)
            {
                return;
            }

            IntVec3 dropCell = pawn.PositionHeld;
            if (!dropCell.InBounds(pawn.Map))
            {
                dropCell = pawn.Position;
            }

            if (!dropCell.InBounds(pawn.Map))
            {
                return;
            }

            Thing _;
            pawn.carryTracker.TryDropCarriedThing(dropCell, ThingPlaceMode.Near, out _);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            EnsureOrderAttached(true);
            if (settled)
            {
                // The single settle toil already ran before this save. Keep a same-length
                // list so a restored curToilIndex is valid, but never replay work or settle.
                for (int i = 0; i < 7; i++)
                {
                    yield return MakeSkipToil();
                }

                yield break;
            }

            this.FailOnDestroyedOrNull(StatueInd);
            this.FailOnDestroyedOrNull(StationInd);
            this.FailOn(delegate
            {
                string reasonKey;
                if (ValidateLive(out reasonKey))
                {
                    return false;
                }

                EmitRejectOnce(reasonKey);
                return true;
            });
            AddFinishAction(delegate(JobCondition condition)
            {
                try
                {
                    DropCarriedStatueIfStillHeld();
                }
                catch (Exception ex)
                {
                    Log.Warning("[ASFR] Reclamation cleanup while carrying failed: "
                        + ex.GetType().Name + ": " + ex.Message);
                }
            });

            Thing_AsfrLivingStatue initialStatue = Statue;
            bool alreadyCarrying = initialStatue != null
                && pawn.carryTracker != null
                && pawn.carryTracker.CarriedThing == initialStatue;

            // Always emit the same seven toils in the same order. A reload restores
            // curToilIndex; omitting the first two toils when a pawn is already carrying
            // would shift every later toil index (and could skip placement/work).
            if (alreadyCarrying)
            {
                yield return MakeSkipToil();
                yield return MakeSkipToil();
            }
            else
            {
                yield return Toils_Goto.GotoThing(StatueInd, PathEndMode.ClosestTouch)
                    .FailOnDestroyedOrNull(StatueInd)
                    .FailOnSomeonePhysicallyInteracting(StatueInd);

                yield return Toils_Haul.StartCarryThing(StatueInd);
            }

            yield return Toils_Goto.GotoCell(WorkCellInd, PathEndMode.Touch);

            Toil place = ToilMaker.MakeToil("AsfrReclamationPlaceStatue");
            place.defaultCompleteMode = ToilCompleteMode.Instant;
            place.initAction = delegate
            {
                Thing_AsfrLivingStatue statue = Statue;
                Building station = Station;
                Map map = pawn.Map;
                if (statue == null
                    || station == null
                    || map == null
                    || pawn.carryTracker == null
                    || pawn.carryTracker.CarriedThing != statue)
                {
                    EmitRejectOnce(AsfrReclamationReasons.WorkInterrupted);
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                IntVec3 cell = job.GetTarget(WorkCellInd).Cell;
                string reasonKey;
                if (!AsfrReclamationRules.IsValidWorkCell(station, map, cell, out reasonKey))
                {
                    EmitRejectOnce(reasonKey);
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                Thing dropped;
                bool droppedOk = pawn.carryTracker.TryDropCarriedThing(
                    cell,
                    ThingPlaceMode.Direct,
                    out dropped);
                if (!droppedOk
                    || dropped != statue
                    || !statue.Spawned
                    || statue.Map != map
                    || statue.Position != cell)
                {
                    EmitRejectOnce(AsfrReclamationReasons.StationNoSpace);
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                placedAtStation = true;
            };
            yield return place;

            yield return Toils_Goto.GotoThing(StationInd, PathEndMode.InteractionCell);

            int remaining = AsfrReclamationRules.BaseWorkTicks - workTicksDone;
            if (remaining < 1)
            {
                remaining = 1;
            }

            Toil work = Toils_General.Wait(remaining, StationInd);
            work = work.WithProgressBarToilDelay(StationInd);

            EffecterDef effect = DefDatabase<EffecterDef>.GetNamedSilentFail(
                order.kind == AsfrReclamationKind.Smelt ? "Smelt" : "CutStone");
            if (effect != null)
            {
                work = ToilEffects.WithEffect(work, effect, StationInd);
            }

            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail(
                order.kind == AsfrReclamationKind.Smelt
                    ? "Recipe_Smelt"
                    : "Recipe_MakeStoneBlocks");
            if (sound != null)
            {
                work = ToilEffects.PlaySustainerOrSound(work, sound, 1f);
            }

            // Toils_General.Wait already owns tickIntervalAction for facing; add our
            // persisted progress tracker as a pre-tick interval action so the vanilla
            // progress bar / Wait completion logic is not replaced.
            work.AddPreTickIntervalAction(delegate(int delta)
            {
                if (workTicksDone < AsfrReclamationRules.BaseWorkTicks)
                {
                    int add = delta > 0 ? delta : 1;
                    workTicksDone = Math.Min(AsfrReclamationRules.BaseWorkTicks, workTicksDone + add);
                }

                Building station = Station;
                if (station != null && pawn != null && pawn.rotationTracker != null)
                {
                    pawn.rotationTracker.FaceTarget(station);
                }
            });
            work.AddFailCondition(delegate
            {
                string reasonKey;
                if (ValidateForWork(out reasonKey))
                {
                    return false;
                }

                EmitRejectOnce(reasonKey);
                return true;
            });
            yield return work;

            Toil settle = ToilMaker.MakeToil("AsfrSettleReclamation");
            settle.defaultCompleteMode = ToilCompleteMode.Instant;
            settle.initAction = delegate
            {
                workTicksDone = AsfrReclamationRules.BaseWorkTicks;
                SettleReclamation();
            };
            yield return settle;
        }

        private static Toil MakeSkipToil()
        {
            Toil skip = ToilMaker.MakeToil("AsfrReclamationAlreadyDone");
            skip.defaultCompleteMode = ToilCompleteMode.Instant;
            return skip;
        }

        private void SettleReclamation()
        {
            if (settled)
            {
                return;
            }

            settled = true;
            GameComponent_AsfrReclamation component = GameComponent_AsfrReclamation.Current;
            if (component == null)
            {
                Log.Error("[ASFR] Reclamation settlement has no GameComponent_AsfrReclamation.");
                return;
            }

            AsfrReclamationRecord existing = component.FindByOrderId(order.orderId);
            if (existing != null)
            {
                // Re-entry of the same order never kills or pays twice.
                component.ResumeRecord(existing);
                return;
            }

            if (workTicksDone < AsfrReclamationRules.BaseWorkTicks)
            {
                EmitRejectOnce(AsfrReclamationReasons.WorkInterrupted);
                return;
            }

            Thing_AsfrLivingStatue statue = Statue;
            Building station = Station;
            string reasonKey;
            if (!AsfrReclamationRules.ValidateFinalOrder(order, pawn, statue, station, out reasonKey))
            {
                EmitRejectOnce(reasonKey);
                return;
            }

            // Same-tick scheduling order guard: even when this job settles before
            // GameComponent_AsfrTimedRecovery ticks, the absolute due tick wins over an
            // irreversible death commit. No record/output is created here.
            if (AsfrTimedRecoveryRules.EvaluateReclamationGate(
                    AsfrSolidificationRules.CurrentTick,
                    GameComponent_AsfrTimedRecovery.FindRecordStatic(statue),
                    false) == AsfrReclamationExpiryGate.RefuseDueBeforeCommit)
            {
                EmitRejectOnce(AsfrReclamationReasons.TimedRecoveryDue);
                return;
            }

            AsfrReclamationRecord record = new AsfrReclamationRecord
            {
                order = order,
                phase = AsfrReclamationPhase.DeathCommitting,
                originalPawn = statue.InnerPawn,
                deathTick = -1,
                completedTick = -1,
                outputDeliveredCount = 0,
                pendingOutputThingId = -1,
                pendingOutputCount = 0,
                pendingOutputTargetId = -1,
                pendingOutputTargetBefore = -1,
                blockedOutputTargetId = -1,
                outputPlacedTick = -1,
                outputThingId = -1,
                shellConsumed = false,
                corpseConsumed = false,
                postDeathHookDone = false,
                postOutputHookDone = false,
                lastOutcome = string.Empty
            };
            component.RegisterRecord(record);
            component.BeginDeathCommit(record, pawn, statue);
        }
    }
}
