using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Carries a single real fully sealed Pawn onto an indoor Building_AsfrDisplayStand.
    /// Interrupted carries drop the exact same Pawn cleanly without duplication or loss.
    /// </summary>
    public class JobDriver_CarrySealedToStand : JobDriver
    {
        private const TargetIndex TakeeInd = TargetIndex.A;
        private const TargetIndex StandInd = TargetIndex.B;

        private Pawn Takee
        {
            get { return job.GetTarget(TakeeInd).Thing as Pawn; }
        }

        private Building_AsfrDisplayStand Stand
        {
            get { return job.GetTarget(StandInd).Thing as Building_AsfrDisplayStand; }
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve(Takee, job, 1, -1, null, errorOnFailed)
                && pawn.Reserve(Stand, job, 1, -1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDestroyedOrNull(TakeeInd);
            this.FailOnDestroyedOrNull(StandInd);
            this.FailOn(() =>
            {
                Pawn t = Takee;
                Building_AsfrDisplayStand s = Stand;
                return t == null || s == null || !AsfrApi.IsFullySealed(t) || !s.CanAccept(t);
            });

            yield return Toils_Goto.GotoThing(TakeeInd, PathEndMode.ClosestTouch)
                .FailOnSomeonePhysicallyInteracting(TakeeInd);

            Toil pickup = Toils_Haul.StartCarryThing(TakeeInd);
            pickup.AddPreInitAction(delegate
            {
                Building_AsfrDisplayStand prev;
                if (Building_AsfrDisplayStand.TryGetStandForPawn(Takee, out prev))
                {
                    prev.ReleaseDisplayedPawn();
                }
            });
            yield return pickup;

            yield return Toils_Goto.GotoThing(StandInd, PathEndMode.Touch);

            Toil placeOnStand = ToilMaker.MakeToil("AsfrPlaceOnDisplayStand");
            placeOnStand.defaultCompleteMode = ToilCompleteMode.Instant;
            placeOnStand.initAction = delegate
            {
                Pawn t = Takee;
                Building_AsfrDisplayStand s = Stand;
                if (t == null || s == null || !s.Spawned || !s.CanAccept(t))
                {
                    return;
                }

                Thing dropped;
                if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing == t)
                {
                    pawn.carryTracker.TryDropCarriedThing(s.Position, ThingPlaceMode.Direct, out dropped);
                }

                if (t.Spawned && t.Map == s.Map && t.Position == s.Position)
                {
                    s.BindDisplayedPawn(t);
                }
            };
            yield return placeOnStand;
        }
    }

    public class WorkGiver_CarrySealedToStand : WorkGiver_Scanner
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
                Building_AsfrDisplayStand s = stands[i];
                if (s != null && s.Spawned && !s.HasDisplayedSealedPawn && s.AssignedPawn != null)
                {
                    yield return s;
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
                || stand.AssignedPawn == null
                || stand.HasDisplayedSealedPawn
                || !AsfrApi.IsFullySealed(stand.AssignedPawn)
                || !stand.CanAccept(stand.AssignedPawn))
            {
                return null;
            }

            Pawn target = stand.AssignedPawn;
            if (target == pawn
                || !target.Spawned
                || target.Map != pawn.Map
                || !pawn.CanReserveAndReach(target, PathEndMode.ClosestTouch, Danger.Some, 1, -1, null, forced)
                || !pawn.CanReserveAndReach(stand, PathEndMode.Touch, Danger.Some, 1, -1, null, forced))
            {
                return null;
            }

            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.CarryToStandJobDefName);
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
