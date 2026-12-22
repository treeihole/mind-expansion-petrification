using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    public class WorkGiver_ProvokePetrifyingFlora : WorkGiver_Scanner
    {
        public override PathEndMode PathEndMode
        {
            get { return PathEndMode.None; }
        }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            if (pawn == null || pawn.Map == null)
            {
                yield break;
            }

            MapComponent_AsfrFlora tracker = pawn.Map.GetComponent<MapComponent_AsfrFlora>();
            if (tracker == null)
            {
                yield break;
            }

            foreach (Thing flora in tracker.GetProvokeDesignatedFlora())
            {
                yield return flora;
            }
        }

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            if (pawn == null || pawn.Map == null)
            {
                return true;
            }

            MapComponent_AsfrFlora tracker = pawn.Map.GetComponent<MapComponent_AsfrFlora>();
            if (tracker == null)
            {
                return true;
            }

            foreach (Thing _ in tracker.GetProvokeDesignatedFlora())
            {
                return false;
            }

            return true;
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            return TryCreateJob(pawn, t, forced) != null;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            return TryCreateJob(pawn, t, forced);
        }

        internal static Job TryCreateJob(Pawn pawn, Thing t, bool forced)
        {
            if (pawn == null || t == null || !t.Spawned || t.Map == null)
            {
                return null;
            }

            Comp_AsfrPetrifyingFlora comp = t.TryGetComp<Comp_AsfrPetrifyingFlora>();
            if (comp == null || !comp.IsArmed)
            {
                return null;
            }

            if (!forced && !comp.ProvokeDesignated)
            {
                return null;
            }

            if (!pawn.CanReserve(t, 1, -1, null, forced))
            {
                return null;
            }

            MapComponent_AsfrFlora tracker = t.Map.GetComponent<MapComponent_AsfrFlora>();
            IntVec3 safeCell;
            if (tracker == null
                || !tracker.TryFindSafeStandOffCell(
                    pawn,
                    t,
                    AsfrSolidificationRules.FloraProvokeMinRange,
                    AsfrSolidificationRules.FloraProvokeMaxRange,
                    out safeCell))
            {
                if (forced)
                {
                    JobFailReason.Is(MindExpansionText.T("MEASFR_Flora_NoSafeStandoff"));
                }

                return null;
            }

            JobDef jobDef = DefDatabase<JobDef>.GetNamedSilentFail(
                AsfrSolidificationRules.ProvokeFloraJobDefName);
            if (jobDef == null)
            {
                return null;
            }

            return JobMaker.MakeJob(jobDef, t, safeCell);
        }
    }
}
