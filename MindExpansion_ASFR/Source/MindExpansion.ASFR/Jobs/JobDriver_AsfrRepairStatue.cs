using System;
using System.Collections.Generic;
using MindExpansion;
using RimWorld;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR
{
    /// <summary>Pure eligibility and trial work-pace helpers for statue repair.</summary>
    public static class AsfrStatueRepairRules
    {
        public const float VanillaWarmupWork = 80f;
        public const float VanillaBetweenRepairsWork = 20f;
        public const float VanillaSpeedMultiplier = 1.7f;
        public const int HitPointsPerRepairCycle = 1;
        public const float ConstructionExperiencePerTick = 0.05f;

        public static bool IsRepairCandidate(Thing_AsfrLivingStatue statue)
        {
            if (statue == null
                || statue.Destroyed
                || !statue.Spawned
                || statue.Map == null
                || !statue.HasInnerPawn
                || statue.InnerPawn == null
                || statue.InnerPawn.Dead
                || statue.InnerPawn.Destroyed)
            {
                return false;
            }

            int hitPoints = statue.HitPoints;
            int max = statue.EffectiveMaxHitPoints;
            return hitPoints > 0 && hitPoints < max;
        }

        public static bool IsWorkerInTouchRange(Pawn worker, Thing_AsfrLivingStatue statue)
        {
            if (worker == null
                || statue == null
                || worker.Map == null
                || statue.Map != worker.Map)
            {
                return false;
            }

            int dx = Math.Abs(worker.Position.x - statue.Position.x);
            int dz = Math.Abs(worker.Position.z - statue.Position.z);
            return dx <= 1 && dz <= 1;
        }

        public static bool CanStartRepairNow(
            Pawn worker,
            Thing_AsfrLivingStatue statue,
            bool forced)
        {
            if (!IsRepairCandidate(statue)
                || worker == null
                || worker.Dead
                || worker.Destroyed
                || worker.Downed
                || !worker.Spawned
                || worker.Map == null
                || worker.Map != statue.Map
                || !worker.IsColonistPlayerControlled
                || worker.health == null
                || worker.health.capacities == null
                || !worker.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
            {
                return false;
            }

            if (!forced && statue.IsForbidden(worker))
            {
                return false;
            }

            if (HasOtherActiveRepairWorker(worker.Map, statue, worker))
            {
                return false;
            }

            // V2 Track F 8.1 (R6): allow one builder to repair a damaged statue
            // while an unseal worker is paused waiting on risk confirmation or repair,
            // without breaking reservations, risk confirmation, carried vials, or resume.
            if (IsReservedByPausedUnsealWorker(worker.Map, statue, worker))
            {
                return worker.CanReach(statue, PathEndMode.Touch, Danger.Some);
            }

            return worker.CanReserveAndReach(
                statue,
                PathEndMode.Touch,
                Danger.Some,
                1,
                -1,
                null,
                forced);
        }

        public static bool HasOtherActiveRepairWorker(
            Map map,
            Thing_AsfrLivingStatue statue,
            Pawn worker)
        {
            if (map == null || statue == null || map.mapPawns == null)
            {
                return false;
            }

            IReadOnlyList<Pawn> colonists = map.mapPawns.FreeColonistsSpawned;
            if (colonists == null)
            {
                return false;
            }

            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn other = colonists[i];
                if (other == null || other == worker || other.jobs == null)
                {
                    continue;
                }

                JobDriver_AsfrRepairStatue repairDriver = other.jobs.curDriver as JobDriver_AsfrRepairStatue;
                if (repairDriver != null && ReferenceEquals(repairDriver.TargetStatue, statue))
                {
                    return true;
                }

                Job otherJob = other.CurJob;
                if (otherJob != null
                    && otherJob.def != null
                    && otherJob.def.defName == AsfrSolidificationRules.RepairStatueJobDefName
                    && ReferenceEquals(otherJob.GetTarget(TargetIndex.A).Thing, statue))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsReservedByPausedUnsealWorker(
            Map map,
            Thing_AsfrLivingStatue statue,
            Pawn worker)
        {
            if (map == null || statue == null || worker == null || map.reservationManager == null)
            {
                return false;
            }

            Pawn reserver = map.reservationManager.FirstRespectedReserver(statue, worker);
            if (reserver == null || reserver == worker || reserver.jobs == null)
            {
                return false;
            }

            JobDriver_UnsealStatue unsealDriver = reserver.jobs.curDriver as JobDriver_UnsealStatue;
            return unsealDriver != null && unsealDriver.IsPausedForRisk;
        }

        public static bool IsReservedOnlyByPausedUnsealWorker(
            Map map,
            Thing_AsfrLivingStatue statue,
            Pawn worker)
        {
            return IsReservedByPausedUnsealWorker(map, statue, worker)
                && !HasOtherActiveRepairWorker(map, statue, worker);
        }

        public static int AddRepairHitPoints(int currentHitPoints, int maxHitPoints, int amount)
        {
            if (maxHitPoints <= 0 || amount <= 0)
            {
                return currentHitPoints;
            }

            if (currentHitPoints < 0)
            {
                currentHitPoints = 0;
            }

            long next = (long)currentHitPoints + amount;
            if (next > maxHitPoints)
            {
                next = maxHitPoints;
            }

            return (int)next;
        }

        /// <summary>Same ConstructionSpeed * 1.7 pulse as vanilla JobDriver_Repair.</summary>
        public static float RepairWorkPulse(float constructionSpeed)
        {
            if (float.IsNaN(constructionSpeed)
                || float.IsInfinity(constructionSpeed)
                || constructionSpeed <= 0f)
            {
                return 0f;
            }

            return constructionSpeed * VanillaSpeedMultiplier;
        }
    }

    /// <summary>
    /// A real Construction work job for a living statue Item. It follows vanilla repair
    /// work pacing (80 points of warm-up, then 20 points per +1 HP, all divided by
    /// ConstructionSpeed * 1.7) and never checks or consumes materials, medicine,
    /// doctor work or the inner pawn's records/health. Stopping at full HP, despawn,
    /// destruction, unsealing or moving out of Touch ends the job; the job system then
    /// releases the reservation normally.
    /// </summary>
    public class JobDriver_AsfrRepairStatue : JobDriver
    {
        private const TargetIndex StatueInd = TargetIndex.A;
        private float ticksToNextRepair;

        internal Thing_AsfrLivingStatue TargetStatue
        {get { return Statue; }}

        private Thing_AsfrLivingStatue Statue
        {
            get { return job.GetTarget(StatueInd).Thing as Thing_AsfrLivingStatue; }
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            Thing_AsfrLivingStatue target = Statue;
            if (!AsfrStatueRepairRules.IsRepairCandidate(target)
                || pawn == null
                || pawn.Map == null
                || target.Map != pawn.Map)
            {
                return false;
            }

            if (AsfrStatueRepairRules.HasOtherActiveRepairWorker(pawn.Map, target, pawn))
            {
                return false;
            }

            if (AsfrStatueRepairRules.IsReservedByPausedUnsealWorker(pawn.Map, target, pawn))
            {
                return true;
            }

            return pawn.Reserve(
                job.GetTarget(StatueInd),
                job,
                1,
                -1,
                null,
                errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedOrNull(StatueInd);
            this.FailOn(() =>
                !AsfrStatueRepairRules.IsRepairCandidate(Statue)
                || pawn.Map == null
                || Statue.Map != pawn.Map);

            yield return Toils_Goto.GotoThing(StatueInd, PathEndMode.Touch);

            Toil repair = ToilMaker.MakeToil("AsfrRepairLivingStatue");
            repair.initAction = delegate
            {
                ticksToNextRepair = AsfrStatueRepairRules.VanillaWarmupWork;
            };
            repair.tickAction = delegate
            {
                Thing_AsfrLivingStatue target = Statue;
                if (!AsfrStatueRepairRules.IsRepairCandidate(target)
                    || !AsfrStatueRepairRules.IsWorkerInTouchRange(pawn, target))
                {
                    pawn.jobs.EndCurrentJob(JobCondition.Incompletable, true, false);
                    return;
                }

                if (pawn.skills != null)
                {
                    pawn.skills.Learn(
                        SkillDefOf.Construction,
                        AsfrStatueRepairRules.ConstructionExperiencePerTick,
                        false,
                        false);
                }

                if (pawn.rotationTracker != null)
                {
                    pawn.rotationTracker.FaceTarget(target);
                }

                float speed = pawn.GetStatValue(StatDefOf.ConstructionSpeed, true, -1);
                float workPulse = AsfrStatueRepairRules.RepairWorkPulse(speed);
                if (workPulse <= 0f)
                {
                    return;
                }

                ticksToNextRepair -= workPulse;
                if (ticksToNextRepair > 0f)
                {
                    return;
                }

                ticksToNextRepair += AsfrStatueRepairRules.VanillaBetweenRepairsWork;
                int max = target.EffectiveMaxHitPoints;
                target.HitPoints = AsfrStatueRepairRules.AddRepairHitPoints(
                    target.HitPoints,
                    max,
                    AsfrStatueRepairRules.HitPointsPerRepairCycle);

                if (target.HitPoints >= max)
                {
                    if (pawn.records != null && RecordDefOf.ThingsRepaired != null)
                    {
                        pawn.records.Increment(RecordDefOf.ThingsRepaired);
                    }

                    pawn.jobs.EndCurrentJob(JobCondition.Succeeded, true, false);
                }
            };
            repair.activeSkill = () => SkillDefOf.Construction;
            repair.handlingFacing = true;
            repair.defaultCompleteMode = ToilCompleteMode.Never;
            if (TargetThingA != null && TargetThingA.def.repairEffect != null)
            {
                repair = repair.WithEffect(TargetThingA.def.repairEffect, StatueInd);
            }

            yield return repair;
        }
    }

    /// <summary>
    /// Construct WorkGiver for damaged, grounded, still-occupied statue Items. Vanilla
    /// WorkGiver_Repair only enumerates ListerBuildingsRepairable/Building entries, so
    /// this scanner supplies the same automatic work type for the Item without making
    /// it a building or changing the vanilla repair path.
    /// </summary>
    public class WorkGiver_AsfrRepairStatue : WorkGiver_Scanner
    {
        public override PathEndMode PathEndMode
        {
            get { return PathEndMode.Touch; }
        }

        public override Danger MaxPathDanger(Pawn pawn)
        {
            return Danger.Some;
        }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            if (pawn == null || pawn.Map == null)
            {
                yield break;
            }

            IReadOnlyList<Thing_AsfrLivingStatue> statues =
                Thing_AsfrLivingStatue.GetStatuesOnMap(pawn.Map);
            for (int i = 0; i < statues.Count; i++)
            {
                Thing_AsfrLivingStatue statue = statues[i];
                if (AsfrStatueRepairRules.IsRepairCandidate(statue)
                    && statue.Map == pawn.Map)
                {
                    yield return statue;
                }
            }
        }

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            if (pawn == null || pawn.Map == null)
            {
                return true;
            }

            IReadOnlyList<Thing_AsfrLivingStatue> statues =
                Thing_AsfrLivingStatue.GetStatuesOnMap(pawn.Map);
            for (int i = 0; i < statues.Count; i++)
            {
                Thing_AsfrLivingStatue statue = statues[i];
                if (AsfrStatueRepairRules.IsRepairCandidate(statue)
                    && statue.Map == pawn.Map
                    && (forced || !statue.IsForbidden(pawn)))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            return JobOnThing(pawn, t, forced) != null;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            Thing_AsfrLivingStatue statue = t as Thing_AsfrLivingStatue;
            if (!AsfrStatueRepairRules.CanStartRepairNow(pawn, statue, forced))
            {
                return null;
            }

            JobDef def = DefDatabase<JobDef>.GetNamedSilentFail(
                AsfrSolidificationRules.RepairStatueJobDefName);
            if (def == null)
            {
                return null;
            }

            return JobMaker.MakeJob(def, statue);
        }
    }
}
