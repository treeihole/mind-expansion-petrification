using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Carries a materialized Thing_AsfrLivingStatue onto an indoor Building_AsfrDisplayStand.
    /// Interrupted carries safely drop the exact same statue Thing (which remains the sole
    /// owner of its inner Pawn) without duplication or loss.
    /// </summary>
    public class JobDriver_CarryStatueToStand : JobDriver
    {
        private const TargetIndex StatueInd = TargetIndex.A;
        private const TargetIndex StandInd = TargetIndex.B;

        private Thing_AsfrLivingStatue Statue
        {
            get { return job.GetTarget(StatueInd).Thing as Thing_AsfrLivingStatue; }
        }

        private Building_AsfrDisplayStand Stand
        {
            get { return job.GetTarget(StandInd).Thing as Building_AsfrDisplayStand; }
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve(Statue, job, 1, -1, null, errorOnFailed)
                && pawn.Reserve(Stand, job, 1, -1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDestroyedOrNull(StatueInd);
            this.FailOnDestroyedOrNull(StandInd);
            this.FailOn(() =>
            {
                Thing_AsfrLivingStatue s = Statue;
                Building_AsfrDisplayStand st = Stand;
                return s == null || st == null || !s.HasInnerPawn || !st.CanAcceptStatue(s);
            });

            yield return Toils_Goto.GotoThing(StatueInd, PathEndMode.ClosestTouch)
                .FailOnSomeonePhysicallyInteracting(StatueInd);

            Toil pickup = Toils_Haul.StartCarryThing(StatueInd);
            pickup.AddPreInitAction(delegate
            {
                Building_AsfrDisplayStand prev;
                if (Building_AsfrDisplayStand.TryGetStandForStatue(Statue, out prev))
                {
                    prev.ReleaseDisplayedStatue();
                }
            });
            yield return pickup;

            yield return Toils_Goto.GotoThing(StandInd, PathEndMode.Touch);

            Toil placeOnStand = ToilMaker.MakeToil("AsfrPlaceStatueOnStand");
            placeOnStand.defaultCompleteMode = ToilCompleteMode.Instant;
            placeOnStand.initAction = delegate
            {
                Thing_AsfrLivingStatue s = Statue;
                Building_AsfrDisplayStand st = Stand;
                if (s == null || st == null || !st.Spawned || !st.CanAcceptStatue(s))
                {
                    return;
                }

                Thing dropped;
                if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing == s)
                {
                    Building_AsfrDisplayStand.SuppressAutoBindOnReceive = true;
                    try
                    {
                        pawn.carryTracker.TryDropCarriedThing(st.Position, ThingPlaceMode.Direct, out dropped);
                    }
                    finally
                    {
                        Building_AsfrDisplayStand.SuppressAutoBindOnReceive = false;
                    }
                }

                if (s.Spawned && s.Map == st.Map && s.Position == st.Position)
                {
                    st.BindDisplayedStatue(s, pawn.LabelShort);
                }
            };
            yield return placeOnStand;
        }
    }

    public class WorkGiver_CarryStatueToStand : WorkGiver_Scanner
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

            IReadOnlyList<Building_AsfrDisplayStand> stands = Building_AsfrDisplayStand.GetStandsOnMap(pawn.Map);
            for (int i = 0; i < stands.Count; i++)
            {
                Building_AsfrDisplayStand st = stands[i];
                if (st != null && st.Spawned && !st.HasDisplayedAny && st.AssignedStatue != null)
                {
                    yield return st;
                }
            }
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (pawn == null || pawn.RaceProps == null || pawn.RaceProps.IsMechanoid)
            {
                return null;
            }

            Building_AsfrDisplayStand stand = t as Building_AsfrDisplayStand;
            if (stand == null
                || stand.AssignedStatue == null
                || stand.HasDisplayedAny
                || !stand.CanAcceptStatue(stand.AssignedStatue))
            {
                return null;
            }

            Thing_AsfrLivingStatue target = stand.AssignedStatue;
            if (!target.Spawned
                || target.Map != pawn.Map
                || !pawn.CanReserveAndReach(target, PathEndMode.ClosestTouch, Danger.Some, 1, -1, null, forced)
                || !pawn.CanReserveAndReach(stand, PathEndMode.Touch, Danger.Some, 1, -1, null, forced))
            {
                return null;
            }

            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.CarryStatueToStandJobDefName);
            if (def == null)
            {
                return null;
            }

            Job job = JobMaker.MakeJob(def, target, stand);
            job.count = 1;
            return job;
        }
    }
}
