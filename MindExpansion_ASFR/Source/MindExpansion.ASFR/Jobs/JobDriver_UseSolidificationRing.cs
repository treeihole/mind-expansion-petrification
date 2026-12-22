using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Player-requested, consent-gated ring operation. No WorkGiver or JoyGiver creates
    /// this Job. `job.count` carries only the building-local request sequence, so a stale
    /// Job from a withdrawn request can never drive a newer material selection/request.
    /// </summary>
    public class JobDriver_UseSolidificationRing : JobDriver
    {
        private const TargetIndex RingInd = TargetIndex.A;
        private const TargetIndex RequesterInd = TargetIndex.B;

        private Building_AsfrSolidificationRing Ring
        {
            get
            {
                LocalTargetInfo target = job != null ? job.GetTarget(RingInd) : LocalTargetInfo.Invalid;
                return target.Thing as Building_AsfrSolidificationRing;
            }
        }

        public static Job CreateJob(
            Building_AsfrSolidificationRing ring,
            Pawn requester,
            int requestSequence)
        {
            if (ring == null || requester == null || requestSequence <= 0)
            {
                return null;
            }

            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(AsfrRingRules.RingJobDefName);
            if (def == null)
            {
                return null;
            }

            Job job = JobMaker.MakeJob(def, ring, requester);
            job.count = requestSequence;
            return job;
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            Building_AsfrSolidificationRing ring = Ring;
            if (ring == null || pawn == null)
            {
                return false;
            }

            string reason;
            AsfrRingRequest request;
            if (!ring.TryGetActiveRequest(pawn, job.count, out request, out reason)
                || !AsfrRingRuntime.TryGetHardEligibilityReason(pawn, out reason))
            {
                return false;
            }

            if (request == null
                || !AsfrRingGeometry.FootprintContains(ring.Position, ring.Rotation, request.workCell))
            {
                return false;
            }

            return pawn.Reserve(ring, job, 1, -1, null, errorOnFailed)
                && pawn.Reserve(new LocalTargetInfo(request.workCell), job, 1, -1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDestroyedOrNull(RingInd);
            this.FailOn(delegate
            {
                Building_AsfrSolidificationRing ring = Ring;
                if (ring == null || pawn == null)
                {
                    return true;
                }

                string reason;
                return !ring.ValidateForApproach(pawn, job.count, out reason);
            });

            Building_AsfrSolidificationRing initialRing = Ring;
            if (initialRing == null)
            {
                yield break;
            }

            AsfrRingRequest initialRequest = initialRing.ActiveRequest;
            if (initialRequest == null
                || !AsfrRingGeometry.FootprintContains(
                    initialRing.Position,
                    initialRing.Rotation,
                    initialRequest.workCell))
            {
                yield break;
            }

            IntVec3 lockedWorkCell = initialRequest.workCell;
            yield return Toils_Goto.GotoCell(lockedWorkCell, PathEndMode.OnCell);

            Toil enter = ToilMaker.MakeToil("AsfrRingEnterCenter");
            enter.defaultCompleteMode = ToilCompleteMode.Instant;
            enter.initAction = delegate
            {
                Building_AsfrSolidificationRing ring = Ring;
                string reason;
                if (ring == null || !ring.ValidateForWork(pawn, job.count, out reason))
                {
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                if (pawn != null)
                {
                    // Strip all apparel & held equipment cleanly outside the 2x2 ring
                    // footprint before scanning begins so the pawn enters nude and
                    // workCell stays completely free for exact-origin statue placement.
                    // R8: preflight + actual failures both stop the scan explicitly.
                    // Already dropped originals stay as unique map Things.
                    string stripReason;
                    int strippedCount;
                    if (!AsfrRingStripService.TryStrip(pawn, ring, out stripReason, out strippedCount))
                    {
                        ring.CancelActiveRequest(
                            string.IsNullOrEmpty(stripReason)
                                ? AsfrRingRules.ReasonStripFailed
                                : stripReason,
                            false,
                            true);
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    // R7 P1: ring.Rotation points toward the support wall, so the open
                    // front faces ring.Rotation.Opposite (e.g. North wall -> South/player).
                    pawn.Rotation = ring.Rotation.Opposite;
                }
            };
            yield return enter;

            // R7 38-1R: work completion and the progress bar share request.workTicksDone.
            // We deliberately do NOT use Toils_General.Wait's Delay countdown: vanilla
            // DriverTick ends a Delay toil before DriverTickInterval gets the final tick,
            // which left 599/600 in R6. This toil is Never-completed by timer; only the
            // validated effective-delta accumulation reaching 600 calls ReadyForNextToil.
            bool reachedCompletion = false;
            Toil work = ToilMaker.MakeToil("AsfrRingWork");
            work.defaultCompleteMode = ToilCompleteMode.Never;
            work.handlingFacing = true;
            work.socialMode = RandomSocialMode.Off;
            work.initAction = delegate
            {
                Building_AsfrSolidificationRing ring = Ring;
                string reason;
                if (ring == null || !ring.ValidateForWork(pawn, job.count, out reason))
                {
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                if (pawn != null && pawn.pather != null)
                {
                    pawn.pather.StopDead();
                }

                if (pawn != null)
                {
                    pawn.Rotation = ring.Rotation.Opposite;
                }
            };

            // This pre-interval action is registered before WithProgressBar so the bar's
            // getter observes the value produced by this same effective delta.
            work.AddPreTickIntervalAction(delegate(int delta)
            {
                Building_AsfrSolidificationRing ring = Ring;
                if (ring == null)
                {
                    reachedCompletion = false;
                    return;
                }

                string reason;
                if (!ring.ValidateForWork(pawn, job.count, out reason))
                {
                    reachedCompletion = false;
                    return;
                }

                reachedCompletion = ring.AdvanceWork(pawn, job.count, delta);
            });

            // DriverTickInterval runs this after the pre-interval actions. R7 P1 pins
            // the original Pawn's facing to ring.Rotation on every active work tick so
            // the scan preview and the finally materialized statue share the ring Rot4.
            work.tickIntervalAction = delegate(int delta)
            {
                Building_AsfrSolidificationRing ring = Ring;
                string reason;
                if (ring == null || !ring.ValidateForWork(pawn, job.count, out reason))
                {
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                if (pawn != null)
                {
                    pawn.Rotation = ring.Rotation.Opposite;
                }

                if (reachedCompletion)
                {
                    ReadyForNextToil();
                }
            };

            work.AddFailCondition(delegate
            {
                Building_AsfrSolidificationRing ring = Ring;
                if (ring == null)
                {
                    return true;
                }

                string reason;
                return !ring.ValidateForWork(pawn, job.count, out reason);
            });
            work.WithProgressBar(
                RingInd,
                delegate
                {
                    Building_AsfrSolidificationRing ring = Ring;
                    return ring != null ? ring.RingLiftProgress01 : 0f;
                },
                false,
                -0.85f,
                false);
            yield return work;

            Toil settle = ToilMaker.MakeToil("AsfrRingSettleMaterialization");
            settle.defaultCompleteMode = ToilCompleteMode.Never;
            settle.initAction = delegate
            {
                Building_AsfrSolidificationRing ring = Ring;
                if (ring == null)
                {
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                try
                {
                    ring.TryCompleteRequest(pawn, job.count);
                    if (pawn != null && !pawn.Spawned)
                    {
                        // Pawn was safely materialized into the statue container; leave
                        // settle in Never mode without triggering vanilla JobDriver_Wait.
                        if (pawn.jobs != null)
                        {
                            pawn.jobs.ClearQueuedJobs(false);
                        }
                        return;
                    }
                    EndJobWith(JobCondition.Incompletable);
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR] Solidification ring settlement threw: "
                        + ex.GetType().Name + ": " + ex.Message);
                    ring.CancelActiveRequest(AsfrRingRules.ReasonInternalFailure, false, true);
                    if (pawn != null && pawn.Spawned)
                    {
                        EndJobWith(JobCondition.Incompletable);
                    }
                }
            };
            yield return settle;
        }
    }
}
