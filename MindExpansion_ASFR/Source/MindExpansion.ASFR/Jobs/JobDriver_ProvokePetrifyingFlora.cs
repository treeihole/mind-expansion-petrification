using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    public class JobDriver_ProvokePetrifyingFlora : JobDriver
    {
        private const TargetIndex FloraInd = TargetIndex.A;
        private const TargetIndex StandOffInd = TargetIndex.B;
        private const int ProvokeDurationTicks = 120;

        private Thing Flora
        {
            get { return job.GetTarget(FloraInd).Thing; }
        }

        private Comp_AsfrPetrifyingFlora FloraComp
        {
            get { return Flora != null ? Flora.TryGetComp<Comp_AsfrPetrifyingFlora>() : null; }
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve(Flora, job, 1, -1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedNullOrForbidden(FloraInd);
            this.FailOn(() =>
            {
                Comp_AsfrPetrifyingFlora comp = FloraComp;
                return comp == null || !comp.IsArmed;
            });

            yield return Toils_Goto.GotoCell(StandOffInd, PathEndMode.OnCell);

            Toil provokeWait = Toils_General.Wait(ProvokeDurationTicks, FloraInd)
                .WithProgressBarToilDelay(FloraInd);
            provokeWait.FailOn(() =>
            {
                Thing flora = Flora;
                if (flora == null || !flora.Spawned || pawn.Map != flora.Map)
                {
                    return true;
                }

                float dist = pawn.Position.DistanceTo(flora.Position);
                return dist <= AsfrSolidificationRules.FloraRadius
                    || dist > AsfrSolidificationRules.FloraProvokeMaxRange + 1.5f
                    || !GenSight.LineOfSight(pawn.Position, flora.Position, pawn.Map, true);
            });
            yield return provokeWait;

            Toil trigger = ToilMaker.MakeToil("AsfrProvokeDischarge");
            trigger.defaultCompleteMode = ToilCompleteMode.Instant;
            trigger.initAction = delegate
            {
                Comp_AsfrPetrifyingFlora comp = FloraComp;
                if (comp != null && comp.IsArmed)
                {
                    comp.TryProvokeSafeDischarge(pawn);
                }
            };
            yield return trigger;
        }
    }
}
