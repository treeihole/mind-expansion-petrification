using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    public class CompProperties_AsfrAntidoteUsable : CompProperties_Usable
    {
        public CompProperties_AsfrAntidoteUsable()
        {
            compClass = typeof(CompUsable_AsfrAntidote);
        }
    }

    /// <summary>
    /// Resurrector-style usable entry on MEASFR_ResonanceAntidote that routes directly into
    /// the unified transactional JobDriver_UnsealStatue. Job start, cancellation, stale risk,
    /// expiry, no landing and internal rollback consume nothing; only a valid failed
    /// HP/Max attempt consumes one dose (B3), and the vial is never consumed merely by
    /// entering this menu or starting the job. It never invokes vanilla death/resurrection.
    /// </summary>
    public class CompUsable_AsfrAntidote : CompUsable
    {
        public override AcceptanceReport CanBeUsedBy(Pawn p, bool forced = false, bool ignoreReserveAndReachable = false)
        {
            if (p == null
                || p.health == null
                || p.health.capacities == null
                || !p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
            {
                return MindExpansionText.T("MEASFR_Statue_IncapableDoctor");
            }

            return base.CanBeUsedBy(p, forced, ignoreReserveAndReachable);
        }

        public override void TryStartUseJob(Pawn pawn, LocalTargetInfo extraTarget, bool forced = false)
        {
            if (pawn == null || parent == null || !parent.Spawned)
            {
                return;
            }

            Thing_AsfrLivingStatue statue = CompTargetable_AsfrLivingStatue.ResolveStatueTarget(extraTarget.Thing);
            if (statue == null || !statue.Spawned || !statue.HasInnerPawn)
            {
                Messages.Message(
                    MindExpansionText.T("MEASFR_Statue_UnsealMustBeOnMap"),
                    MessageTypeDefOf.RejectInput,
                    false);
                return;
            }

            Thing antidote = parent;
            LocalTargetInfo originallySelected = extraTarget;
            AsfrUnsealRiskRuntime.RequestOrConfirm(statue, delegate
            {
                if (pawn == null
                    || pawn.Destroyed
                    || pawn.Dead
                    || pawn.jobs == null
                    || antidote == null
                    || antidote.Destroyed
                    || !antidote.Spawned
                    || statue.Destroyed
                    || !statue.Spawned
                    || !statue.HasInnerPawn
                    || !statue.CanAttemptUnsealNow)
                {
                    return;
                }

                // Re-resolve only to prove it is still the exact same statue chosen for
                // this order (a display stand could have changed while the dialog was open).
                Thing_AsfrLivingStatue resolvedAgain =
                    CompTargetable_AsfrLivingStatue.ResolveStatueTarget(originallySelected.Thing);
                if (!ReferenceEquals(resolvedAgain, statue))
                {
                    return;
                }

                Job job = JobDriver_UnsealStatue.CreateJob(statue, antidote);
                if (job != null)
                {
                    statue.UnsealDesignated = true;
                    pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                }
            });
        }
    }

    /// <summary>
    /// Restricts MEASFR_ResonanceAntidote targeting strictly to valid spawned Thing_AsfrLivingStatue
    /// entities (or a Building_AsfrDisplayStand currently displaying one, resolving straight to
    /// that exact statue). Rejects corpses, living pawns, empty stands, and off-map/in-transit items.
    /// </summary>
    public class CompTargetable_AsfrLivingStatue : CompTargetable
    {
        protected override bool PlayerChoosesTarget
        {
            get { return true; }
        }

        public static Thing_AsfrLivingStatue ResolveStatueTarget(Thing thing)
        {
            Thing_AsfrLivingStatue direct = thing as Thing_AsfrLivingStatue;
            if (direct != null && direct.HasInnerPawn)
            {
                return direct;
            }

            Building_AsfrDisplayStand stand = thing as Building_AsfrDisplayStand;
            if (stand != null && stand.HasDisplayedStatue && stand.DisplayedStatue != null && stand.DisplayedStatue.HasInnerPawn)
            {
                return stand.DisplayedStatue;
            }

            return null;
        }

        protected override TargetingParameters GetTargetingParameters()
        {
            return new TargetingParameters
            {
                canTargetPawns = false,
                canTargetBuildings = true,
                canTargetItems = true,
                mapObjectTargetsMustBeAutoAttackable = false,
                validator = t =>
                {
                    Thing_AsfrLivingStatue statue = ResolveStatueTarget(t.Thing);
                    return statue != null && statue.Spawned && statue.Map != null && statue.HasInnerPawn;
                }
            };
        }

        public override IEnumerable<Thing> GetTargets(Thing targetChosenByPlayer = null)
        {
            Thing_AsfrLivingStatue statue = ResolveStatueTarget(targetChosenByPlayer);
            if (statue != null)
            {
                yield return statue;
            }
        }

        public override bool ValidateTarget(LocalTargetInfo target, bool showMessages = true)
        {
            Thing_AsfrLivingStatue statue = ResolveStatueTarget(target.Thing);
            if (statue == null || !statue.HasInnerPawn)
            {
                return false;
            }

            if (!statue.Spawned || statue.Map == null)
            {
                if (showMessages)
                {
                    Messages.Message(
                        MindExpansionText.T("MEASFR_Statue_UnsealMustBeOnMap"),
                        MessageTypeDefOf.RejectInput,
                        false);
                }

                return false;
            }

            return base.ValidateTarget(target, showMessages);
        }
    }
}
