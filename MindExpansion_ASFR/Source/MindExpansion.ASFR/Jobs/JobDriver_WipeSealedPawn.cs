using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    public class JobDriver_WipeSealedPawn : JobDriver
    {
        private const TargetIndex StandInd = TargetIndex.A;
        private const TargetIndex SubjectInd = TargetIndex.B;
        private const int WipeDurationTicks = 150;

        private Building_AsfrDisplayStand Stand
        {
            get { return job.GetTarget(StandInd).Thing as Building_AsfrDisplayStand; }
        }

        private Thing Subject
        {
            get { return job.GetTarget(SubjectInd).Thing; }
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve(Stand, job, 1, -1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDestroyedOrNull(StandInd);
            this.FailOn(() => Stand == null || !Stand.HasDisplayedAny);

            yield return Toils_Goto.GotoThing(StandInd, PathEndMode.Touch);

            Toil wipe = Toils_General.Wait(WipeDurationTicks, StandInd)
                .WithProgressBarToilDelay(StandInd);
            wipe.FailOn(() => Stand == null || !Stand.HasDisplayedAny);
            yield return wipe;

            Toil settle = ToilMaker.MakeToil("AsfrSettleWipe");
            settle.defaultCompleteMode = ToilCompleteMode.Instant;
            settle.initAction = delegate
            {
                Building_AsfrDisplayStand s = Stand;
                if (s == null || !s.HasDisplayedAny)
                {
                    return;
                }

                s.WipeDesignated = false;
                if (s.HasDisplayedStatue && s.DisplayedStatue != null)
                {
                    Room room = s.GetRoom();
                    string roomLabel = room != null && !room.PsychologicallyOutdoors && room.Role != null
                        ? room.Role.label
                        : MindExpansionText.T("MEASFR_Stand_Outdoors");
                    AsfrPendingContactEvidence evidence = AsfrPendingContactEvidence.ForContactInRoom(room);
                    s.DisplayedStatue.RecordObjectiveEvent("MEASFR_StatueEvt_Wiped", pawn.LabelShort, roomLabel);
                    if (AsfrAnimalRules.IsHumanSubject(s.DisplayedStatue.InnerPawn))
                    {
                        s.DisplayedStatue.RecordPendingInteraction(
                            AsfrStatueInteractionKind.Wipe,
                            pawn,
                            roomLabel,
                            evidence);
                    }
                    return;
                }

                if (s.HasDisplayedSealedPawn && s.DisplayedPawn != null)
                {
                    Comp_AsfrSocialExperience social = s.DisplayedPawn.GetComp<Comp_AsfrSocialExperience>();
                    if (social != null)
                    {
                        social.RecordExperience(pawn, AsfrVisitKind.Wipe, s.GetRoom());
                    }
                }
            };
            yield return settle;
        }
    }

    public class WorkGiver_WipeSealedPawn : WorkGiver_Scanner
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
                if (s != null && s.Spawned && s.HasDisplayedAny && s.WipeDesignated)
                {
                    yield return s;
                }
            }
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            Building_AsfrDisplayStand stand = t as Building_AsfrDisplayStand;
            if (stand == null
                || !stand.HasDisplayedAny
                || !stand.IsHumanExhibitDisplayed
                || stand.DisplayedPawn == pawn
                || (!forced && !stand.WipeDesignated)
                || !pawn.CanReserveAndReach(stand, PathEndMode.Touch, Danger.Some, 1, -1, null, forced))
            {
                return null;
            }

            Thing subject = (Thing)stand.DisplayedStatue ?? stand.DisplayedPawn;
            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(AsfrSolidificationRules.WipeSealedJobDefName);
            return def != null ? JobMaker.MakeJob(def, stand, subject) : null;
        }
    }
}
